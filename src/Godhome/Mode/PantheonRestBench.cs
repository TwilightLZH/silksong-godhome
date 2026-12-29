using System.Collections;
using System.Linq;
using HutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Godhome;

/// <summary>
/// [Godhome] 万神殿休息点的长椅（0.10.8，PR #2），以及前作神居大厅里的长椅（0.12.2）。
///
/// 休息点有两种：有前作时是温泉 GG_Spa 的前作长椅，没有时是本作的长椅房间（PantheonCatalog.RestScene）。两种都只是歇脚：
/// - 不登记复活点、不存档（Set Respawn 关掉；本作长椅的 Save Game 状态里的 SaveGame 动作停用）。连战中的死亡、读档都回大厅。
/// - 坐稳（Bench Control 进 Resting）时补一次工具和甲壳碎片，清掉蛆水状态。
/// - 前作温泉带着上一场剩下的血、丝和工具进来。备用休息屋站在长椅旁入场，补满白血、灵丝和温泉可补的红工具。
///   坐长椅时丝由风灵谣一格一格回：本作长椅自己有 Eva Heal FSM；前作长椅没有，这里照它的节奏补（起效约 1.26 秒，之后每 0.26 秒一格，
///   要有 HasBoundCrestUpgrader；光效和音效见 SylphsongEffects；Eva Heal 的导出见 reference/fsm/Peak_07.txt）。
///
/// 前作神居三个房间里的长椅（0.12.2，玩家反馈“只有温泉的椅子会回复灵丝和工具，神居的不会”）：前作的 Bench Control 坐下时
/// 只在 Rest Burst 里回血（HeroController.MaxHealth），没有本作长椅的回丝（MaxRegenSilk、Eva Heal）和补工具（TryReplenishTools）。
/// 照温泉长椅补上：人在大厅（LoomState.Lobby）坐稳时补工具、清蛆水，再由风灵谣回丝。坐下、存档、起身都还是前作长椅自己的流程
/// （存档见 Hk1SaveBench），这里不改 FSM。没有前作时大厅是本作的长椅（织忆圣所），由原版回丝，这个组件负责补给。
/// </summary>
internal sealed class PantheonRestBench : MonoBehaviour
{
    internal const string EntryGate = "door_godhomeRest";
    internal const float SylphsongDelay = 1.26f;
    internal const float SylphsongInterval = 0.26f;

    private PlayMakerFSM bench = null!;

    /// <summary>前作长椅（温泉、大厅）有：替它放风灵谣的光效、音效，并由这里加丝。本作长椅是 null（它自己的 Eva Heal 管）。</summary>
    private SylphsongEffects? effects;

    /// <summary>前作神居大厅里的长椅：在大厅状态下补，不看连战。</summary>
    private bool hub;

    private bool seated;
    private float nextSilk;

    // 仅连战借用长椅房时建门。左边留给蓝茧，右边站在长椅的交互框外，朝向长椅。
    internal static void PrepareEntry(Scene scene, GameObject[] roots)
    {
        var bench = roots.FirstOrDefault(r => r.name == PantheonCatalog.RestMarker)
            ?? roots.Select(r => r.GetComponentInChildren<RestBench>(true)).FirstOrDefault(b => b != null)?.gameObject;
        Vector2 at;
        if (bench != null)
        {
            at = (Vector2)bench.transform.position + Vector2.right * 3.5f;
            at.y = Sanctum.MeasureFloor(at, scene) + 1.5f;
        }
        else
        {
            // 房间里的长椅被移除时，优先用右门内的安全点。最后兜底为 Weave_07 已核对的平地。
            var right = roots.FirstOrDefault(r => r.name == "right1")?.GetComponent<TransitionPoint>();
            at = right != null && right.respawnMarker != null ? (Vector2)right.respawnMarker.transform.position : new Vector2(34.37f, 106.5f);
            GodhomePlugin.Log.LogWarning($"[Godhome] 休息屋未找到长椅 / no bench in {scene.name}, entering at {at}");
        }
        Arena.CreateEntryDoor(scene, EntryGate, at, face: -1);
    }

    /// <summary>
    /// 把长椅接上这个组件（见类说明）。几处调：场景刚加载（本作长椅房间，ModeController；温泉，Hk1Spa.Prepare；
    /// 大厅三个房间，Hk1Lobby.Prepare）、FSM 醒来（FsmAwakePatch：模板 FSM 醒来时按模板重建，加载时改的会丢）。重复调没关系。
    /// 休息点只认连战去休息点、在休息点这两个状态；本作的长椅房间也是普通存档里会坐的长椅：改的只是这次加载的实例，离开就没了。
    /// </summary>
    internal static void Configure(PlayMakerFSM pm)
    {
        if (pm.FsmName != "Bench Control" || !GodhomeSave.IsGodhome(GameManager.UnsafeInstance))
        {
            return;
        }
        string room = pm.gameObject.scene.name;
        if (Hk1Lobby.HasHubBench(room))
        {
            // 大厅的长椅照前作原样坐、存档，不改 FSM，只挂组件（大厅状态下才补，见 Update）。
            if (Hk1Lobby.Active)
            {
                Attach(pm, hub: true, sylphsong: true);
            }
            return;
        }
        // 无前作时的织忆圣所大厅长椅（Weave_07）：原版自带 Eva Heal 回丝，但不续满跳蚤秘酿储液且跳过念珠炮。
        // 挂上大厅补给（sylphsong = false），与前作神居长椅体验保持一致。
        var mode = ModeController.Instance;
        if (room == Lobby.SanctumScene && !Hk1Lobby.Active && mode?.State is not (LoomState.ToRest or LoomState.Rest))
        {
            Attach(pm, hub: true, sylphsong: false);
            return;
        }
        if (mode?.Run == null || mode.State is not (LoomState.ToRest or LoomState.Rest))
        {
            return;
        }
        bool spa = room == Hk1Lobby.Spa;
        if (!spa && room != PantheonCatalog.RestScene)
        {
            return;
        }
        // 前作长椅可能尚未启动 FSM，这时也要先关掉序列化的复活点开关。
        if (!spa && !pm.Fsm.Initialized)
        {
            return;
        }
        var respawn = pm.FsmVariables.FindFsmBool("Set Respawn");
        if (respawn != null)
        {
            respawn.Value = false;
        }
        if (!spa)
        {
            // 本作长椅自带 Eva Heal；保留原版的坐下效果，只禁用登记复活点和存档的动作。
            var save = pm.Fsm.GetState("Save Game");
            if (save != null)
            {
                foreach (FsmStateAction action in save.Actions)
                {
                    if (action is global::SaveGame)
                    {
                        action.Enabled = false;
                    }
                }
            }
        }
        Attach(pm, hub: false, sylphsong: spa);
    }

    private static void Attach(PlayMakerFSM pm, bool hub, bool sylphsong)
    {
        if (pm.GetComponent<PantheonRestBench>() != null)
        {
            return;
        }
        var rest = pm.gameObject.AddComponent<PantheonRestBench>();
        rest.bench = pm;
        rest.hub = hub;
        if (sylphsong)
        {
            rest.effects = pm.gameObject.AddComponent<SylphsongEffects>();
        }
        if (hub)
        {
            GodhomePlugin.Log.LogInfo($"[Godhome] 大厅长椅接上回丝、补工具 / hub bench now refills silk and tools: {pm.gameObject.scene.name}/{pm.name}");
        }
    }

    /// <summary>这张长椅现在该补：休息点要在休息点状态、有连战；大厅的要在大厅状态且与当前大厅类型一致。</summary>
    private bool Serving(ModeController? mode)
    {
        if (!hub)
        {
            return mode?.State == LoomState.Rest && mode.Run != null;
        }
        if (mode?.State != LoomState.Lobby)
        {
            return false;
        }
        string room = bench != null ? bench.gameObject.scene.name : "";
        return Hk1Lobby.Active ? Hk1Lobby.HasHubBench(room) : room == Lobby.SanctumScene;
    }

    private void Update()
    {
        var mode = ModeController.Instance;
        PlayerData pd = PlayerData.instance;
        if (!Serving(mode) || pd == null || !pd.atBench || !bench.isActiveAndEnabled
            || !GodhomeSave.IsGodhome(pd) || bench.ActiveStateName == "Get Off")
        {
            if (seated)
            {
                effects?.End(false);
                seated = false;
            }
            return;
        }
        if (!seated)
        {
            if (bench.ActiveStateName != "Resting")
            {
                return;
            }
            seated = true;
            var hero = HeroController.SilentInstance;
            if (!hub && bench.gameObject.scene.name == Hk1Lobby.Spa && hero != null
                && (KnightCompat.Active ? KnightCompat.Hurt : pd.health < pd.CurrentMaxHealth))
            {
                hero.MaxHealth();
            }
            // 小骑士坐下不清大黄蜂的蓝血（两人各有各的），回蓝血的药液就不补，免得来回切着无限叠。
            RunToolSupply.RefillAtRest(pd, keepsBlue: !hub && KnightCompat.Active);
            // Rest Burst 已经清掉蓝血。坐稳后让护盾重查一次，以免停在原来最后一格蓝血的位置。
            mode!.RequestPearlHudSync();
            StartCoroutine(RefillShardsAfterRest(pd));
            if (hero != null && hero.cState.isMaggoted)
            {
                hero.SetIsMaggoted(false);
            }
            nextSilk = Time.time + SylphsongDelay;
            if (hub)
            {
                GodhomePlugin.Log.LogInfo($"[Godhome] 坐上大厅长椅：工具补满，丝由风灵谣回 / sat on the hub bench: tools refilled, silk {pd.silk}/{pd.CurrentSilkMax} comes back by Sylphsong ({bench.gameObject.scene.name}/{bench.name})");
            }
        }
        // 前作长椅没有 Eva Heal，照本作风灵谣的起效延迟、间隔和丝上限补回。
        // Unity 对象用 != null 判（is 模式不认已销毁的对象）。
        HeroController hornet = HeroController.SilentInstance;
        if (KnightCompat.Active)
        {
            // 玩小骑士时只回灵魂，不放大黄蜂的回丝特效。
            if (Time.time >= nextSilk)
            {
                nextSilk = Time.time + SylphsongInterval;
                KnightCompat.RestSoul();
            }
            return;
        }
        if (effects != null && pd.HasBoundCrestUpgrader && Time.time >= nextSilk && pd.silk < pd.CurrentSilkMax && hornet != null)
        {
            nextSilk = Time.time + SylphsongInterval;
            hornet.AddSilk(1, false);
            effects.Pulse(hornet.transform);
            if (pd.silk >= pd.CurrentSilkMax)
            {
                effects.End(true);
            }
        }
    }

    private IEnumerator RefillShardsAfterRest(PlayerData pd)
    {
        // 本作长椅自动制作工具的扣款由 CurrencyManager 在 LateUpdate 结算。等本帧结算完再发满 800。
        yield return new WaitForEndOfFrame();
        if (seated && Serving(ModeController.Instance))
        {
            GodhomeResources.RefillShards(pd);
        }
    }
}
