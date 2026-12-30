using System;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;

namespace Godhome;

internal static class TormentedTrobbioIntro
{
    private const float GateSeconds = 0.5f;

    internal static bool TryApply(PlayMakerFSM control)
    {
        try
        {
            if (control == null || control.FsmName != "Control" || control.FsmTemplate != null
                || control.gameObject.name != "Tormented Trobbio" || control.gameObject.scene.name != "Library_13"
                || PlayerData.instance?.encounteredTormentedTrobbio != true)
            {
                return false;
            }

            Fsm fsm = control.Fsm;
            if (!fsm.Initialized)
            {
                fsm.InitData();
            }

            // 只动升台前后的等待。Trobbio Rise 会在音乐起拍时开始原版的 5 秒升台。
            FsmState start = fsm.GetState("Start Pause");
            FsmState fog = fsm.GetState("Fog Start");
            FsmState end = fsm.GetState("Rise End");
            if (start == null || fog == null || end == null
                || start.Transitions is not [{ EventName: "FINISHED", ToState: "Fog Start" }]
                || fog.Transitions is not [{ EventName: "FINISHED", ToState: "Trobbio Rise" }]
                || end.Transitions is not [{ EventName: "FINISHED", ToState: "Spotlights On" }]
                || Timers(start) is not [Wait gate]
                || Timers(fog) is not [ConvertBoolToFloat smoke, Wait follow]
                || Timers(end) is not [ConvertBoolToFloat hold, Wait pause, Wait finish]
                || gate.finishEvent?.Name != "FINISHED" || gate.realTime
                || !EncounterTime(smoke, 3f) || !EncounterTime(hold, 2f)
                || !WaitTime(follow.time) || follow.realTime
                || !WaitTime(pause.time) || !string.IsNullOrEmpty(pause.finishEvent?.Name) || pause.realTime
                || finish.finishEvent?.Name != "FINISHED" || finish.realTime)
            {
                return false;
            }

            if (gate.time.Value == GateSeconds && follow.finishEvent?.Name == "FINISHED"
                && ReferenceEquals(finish.time, pause.time))
            {
                return true;
            }
            if ((fsm.Started && control.ActiveStateName is not ("Init" or "Wait" or "State"))
                || gate.time is not { UseVariable: false, Value: 1f } || !string.IsNullOrEmpty(follow.finishEvent?.Name)
                || finish.time is not { UseVariable: false, Value: 2f })
            {
                return false;
            }

            gate.time = GateSeconds;
            // 起雾的 Wait 原本不发事件，还要等初见鼓声淡出。按重战计时结束，
            // 同样让升台后负责转场的第二个 Wait 读取原版重战时长，不写共享变量。
            follow.finishEvent = finish.finishEvent;
            finish.time = pause.time;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static FsmStateAction[] Timers(FsmState state) =>
        state.Actions.Where(a => a.Enabled && a is ConvertBoolToFloat or Wait).ToArray();

    private static bool EncounterTime(ConvertBoolToFloat action, float firstTime) =>
        !action.everyFrame && action.boolVariable?.Name == "Encountered"
        && WaitTime(action.floatVariable) && action.trueValue is { UseVariable: false, Value: 1f }
        && action.falseValue is { UseVariable: false } && action.falseValue.Value == firstTime;

    private static bool WaitTime(FsmFloat time) => time?.Name == "Wait Time";
}
