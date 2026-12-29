using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Godhome;

internal static partial class KnightCompat
{
    // KIS 同时跑两份 Respawn。先结束的那份就会触发 OnLobbyArrive，另一份可能还在
    // IgnoreInput / Wake Up Ground。只检查这次死亡落到的雕像，不在大厅里持续抢控制。
    internal static IEnumerator CheckStatueRespawn(ModeController mode, string statue)
    {
        int serial = mode.FightSerial;
        Scene room = SceneManager.GetActiveScene();
        GameManager gm = GameManager.UnsafeInstance;
        HeroController hornet = HeroController.SilentInstance;
        MonoBehaviour? knight = ActiveHero;
        PlayerData pd = PlayerData.instance;
        float elapsed = 0f;
        while (true)
        {
            yield return null;
            if (quitting || mode == null || mode.State != LoomState.Lobby || mode.FightSerial != serial
                || room != SceneManager.GetActiveScene() || gm == null || gm != GameManager.UnsafeInstance
                || gm.GetSceneNameString() != Hk1Lobby.Workshop || !Hk1Lobby.Active
                || pd == null || !ReferenceEquals(pd, PlayerData.instance)
                || knight == null || knight != ActiveHero || !knight.isActiveAndEnabled
                || hornet == null || hornet != HeroController.SilentInstance)
            {
                yield break;
            }
            if (gm.IsGamePaused())
            {
                continue;
            }
            elapsed += ModeController.SteadyDelta;
            // 玩家已经开始另一项交互，不能等它进行到一半再把输入打开。
            if (pd.atBench || pd.isInventoryOpen || Hk1Lobby.InteractionBlocked || Sanctum.Busy
                || InteractManager.BlockingInteractable != null || hornet.cState.isInCutsceneMovement)
            {
                yield break;
            }
            bool waiting = gm.IsInSceneTransition || gm.RespawningHero || gm.GameState != GlobalEnums.GameState.PLAYING
                || Busy || hornet.cState.transitioning || hornet.cState.dead || hornet.cState.hazardDeath
                || hornet.cState.hazardRespawning || !hornet.isHeroInPosition || pd.disablePause
                || hornet.controlReqlinquished || !hornet.acceptingInput || hornet.IsInputBlocked();
            if (waiting && elapsed < 5f)
            {
                continue;
            }
            CheckRespawnInput(knight, hornet, statue, waiting);
            yield break;
        }
    }

    private static void CheckRespawnInput(MonoBehaviour knight, HeroController hornet, string statue, bool timedOut)
    {
        try
        {
            Type type = knight.GetType();
            object? state = Field(type, "hero_state").GetValue(knight);
            bool held = relinquished(knight);
            bool input = accepting(knight);
            bool gameplay = Field(type, "isGameplayScene").GetValue(knight) is true;
            string status = $"{statue} state={state} input={input} relinquished={held} gameplay={gameplay}";
            if (timedOut)
            {
                GodhomePlugin.Log.LogWarning($"[Godhome] 复活交接超时，未改输入 / Knight respawn still busy: {status} busy={Busy}"
                    + $" Hornet: input={hornet.acceptingInput} relinquished={hornet.controlReqlinquished} blocked={hornet.IsInputBlocked()}"
                    + $" transitioning={hornet.cState.transitioning} inPosition={hornet.isHeroInPosition} enterWithoutInput={hornet.enterWithoutInput} exitedSwimming={hornet.exitedSwimming}");
                return;
            }
            GodhomePlugin.Log.LogInfo($"[Godhome] 小骑士雕像复活 / Knight statue respawn: {status}");
            if (!gameplay && GameManager.instance.IsGameplayScene())
            {
                Call(Method(type, "SceneInit", 0));
            }
            // AcceptInput 只改一个布尔量。no_input 下 Update 和 FixedUpdate 仍会跳过读键和移动。
            if (held || state is GlobalEnums.ActorStates.no_input)
            {
                Call(Method(type, "RegainControl", 0));
                Call(Method(type, "StartAnimationControl", 0));
            }
            else if (!input)
            {
                Call(acceptInput);
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 检查小骑士复活操作失败 / Knight respawn input check failed: {e}");
        }
    }
}
