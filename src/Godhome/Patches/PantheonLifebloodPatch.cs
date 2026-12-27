using System;
using HarmonyLib;

// 分析器不认 [HarmonyFinalizer]，HarmonyX 认（见 SavePatches.cs）。
#pragma warning disable HARMONIZE004

namespace Godhome;

/// <summary>
/// 万神殿途中不丢蓝血状态（issue #30：打完黑寡妇，下一场蓝血状态没了）。
/// 有的 Boss 收尾演出会清掉主角身上的效果（FSM 动作 ClearHeroEffects → HeroController.ClearEffects），蓝血状态（IsInLifebloodState）跟着没了。
/// 0.27.0 实测有四场：黑寡妇（Control 的 Hornet Connect）、尼莱斯、斯卡尔歌后卡梅莉塔、壳王卡汗；离开忆境时游戏也清一次。
/// 原版里这些演出后面是一段剧情，不接着打；万神殿里血、丝、蓝血都带到下一场，状态也该留着。
/// 只拦 ClearEffects 里的那一次，其余效果照清。长椅走 MaxHealth，照旧结束蓝血状态。
/// </summary>
[HarmonyPatch(typeof(HeroController), nameof(HeroController.ClearEffects))]
internal static class PantheonLifebloodPatch
{
    /// <summary>正在 ClearEffects 里（可能嵌套）。</summary>
    internal static int Clearing { get; private set; }

    [HarmonyPrefix]
    private static void Prefix() => Clearing++;

    [HarmonyFinalizer]
    private static Exception? Finalizer(Exception? __exception)
    {
        Clearing = Math.Max(0, Clearing - 1);
        return __exception;
    }
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.ResetLifebloodState))]
internal static class PantheonLifebloodKeepPatch
{
    private static bool Prefix(HeroController __instance)
    {
        ModeController? mc = ModeController.Instance;
        if (PantheonLifebloodPatch.Clearing == 0 || !__instance.IsInLifebloodState || mc?.Run == null
            || !ReferenceEquals(__instance, HeroController.SilentInstance))
        {
            return true;
        }
        // 最后一场打完要回大厅，不拦。还在去最后一场的路上时照拦：离开忆境的那次清除在换到下一场以后才来，那时已经算最后一场了。
        if (mc.Run.IsLast && mc.State is not (LoomState.ToFight or LoomState.ToRest or LoomState.Rest))
        {
            return true;
        }
        GodhomePlugin.Log.LogInfo($"[Godhome] 万神殿途中，蓝血状态留着 / pantheon: keeping the lifeblood state（{mc.State}，{mc.Run.Current.Id}）");
        return false;
    }
}