using System;
using HarmonyLib;

namespace Godhome;

/// <summary>
/// 神居的念珠供念珠炮免费使用；甲壳碎片在新建存档、挑战开始和坐稳长椅时补满，制作工具按原价扣除。
/// </summary>
internal static class GodhomeResources
{
    internal const int FullShards = 800;
    private const int Reserve = 9999;

    /// <summary>念珠储备不超过游戏上限；上限尚未加载时沿用默认值。</summary>
    internal static int RosaryTarget()
    {
        int cap = Reserve;
        try
        {
            cap = GlobalSettings.Gameplay.GetCurrencyCap(CurrencyType.Money);
        }
        catch (Exception)
        {
            // 设置还没加载（极早期）：下一次补给再按上限来。
        }
        return Math.Max(1, Math.Min(cap, Reserve));
    }

    internal static int RefillRosaries(PlayerData? pd)
    {
        if (!GodhomeSave.IsGodhome(pd))
        {
            return 0;
        }
        int geo = RosaryTarget();
        if (pd!.geo >= geo)
        {
            return 0;
        }
        pd.geo = geo;
        return 1;
    }

    internal static void RefillShards(PlayerData pd)
    {
        if (ReferenceEquals(pd, Current()))
        {
            pd.ShellShards = FullShards;
            CurrencyCounter.ToValue(FullShards, CurrencyType.Shard);
        }
    }

    /// <summary>
    /// 只接受当前实时神居对象。保存时 GameManager 临时指向快照副本、PlayerData.instance 仍是实时对象，
    /// 此处要求两个入口引用相同，不补写保存副本，也不修改已经离开的旧档。
    /// </summary>
    internal static PlayerData? Current()
    {
        GameManager gm = GameManager.UnsafeInstance;
        if (gm == null || !PlayerData.HasInstance)
        {
            return null;
        }
        PlayerData pd = PlayerData.instance;
        return ReferenceEquals(pd, gm.playerData) && GodhomeSave.IsGodhome(pd) ? pd : null;
    }

    /// <summary>PlayMaker 等也会用按名字访问整数的入口，只照顾念珠字段和当前实时神居对象。</summary>
    internal static void RefillField(PlayerData? pd, string intName)
    {
        if (intName != nameof(PlayerData.geo) ||
            pd == null || !ReferenceEquals(pd, Current()))
        {
            return;
        }
        if (RefillRosaries(pd) > 0)
        {
            Restored++;
        }
    }

    /// <summary>ModeController 每帧调：游戏直接改字段（不走任何入口）的扣款在下一帧补回。</summary>
    internal static void Tick()
    {
        if (RefillRosaries(Current()) > 0)
        {
            Restored++;
        }
    }

    /// <summary>通用整数入口（IntAdd/SetInt/DecrementInt/GetInt）和每帧补给把被直接改少的余额补回去的次数（调试用）。</summary>
    internal static int Restored { get; private set; }

    /// <summary>免掉的扣款次数（调试核对念珠炮这类入口真的走到了这里）。</summary>
    internal static int Waived { get; private set; }

    /// <summary>只修改正向扣款。0/负数的原始语义不变；不跳过原方法的通知、排队等工作。</summary>
    internal static void ProtectRosarySpend(PlayerData? pd, ref int amount)
    {
        if (amount <= 0 || pd == null || !ReferenceEquals(pd, Current()))
        {
            return;
        }
        RefillRosaries(pd);
        amount = 0;
        Waived++;
    }
}

/// <summary>退出原版记忆区域时，HeroItemsState.Apply 会还原进入时的碎片。神居挑战沿用当前余额。</summary>
[HarmonyPatch(typeof(HeroItemsState), nameof(HeroItemsState.Apply))]
internal static class GodhomeMemoryShardsPatch
{
    private static void Prefix(ref HeroItemsState __instance)
    {
        if (__instance.IsRecorded && GodhomeResources.Current() is { } pd)
        {
            __instance.ShellShards = pd.ShellShards;
        }
    }
}

/// <summary>念珠炮查询念珠余额时也补齐，覆盖演出直接清零后首次使用的条件检查。</summary>
[HarmonyPatch(typeof(CurrencyManager), nameof(CurrencyManager.GetCurrencyAmount), new[] { typeof(CurrencyType) })]
internal static class GodhomeResourceQueryPatch
{
    private static void Prefix(CurrencyType type)
    {
        if (type == CurrencyType.Money)
        {
            GodhomeResources.RefillRosaries(GodhomeResources.Current());
        }
    }
}

/// <summary>
/// 货币队列的总入口：CurrencyManager.TakeCurrency/TakeGeo、HeroController.TakeCurrency/TakeGeo
/// 都调 ChangeCurrency(-amount)（反编译 CurrencyManager.cs、HeroController.cs）。在这里把扣款改成 0，
/// HUD 计数器也就不会播“-N”再跳回去（审查 PR #1：原来只拦 CurrencyManager.TakeCurrency，主角那条路的计数器照样减）。
/// 加钱（正数）不动；原方法照常执行。
/// </summary>
[HarmonyPatch(typeof(CurrencyManager), nameof(CurrencyManager.ChangeCurrency),
    new[] { typeof(int), typeof(CurrencyType), typeof(bool) })]
internal static class GodhomeResourceSpendPatch
{
    private static void Prefix(CurrencyType type, ref int amount)
    {
        if (amount < 0 && type == CurrencyType.Money)
        {
            int spend = -amount;
            GodhomeResources.ProtectRosarySpend(GodhomeResources.Current(), ref spend);
            amount = -spend;
        }
    }
}

/// <summary>游戏动作也可能直接调用 PlayerData，仍只保护当前神居对象。</summary>
[HarmonyPatch(typeof(PlayerData), nameof(PlayerData.TakeGeo), new[] { typeof(int) })]
internal static class GodhomeGeoSpendPatch
{
    private static void Prefix(PlayerData __instance, ref int amount) => GodhomeResources.ProtectRosarySpend(__instance, ref amount);
}

/// <summary>通用字段读取先补齐，使 FSM 的余额门槛看到真实储备；其余 PlayerData 整数完全不动。</summary>
[HarmonyPatch(typeof(PlayerData), nameof(PlayerData.GetInt), new[] { typeof(string) })]
internal static class GodhomeResourceIntQueryPatch
{
    private static void Prefix(PlayerData __instance, string intName) => GodhomeResources.RefillField(__instance, intName);
}

/// <summary>这些通用写入口仍先执行游戏逻辑，再恢复储备，避免漏掉直接改整数的工具/FSM。</summary>
[HarmonyPatch(typeof(PlayerData), nameof(PlayerData.SetInt), new[] { typeof(string), typeof(int) })]
internal static class GodhomeResourceIntSetPatch
{
    private static void Postfix(PlayerData __instance, string intName) => GodhomeResources.RefillField(__instance, intName);
}

[HarmonyPatch(typeof(PlayerData), nameof(PlayerData.IntAdd), new[] { typeof(string), typeof(int) })]
internal static class GodhomeResourceIntAddPatch
{
    private static void Postfix(PlayerData __instance, string intName) => GodhomeResources.RefillField(__instance, intName);
}

[HarmonyPatch(typeof(PlayerData), nameof(PlayerData.DecrementInt), new[] { typeof(string) })]
internal static class GodhomeResourceIntDecrementPatch
{
    private static void Postfix(PlayerData __instance, string intName) => GodhomeResources.RefillField(__instance, intName);
}
