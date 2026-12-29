using System.Linq;
using UnityEngine;

namespace Godhome;

/// <summary>
/// 前作神居三处温泉共用原场景的水域。进水后逐格回复，离水重新计时。
/// 每处温泉另有一块丝之歌的水面（Hk1SpringSurface），大黄蜂浮在上面。
/// </summary>
internal sealed class Hk1HotSpring : MonoBehaviour
{
    private const float HealthDelay = 1.25f;
    private const float HealthInterval = 1f;
    private BoxCollider2D water = null!;
    private Hk1SpringSurface? surface;
    private Collider2D? body;
    private bool restStop;
    private float healthRemaining = HealthDelay;
    private float silkRemaining = PantheonRestBench.SylphsongDelay;
    private bool refilledTools;

    internal static void Prepare(GameObject[] roots)
    {
        GameObject? region = roots.SelectMany(r => r.GetComponentsInChildren<Transform>(true))
            .FirstOrDefault(t => t != null && t.name == "Spa Region")?.gameObject;
        if (region == null || !region.TryGetComponent<BoxCollider2D>(out var water)
            || !GodhomeSave.IsGodhome(GameManager.UnsafeInstance) || region.GetComponent<Hk1HotSpring>() != null)
        {
            return;
        }
        foreach (PlayMakerFSM pm in region.GetComponents<PlayMakerFSM>())
        {
            if (pm.FsmName is "Heal HP" or "Heal Soul")
            {
                pm.enabled = false;
            }
        }
        var spring = region.AddComponent<Hk1HotSpring>();
        spring.water = water;
        spring.restStop = region.scene.name == Hk1Lobby.Spa;
        spring.surface = Hk1SpringSurface.Attach(region, water, roots);
    }

    // 水面跟着前作的温泉区域开关。
    private void OnEnable()
    {
        if (surface != null)
        {
            surface.gameObject.SetActive(true);
        }
    }

    private void OnDisable()
    {
        ResetTimers();
        if (surface != null)
        {
            surface.gameObject.SetActive(false);
        }
    }

    private void ResetTimers()
    {
        healthRemaining = HealthDelay;
        silkRemaining = PantheonRestBench.SylphsongDelay;
        refilledTools = false;
    }

    private void Update()
    {
        var mode = ModeController.Instance;
        var gm = GameManager.UnsafeInstance;
        var hero = HeroController.SilentInstance;
        bool serving = restStop
            ? mode?.State == LoomState.Rest && mode.Run != null
            : mode?.State == LoomState.Lobby;
        if (!serving || !Hk1Lobby.Active || !GodhomeSave.IsGodhome(gm) || hero == null || hero.cState.dead
            || hero.cState.hazardRespawning || gm.IsInSceneTransition || gm.playerData.atBench || !water.enabled)
        {
            ResetTimers();
            return;
        }
        if (gm.IsGamePaused())
        {
            return;
        }
        // KeepHornet 每帧跟随小骑士，用正在操控的实体判断进出水，避免切换角色或两者错帧时误判。
        var knight = KnightCompat.ActiveHero;
        GameObject actor = knight != null ? knight.gameObject : hero.gameObject;
        if (body == null || body.gameObject != actor)
        {
            ResetTimers();
            body = actor.GetComponent<Collider2D>();
        }
        // 回复只算前作温泉自己的水域（前厅的水面连着整片湖，湖里别处不回复）；大黄蜂浮着时身体照样伸进这块水域。
        if (body == null || !body.enabled || knight != null && KnightCompat.Busy || !water.Distance(body).isOverlapped)
        {
            ResetTimers();
            return;
        }
        PlayerData pd = gm.playerData;
        healthRemaining -= Time.deltaTime;
        if (healthRemaining <= 0f)
        {
            healthRemaining = HealthInterval;
            if (!refilledTools)
            {
                RunToolSupply.RefillAtRest(pd, spring: true);
                refilledTools = true;
            }
            // 连战的温泉只回正在玩的那一个：两人各有各的血。大厅里不分，回来都是满的。
            if (pd.health < pd.CurrentMaxHealth && (knight == null || !restStop))
            {
                // AddHealth 在最后一格会写回未束缚的 maxHealth。补一格后跟原生治疗一样通知空面具。
                pd.health++;
                EventRegister.SendEvent(EventRegisterEvents.HeroHealed);
            }
            KnightCompat.RestHealth();
        }
        silkRemaining -= Time.deltaTime;
        if (silkRemaining <= 0f)
        {
            silkRemaining = PantheonRestBench.SylphsongInterval;
            if (KnightCompat.Active)
            {
                // 玩小骑士时只回灵魂，大黄蜂的丝等切回来再回。
                KnightCompat.RestSoul();
            }
            else if (pd.silk < pd.CurrentSilkMax)
            {
                hero.AddSilk(1, false);
            }
        }
    }
}
