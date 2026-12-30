using System;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;

namespace Godhome;

internal static class TormentedTrobbioIntro
{
    private const float RiseSeconds = 1.5f;
    private const float PauseSeconds = 0.5f;

    internal static bool TryApply(PlayMakerFSM control)
    {
        try
        {
            if (control == null || control.FsmName != "Control" || control.FsmTemplate != null
                || control.gameObject.name != "Tormented Trobbio" || control.gameObject.scene.name != "Library_13")
            {
                return false;
            }

            Fsm fsm = control.Fsm;
            if (!fsm.Initialized)
            {
                fsm.InitData();
            }

            // 先核对两个状态的计时动作、执行顺序和转场，避免只缩短一半。
            FsmState rise = fsm.GetState("Trobbio Rise");
            FsmState end = fsm.GetState("Rise End");
            if (rise == null || end == null
                || rise.Transitions is not [{ EventName: "FINISHED", ToState: "Rise End" }]
                || end.Transitions is not [{ EventName: "FINISHED", ToState: "Spotlights On" }]
                || Timers(rise) is not [ConvertBoolToFloat up, AnimatePositionBy move]
                || Timers(end) is not [ConvertBoolToFloat hold, Wait pause, Wait finish]
                || !EncounterTime(up, 6f) || !EncounterTime(hold, 2f)
                || !WaitTime(move.time) || move.finishEvent?.Name != "FINISHED" || move.realTime
                || !WaitTime(pause.time) || !string.IsNullOrEmpty(pause.finishEvent?.Name) || pause.realTime
                || finish.finishEvent?.Name != "FINISHED" || finish.realTime)
            {
                return false;
            }

            if (up.trueValue.Value == RiseSeconds && hold.trueValue.Value == PauseSeconds
                && ReferenceEquals(finish.time, pause.time))
            {
                return true;
            }
            // 场景物体重新启用时 FSM 可能已经启动，只要还没执行上升动作就能安全替换。
            if (fsm.Started && control.ActiveStateName is not ("Init" or "Wait" or "State" or "Start Pause" or "Fog Start"))
            {
                return false;
            }
            if (up.trueValue.Value != 5f || hold.trueValue.Value != 1f
                || finish.time is not { UseVariable: false, Value: 2f })
            {
                return false;
            }

            // 只替换重战分支的常量。Rise End 两个 Wait 并行，让发 FINISHED 的那个也读
            // 同一份 Wait Time，初遇仍等 2 秒。不要直接写变量，它也用于前面的烟雾演出。
            FsmFloat riseTime = RiseSeconds;
            FsmFloat pauseTime = PauseSeconds;
            up.trueValue = riseTime;
            hold.trueValue = pauseTime;
            finish.time = pause.time;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static FsmStateAction[] Timers(FsmState state) =>
        state.Actions.Where(a => a.Enabled && a is ConvertBoolToFloat or AnimatePositionBy or Wait).ToArray();

    private static bool EncounterTime(ConvertBoolToFloat action, float firstTime) =>
        !action.everyFrame && action.boolVariable?.Name == "Encountered"
        && WaitTime(action.floatVariable) && action.trueValue is { UseVariable: false }
        && action.falseValue is { UseVariable: false } && action.falseValue.Value == firstTime;

    private static bool WaitTime(FsmFloat time) => time?.Name == "Wait Time";
}
