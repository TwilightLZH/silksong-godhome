using System.Linq;
using HarmonyLib;

namespace Godhome;

/// <summary>
/// 变身动画已经开始时入水，原版 FSM CANCEL 会结算变身。反过来，生命籽可能在游泳时才入账。
/// 此时 EnterLifebloodStateQuick 会重新接管操作，等不到被泳姿覆盖的动画事件。
/// 只在神居温泉里跳过这次接管，沿用原版中断动画时的结算。
/// </summary>
internal sealed class SpringLifeblood
{
    private static readonly AccessTools.FieldRef<HeroController, bool> Queued =
        AccessTools.FieldRefAccess<HeroController, bool>("queuedLifeBloodState");

    private HeroController? pending;

    private static bool Ready(HeroController hero, GameManager gm) =>
        ReferenceEquals(hero, HeroController.SilentInstance) && !hero.cState.dead && !hero.cState.hazardRespawning
        && gm != null && !gm.IsInSceneTransition && GodhomeSave.IsGodhome(gm)
        && gm.playerData.health > 0 && !gm.playerData.atBench
        && gm.playerData.healthBlue >= Constants.MAX_BLUE_HEALTH && !KnightCompat.Active;

    internal void CheckOnEntry()
    {
        // 先满九格、还没开始播动画就入水时，FSM CANCEL 可能没有接到变身。
        // 只接手仍在等结算的 Hit Max，不能让已变身的角色反复进水回血。
        var hero = HeroController.SilentInstance;
        if (hero == null || !hero.IsInLifebloodState || !Ready(hero, GameManager.UnsafeInstance))
        {
            return;
        }
        var gc = GameCameras.SilentInstance;
        if (gc != null && gc.hudCanvasSlideOut != null && gc.hudCanvasSlideOut.transform.Find("Health") is { } health
            && health.GetComponents<PlayMakerFSM>().Any(f => f.FsmName == "Blue Health Control" && f.ActiveStateName == "Hit Max"))
        {
            Defer(hero);
        }
    }

    internal bool Defer(HeroController hero)
    {
        if (!hero.cState.swimming || !Ready(hero, GameManager.UnsafeInstance))
        {
            return false;
        }
        pending = hero;
        return true;
    }

    internal void FinishPending()
    {
        var hero = pending;
        pending = null;
        // 同帧跳出水面也要完成已经接下的变身。坐下、死亡或换场则作废。
        if (hero == null || !hero.IsInLifebloodState || !Ready(hero, GameManager.UnsafeInstance))
        {
            return;
        }
        // 等 Blue Health Control 进入 Hit Max 后再发刷新。已结算过的 healthBlue 已清零，
        // 绝不重放回血，也不清掉 GameManager 里剩下的生命籽。
        Queued(hero) = false;
        hero.HitMaxBlueHealthBurst();
    }
}

[HarmonyPatch(typeof(HeroController))]
internal static class SpringLifebloodPatch
{
    // 同时捡到多只生命籽时，第九格之后可能还在排队，原版不会调 Quick。
    // 只记录这次跨过上限，仍由原版设置 IsInLifebloodState。
    [HarmonyPrefix, HarmonyPatch(nameof(HeroController.HitMaxBlueHealth))]
    private static void HitMax(HeroController __instance)
    {
        if (!__instance.IsInLifebloodState)
        {
            Hk1SpringSurface.CurrentSpring?.Defer(__instance);
        }
    }

    [HarmonyPrefix, HarmonyPatch(nameof(HeroController.EnterLifebloodStateQuick))]
    private static bool Quick(HeroController __instance) =>
        !__instance.IsInLifebloodState || Hk1SpringSurface.CurrentSpring?.Defer(__instance) != true;
}
