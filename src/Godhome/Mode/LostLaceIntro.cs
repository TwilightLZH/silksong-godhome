using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;

namespace Godhome;

/// <summary>让神居的门借用深渊丝茧原门的下落演出。门名和回程仍由神居管理。</summary>
internal static class LostLaceIntro
{
    private const string Landed = "HORNET ENTERED";

    internal static bool TryApply(TransitionPoint? door, TransitionPoint? original, PlayMakerFSM intro)
    {
        PlayerData pd = PlayerData.instance;
        if (door == null || original == null || original.customEntryFSM == null || door.customEntryFSM != null
            || !GodhomeSave.IsGodhome(pd)
            || !original.customEntryFSM.isActiveAndEnabled || !intro.isActiveAndEnabled)
        {
            return false;
        }

        PlayMakerFSM entry = original.customEntryFSM;
        Fsm gate = entry.Fsm;
        Fsm control = intro.Fsm;
        if (!gate.Initialized)
        {
            gate.InitData();
        }
        if (!control.Initialized)
        {
            control.InitData();
        }

        // 原门在落地动画结束后广播 HORNET ENTERED。重战分支直接走 Lace Re-emerge，
        // 不再经过初见的 Idle → Scene Setup。两头都能接上才切换。
        var encounter = control.GetState("Encountered");
        if (!LeadsTo(gate, "Inactive", "START ENTRY", "Wait For Entered Scene")
            || !LeadsTo(gate, "Wait For Entered Scene", "FINISH ENTRY", "Silk Darkness?")
            || !LeadsTo(gate, "Fall In", "LAND", "Land")
            || !gate.GetState("Fall In").Actions.OfType<ScreenFaderAlpha>().Any(a => a.Enabled && a.EndAlpha.Value == 0f)
            || !LeadsTo(gate, "Land", "FINISHED", "Return Control")
            || !LeadsTo(gate, "Return Control", "ENCOUNTERED", "Encountered")
            || gate.GetState("Encountered") is not { } landed
            || !landed.Actions.OfType<SendEventToRegister>().Any(a => a.Enabled && a.eventName.Value == Landed)
            || encounter == null || !LeadsTo(control, "Encountered", Landed, "Lace Re-emerge")
            || !intro.GetComponents<EventRegister>().Any(r => r.isActiveAndEnabled && r.SubscribedEvent == Landed)
            || encounter.Actions.OfType<WaitBool>().Where(a => a.Enabled && a.finishEvent?.Name == Landed).ToArray()
                is not [var fallback])
        {
            return false;
        }

        // 非 door_entry 的门原本一秒后就让蕾丝现身，会抢在大黄蜂落地前。
        // 正常由落地事件立即推进。只在漏接时才用这个超时兜底。
        fallback.time = 8f;
        var at = door.transform.position;
        at.x = original.transform.position.x;
        door.transform.position = at;
        door.customEntryFSM = entry;
        door.customFade = original.customFade;
        pd.EncounteredLostLace = true;
        return true;
    }

    private static bool LeadsTo(Fsm fsm, string from, string via, string to) =>
        fsm.GetState(from)?.Transitions.Any(t => t.EventName == via && t.ToState == to) == true
        && fsm.GetState(to) != null;
}
