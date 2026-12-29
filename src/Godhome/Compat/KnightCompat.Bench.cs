using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;

namespace Godhome;

internal static partial class KnightCompat
{
    // KIS 的 KeepHornet 每帧把小骑士的位置抄给大黄蜂，反过来挪大黄蜂不会带动小骑士。
    // 只改前作椅子的位移和带完成事件的动画。$Hero 还要负责收放操作、回血、存档，不能整个换掉。
    internal static bool FixBench(PlayMakerFSM bench)
    {
        if (!Installed || bench.FsmName != "Bench Control")
        {
            return false;
        }
        bool changed = false;
        foreach (FsmState state in bench.Fsm.States)
        {
            if (state.Name == "Can Rest?" && !state.Actions.Any(a => a is CanRest)
                && state.Transitions.Any(t => t.EventName == "CANCEL") && state.Transitions.Any(t => t.EventName == "FINISHED"))
            {
                state.Actions = new FsmStateAction[] { new CanRest() }.Concat(state.Actions).ToArray();
                changed = true;
            }
            if (state.Actions.Any(a => a is HeroTarget))
            {
                continue;
            }
            // 坐下沿用椅子的 Sit Vector、时长和缓动。读档时从脚下向上平移 Adjust Vector。
            HeroTarget? target = state.Name switch
            {
                "Start Rest" when state.Actions.OfType<iTweenMoveTo>().FirstOrDefault() is { } move
                    => new(move.gameObject, t => move.gameObject = t),
                "Kinemetise" when state.Actions.OfType<Translate>().FirstOrDefault() is { } shift
                    => new(shift.gameObject, t => shift.gameObject = t),
                "Startle" or "Wake?" or "Get Off" when state.Actions.OfType<Tk2dPlayAnimationWithEvents>().FirstOrDefault() is { } play
                    => new(play.gameObject, t => play.gameObject = t, play.clipName),
                _ => null,
            };
            if (target != null)
            {
                state.Actions = new FsmStateAction[] { target }.Concat(state.Actions).ToArray();
                changed = true;
            }
        }
        return changed;
    }

    private sealed class CanRest : FsmStateAction
    {
        public override void OnEnter()
        {
            Finish();
            if (KnightCompat.Active)
            {
                // 原动作读大黄蜂的 CanInput / GetState("onGround") 等，KIS 没有同步这些状态。
                HeroController hero = HeroController.SilentInstance;
                bool canRest = hero != null && hero.CanInteract() && !Hk1Lobby.InteractionBlocked;
                Fsm.Event(FsmEvent.GetFsmEvent(canRest ? "FINISHED" : "CANCEL"));
            }
        }
    }
}
