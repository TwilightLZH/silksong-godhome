using System.Collections.Generic;
using HarmonyLib;

namespace Godhome;

/// <summary>
/// [Godhome] 万神殿换场黑屏里的缚丝（0.13.2，B 站评论：换场前缚丝回的血到下一场面具消失、建筑师缚丝不回工具）。
/// ContinueRun 记下要带过去的血、丝、工具次数以后，旧场景还要放完转场才卸载；这段时间玩家能缚丝，
/// 回血（PlayerData.AddHealth）、花丝（PlayerData.TakeSilk）、建筑师纹章的现场打造（ToolItemManager.TryReplenishTools）
/// 都落在记下以后，进场后 ReapplyCarry 一改回去就没了。这里把这些变化加到要带过去的数上（ModeController.NoteLateCarry / NoteLateTools）。
/// 只在 PantheonRun.CarryLate 开着时记（旧场景一卸载就关），新场景里游戏自己的回满血不会算进来。
/// </summary>
[HarmonyPatch(typeof(PlayerData), nameof(PlayerData.AddHealth), new[] { typeof(int) })]
internal static class CarryLateHealPatch
{
    private static void Prefix(PlayerData __instance, out int __state) => __state = __instance.health;

    private static void Postfix(PlayerData __instance, int __state) =>
        ModeController.Instance?.NoteLateCarry(__instance, __instance.health - __state, 0, "回血 / heal");
}

[HarmonyPatch(typeof(PlayerData), nameof(PlayerData.TakeSilk), new[] { typeof(int) })]
internal static class CarryLateSilkPatch
{
    private static void Prefix(PlayerData __instance, out int __state) => __state = __instance.silk;

    private static void Postfix(PlayerData __instance, int __state) =>
        ModeController.Instance?.NoteLateCarry(__instance, 0, __instance.silk - __state, "花丝 / silk spent");
}

[HarmonyPatch(typeof(ToolItemManager), nameof(ToolItemManager.TryReplenishTools), new[] { typeof(bool), typeof(ToolItemManager.ReplenishMethod) })]
internal static class CarryLateToolsPatch
{
    private static void Prefix(bool doReplenish, out Dictionary<string, int>? __state)
    {
        __state = null;
        if (!doReplenish || ModeController.Instance is not { LateToolsOpen: true } || !PlayerData.HasInstance)
        {
            return;
        }
        PlayerData pd = PlayerData.instance;
        __state = new Dictionary<string, int>();
        foreach (var entry in pd.Tools.Enumerate())
        {
            if (entry.Value.IsUnlocked)
            {
                __state[entry.Key] = pd.GetToolData(entry.Key).AmountLeft;
            }
        }
    }

    private static void Postfix(Dictionary<string, int>? __state)
    {
        if (__state != null && PlayerData.HasInstance)
        {
            ModeController.Instance?.NoteLateTools(PlayerData.instance, __state);
        }
    }
}
