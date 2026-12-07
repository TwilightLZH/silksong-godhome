using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Godhome;

/// <summary>
/// [Godhome] 万神殿自检：神居存档里换工具、扔工具不报错（PR #10 复审时发现的回归）。
/// 神居存档里不弹按键提醒时曾经连 ControlReminder.AddReminder 也拦了，ToolItemManager 的三个工具提示
/// 每个场景靠它拿 Owner，拿不到以后 SetEquippedTools（换装）、ReportBoundAttackToolUsed（扔刚换上的红色工具）
/// 调它们的 Disappear 就是空引用，换装存不上（RewardMsgPatches.cs 的 ControlReminderSuppressPatch）。
/// 这里在大厅照物品栏的做法走一遍：三个提示都有 Owner；红色槽换上一件别的红色工具 → 扔出去 → 换回原来的，
/// 三步都不报错，最后配装和开头一样。lastEquippedAttackTool 也还原。
/// </summary>
internal static class ToolReminderCheck
{
    private static readonly string[] Names = { "toolOverrideReminder", "equipChangedToolSingleReminder", "equipChangedToolModifierReminder" };

    private const string What = "换工具、扔工具不报错 / equipping and using tools works (tool reminders)";

    private static string? Try(Action a)
    {
        try
        {
            a();
            return null;
        }
        catch (Exception e)
        {
            return $"{e.GetType().Name}: {e.Message} @ {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}";
        }
    }

    internal static void Run(Action<string, bool, string> check)
    {
        try
        {
            ToolItemManager tim = ToolItemManager.Instance;
            FieldInfo owner = AccessTools.Field(typeof(ControlReminder.ConfigBase), "Owner");
            FieldInfo last = AccessTools.Field(typeof(ToolItemManager), "lastEquippedAttackTool");
            var missing = new List<string>();
            foreach (string n in Names)
            {
                object? cfg = AccessTools.Field(typeof(ToolItemManager), n)?.GetValue(tim);
                if (cfg != null && !(owner.GetValue(cfg) is UnityEngine.Object o && o != null))
                {
                    missing.Add(n);
                }
            }
            string owners = missing.Count == 0 ? "三个提示都有 Owner / all reminders have an Owner" : "没有 Owner / no Owner: " + string.Join(",", missing);

            PlayerData pd = PlayerData.instance;
            string crestId = pd.CurrentCrestID;
            ToolCrest crest = ToolItemManager.GetCrestByName(crestId);
            var slots = pd.ToolEquips.GetData(crestId).Slots;
            var original = new List<string>();
            for (int i = 0; i < crest.Slots.Length; i++)
            {
                original.Add(slots != null && i < slots.Count ? slots[i].EquippedTool : null!);
            }
            int idx = Array.FindIndex(crest.Slots, s => s.Type == ToolItemType.Red);
            ToolItem? red = idx < 0 ? null : ToolItemManager.GetUnlockedTools()
                .FirstOrDefault(t => t != null && t.Type == ToolItemType.Red && !original.Contains(t.name));
            if (idx < 0 || red == null)
            {
                check(What, missing.Count == 0, $"{owners}；纹章 / crest {crestId} 没有红色槽或没有别的红色工具，换装那几步不试 / no red slot or spare red tool, equip steps skipped");
                return;
            }
            object? lastBefore = last.GetValue(tim);
            var withRed = new List<string>(original);
            withRed[idx] = red.name;
            string? e1 = Try(() => ToolItemManager.SetEquippedTools(crestId, withRed));
            AttackToolBinding binding = ToolItemManager.GetAttackToolBinding(red) ?? AttackToolBinding.Neutral;
            string? e2 = Try(() => ToolItemManager.ReportBoundAttackToolUsed(binding));
            string? e3 = Try(() => ToolItemManager.SetEquippedTools(crestId, original));
            var after = pd.ToolEquips.GetData(crestId).Slots;
            bool restored = original.Select((t, i) => (t ?? "") == (after != null && i < after.Count ? after[i].EquippedTool ?? "" : "")).All(x => x);
            last.SetValue(tim, lastBefore);
            bool ok = missing.Count == 0 && e1 == null && e2 == null && e3 == null && restored;
            check(What, ok,
                $"{owners}；纹章 / crest {crestId} 槽 / slot {idx}：{original[idx] ?? "-"} → {red.name}（{binding}）；"
                + $"换上 / equip {e1 ?? "ok"}；扔出去 / use {e2 ?? "ok"}；换回 / equip back {e3 ?? "ok"}；"
                + $"配装{(restored ? "还原了 / restored" : "没还原 / NOT restored")}：{string.Join(",", (after ?? new List<ToolCrestsData.SlotData>()).Select(s => s.EquippedTool ?? "-"))}");
        }
        catch (Exception e)
        {
            check(What, false, "检查自己出错 / the check itself failed: " + e);
        }
    }
}
