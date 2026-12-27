using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace Godhome;

internal static partial class KnightCompat
{
    private static MethodInfo knightCanInteract = null!;

    // 结算关掉时 RegainControl 重新探地。KIS 禁用了大黄蜂的控制器，此后 KeepHornet
    // 只同步位置和抬头、低头，不同步 onGround 和 hero_state。前作的 Can Talk? 和
    // 本作的 InteractManager 都会调到这里，必须由实际在跑物理的小骑士判定。
    private static bool CanInteractPrefix(HeroController __instance, ref bool __result)
    {
        if (!Hk1Lobby.Active || ModeController.Instance?.State is not (LoomState.Lobby or LoomState.Rest)
            || ActiveHero is not { } knight || __instance != HeroController.SilentInstance)
        {
            return true;
        }
        GameManager gm = GameManager.UnsafeInstance;
        if (gm == null || !Hk1Lobby.IsHk1Scene(gm.GetSceneNameString()))
        {
            return true;
        }
        __result = gm.GameState == GlobalEnums.GameState.PLAYING && !gm.IsInSceneTransition && !gm.RespawningHero
            && !gm.IsGamePaused() && !__instance.IsInputBlocked() && !Hk1Lobby.InteractionBlocked
            && PlayerData.instance is { atBench: false, isInventoryOpen: false }
            && knight.isActiveAndEnabled && !Busy && knightCanInteract.Invoke(knight, null) is true;
        return false;
    }

    // 两套挑战都先让 npc_control 走到左右站位、转身，之后才发 CONVO START。
    // 如果 SetVelocity2d 仍指向大黄蜂，KeepHornet 会清掉速度，FloatCompare
    // 等不到人到位，只能靠 Wait 超时。保留原 FSM 的目标、速度和取消路径。
    internal static bool FixInspect(PlayMakerFSM pm)
    {
        if (!Installed || pm.name != "Inspect" || pm.FsmName is not ("npc_control" or "GG Boss UI" or "Challenge UI"))
        {
            return false;
        }
        bool changed = false;
        foreach (FsmState state in pm.Fsm.States)
        {
            // Init 只抄一次全局 Hero。用小骑士进屋时它可能是 Knight_0，切回大黄蜂后
            // Take Control 收了提示就会一直等已停用的动画器播完 Turn。每次交互前只刷新
            // 这台 FSM 的 Hero Obj。大黄蜂负责转交控制，走位和动画仍由 HeroTarget 选人。
            if (pm.FsmName == "npc_control" && state.Name == "Take Control"
                && !state.Actions.Any(a => a is GetHero)
                && pm.FsmVariables.FindFsmGameObject("Hero Obj") is { } target)
            {
                state.Actions = new FsmStateAction[] { new GetHero { storeResult = target } }.Concat(state.Actions).ToArray();
                changed = true;
            }
            bool walk = state.Name is "Move Hero Left" or "Move Hero Right";
            bool turn = state.Name is "Turn Hero Left" or "Turn Hero Right";
            if (!(walk || turn || state.Name is "Convo Start" or "Open UI") || state.Actions.Any(a => a is HeroTarget))
            {
                continue;
            }
            var targets = new List<FsmStateAction>();
            if ((walk || turn) && state.Actions.OfType<SetVelocity2d>().FirstOrDefault() is { } velocity)
            {
                targets.Add(new HeroTarget(velocity.gameObject, t => velocity.gameObject = t));
                targets.Add(new InspectFacing { Right = state.Name.EndsWith("Right", StringComparison.Ordinal) });
            }
            if (walk && state.Actions.OfType<GetPosition>().FirstOrDefault() is { } read)
            {
                targets.Add(new HeroTarget(read.gameObject, t => read.gameObject = t));
            }
            if (state.Actions.OfType<Tk2dPlayAnimation>().FirstOrDefault() is { } play)
            {
                targets.Add(new HeroTarget(play.gameObject, t => play.gameObject = t, play.clipName));
                // 播放和监听必须在同一个动画器上，缺少对应动作时一起回退。
                if (turn && state.Actions.OfType<Tk2dWatchAnimationEvents>().FirstOrDefault() is { } watch)
                {
                    targets.Add(new HeroTarget(watch.gameObject, t => watch.gameObject = t, play.clipName));
                }
            }
            if (targets.Count > 0)
            {
                state.Actions = targets.Concat(state.Actions).ToArray();
                changed = true;
            }
        }
        return changed;
    }

    private sealed class InspectFacing : FsmStateAction
    {
        public bool Right;

        public override void OnEnter()
        {
            // 不把前作 SetScale 的 ±1 写到小骑士身上，保留 KIS 的尺寸设置。
            Face(Right);
            Finish();
        }
    }
}
