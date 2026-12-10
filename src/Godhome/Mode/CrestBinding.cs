using System.Collections.Generic;
using System.Linq;
using HarmonyLib;

namespace Godhome;

/// <summary>
/// 纹章束缚（PR #11；第三种束缚选“纹章”时生效，Bindings.CrestBound）只在读取装备、操作物品栏时生效。
/// 休息点可以换纹章或换开放槽里的装备。
/// </summary>
internal static class CrestBinding
{
    /// <summary>混合纹章各留一格丝技和红工具，同色按无方向、上、下的顺序选槽。纯色纹章保留无方向和上。</summary>
    internal static bool IsSlotOpen(ToolCrest crest, int index)
    {
        var slots = crest.Slots;
        ToolCrest.SlotInfo slot = slots[index];
        if (slot.Type is not (ToolItemType.Red or ToolItemType.Skill))
        {
            return false;
        }
        if (crest.name is "Toolmaster" or "Spell")
        {
            ToolItemType type = crest.name == "Toolmaster" ? ToolItemType.Red : ToolItemType.Skill;
            return slot.Type == type && slot.AttackBinding is AttackToolBinding.Neutral or AttackToolBinding.Up;
        }
        for (int i = 0; i < slots.Length; i++)
        {
            ToolCrest.SlotInfo other = slots[i];
            if (other.Type == slot.Type && (other.AttackBinding < slot.AttackBinding || (other.AttackBinding == slot.AttackBinding && i < index)))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>比对当前纹章真正装着的物品。空槽不借用别的方向，换纹章后直接按新布局判断。</summary>
    internal static bool AllowsTool(ToolItem? tool, AttackToolBinding? binding = null)
    {
        if (tool == null || tool.Type is not (ToolItemType.Red or ToolItemType.Skill))
        {
            return false;
        }
        ToolCrest crest = ToolItemManager.GetCrestByName(PlayerData.instance.CurrentCrestID);
        if (crest == null || crest.SaveData.Slots is not { } equipped)
        {
            return false;
        }
        var slots = crest.Slots;
        for (int i = 0; i < slots.Length && i < equipped.Count; i++)
        {
            if (slots[i].Type == tool.Type && equipped[i].EquippedTool == tool.name
                && (!binding.HasValue || slots[i].AttackBinding == binding.Value) && IsSlotOpen(crest, i))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsSealed(InventoryToolCrestSlot slot)
    {
        if (!Bindings.CrestBound)
        {
            return false;
        }
        // 附加的黄、蓝槽也一起封住。物品栏可能正在预览另一个纹章，要看这个槽的主人。
        if (slot.Type is not (ToolItemType.Red or ToolItemType.Skill))
        {
            return true;
        }
        ToolCrest? crest = slot.Crest?.CrestData;
        int index = slot.SlotIndex;
        return crest != null && index >= 0 && index < crest.Slots.Length && !IsSlotOpen(crest, index);
    }
}

[HarmonyPatch(typeof(ToolItemManager), nameof(ToolItemManager.IsToolEquipped), new[] { typeof(ToolItem), typeof(ToolEquippedReadSource) })]
internal static class BindCrestEquippedPatch
{
    private static void Postfix(ToolItem tool, ref bool __result)
    {
        if (__result && Bindings.CrestBound)
        {
            __result = CrestBinding.AllowsTool(tool);
        }
    }
}

[HarmonyPatch(typeof(ToolItemManager), nameof(ToolItemManager.IsToolEquipped), new[] { typeof(string) })]
internal static class BindCrestEquippedByNamePatch
{
    private static void Postfix(string name, ref bool __result)
    {
        if (__result && Bindings.CrestBound)
        {
            __result = CrestBinding.AllowsTool(ToolItemManager.GetToolByName(name));
        }
    }
}

/// <summary>放技能、扔工具和 HUD 都经这个重载。原版有按键回退，不能让封住或留空的方向借到另一格。</summary>
[HarmonyPatch(typeof(ToolItemManager), nameof(ToolItemManager.GetBoundAttackTool),
    new[] { typeof(AttackToolBinding), typeof(ToolEquippedReadSource), typeof(AttackToolBinding) },
    new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out })]
internal static class BindCrestAttackPatch
{
    private static void Postfix(AttackToolBinding binding, ref AttackToolBinding usedBinding, ref ToolItem __result)
    {
        // usedBinding 是原方法的 out 参数：用 ref 读原方法写进去的值。
        if (__result != null && Bindings.CrestBound && (binding != usedBinding || !CrestBinding.AllowsTool(__result, usedBinding)))
        {
            __result = null!;
        }
    }
}

/// <summary>只借用锁定外观。原生 IsLocked 仍按挂坠盒解锁记录读取，打开物品栏再保存配装时也能保留被封住的装备。</summary>
[HarmonyPatch(typeof(InventoryToolCrestSlot), "PlaySlotStateAnims")]
internal static class BindCrestSlotDisplayPatch
{
    private static void Prefix(InventoryToolCrestSlot __instance, ref bool isLocked, ref bool isUnlockReady)
    {
        if (CrestBinding.IsSealed(__instance))
        {
            isLocked = true;
            isUnlockReady = false;
        }
    }
}

[HarmonyPatch(typeof(InventoryToolCrestSlot), nameof(InventoryToolCrestSlot.Submit))]
internal static class BindCrestSlotSubmitPatch
{
    private static bool Prefix(InventoryToolCrestSlot __instance, ref bool __result)
    {
        if (!CrestBinding.IsSealed(__instance))
        {
            return true;
        }
        __result = true;
        return false;
    }
}

[HarmonyPatch(typeof(InventoryToolCrestSlot), "DoPlace")]
internal static class BindCrestSlotPlacePatch
{
    private static bool Prefix(InventoryToolCrestSlot __instance) => !CrestBinding.IsSealed(__instance);
}

/// <summary>
/// 拿起工具时游戏自己找空槽（InventoryItemToolManager.TryPickupOrPlaceTool → GetAvailableSlot / GetAvailableSlotCount），
/// 只看原生的 IsLocked，会把工具直接放进封住的槽（走 PlaceTool → SetEquipped，不经过上面的 Submit / DoPlace；合并 PR #11 时审查发现）。
/// 纹章束缚时封住的槽不算可用。
/// </summary>
[HarmonyPatch(typeof(InventoryItemToolManager), nameof(InventoryItemToolManager.GetAvailableSlot))]
internal static class BindCrestAvailableSlotPatch
{
    private static void Postfix(IEnumerable<InventoryToolCrestSlot> slots, ToolItemType toolType, ref InventoryToolCrestSlot __result)
    {
        if (__result == null || !CrestBinding.IsSealed(__result))
        {
            return;
        }
        InventoryToolCrestSlot? first = null;
        foreach (InventoryToolCrestSlot slot in slots)
        {
            if (slot.IsLocked || slot.Type != toolType || CrestBinding.IsSealed(slot))
            {
                continue;
            }
            first ??= slot;
            if (!slot.EquippedItem)
            {
                __result = slot;
                return;
            }
        }
        __result = first!;
    }
}

[HarmonyPatch(typeof(InventoryItemToolManager), "GetAvailableSlotCount")]
internal static class BindCrestAvailableSlotCountPatch
{
    private static void Postfix(IEnumerable<InventoryToolCrestSlot> slots, ToolItemType? toolType, bool checkEmpty, ref int __result)
    {
        if (__result <= 0 || slots == null || !Bindings.CrestBound)
        {
            return;
        }
        ToolItemType? type = toolType;
        bool empty = checkEmpty;
        __result = slots.Count(s => !s.IsLocked && !CrestBinding.IsSealed(s) && (!type.HasValue || s.Type == type) && (!empty || s.EquippedItem == null));
    }
}
