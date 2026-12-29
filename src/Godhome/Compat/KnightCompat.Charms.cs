using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Godhome;

internal static partial class KnightCompat
{
    /// <summary>护符的开关改过，但小骑士当时不在场上，血量上限、攻速这些算好的数还是旧的。他上场时要重算。</summary>
    private static bool charmsStale
    {
        get => staleCharms != null && ReferenceEquals(staleCharms, knightData());
        set => staleCharms = value ? knightData() : null;
    }

    /// <summary>要重算的是哪一份数据。读了别的档就是另一份，不能带过去。</summary>
    private static object? staleCharms;

    private static MethodInfo? charmUpdate;

    // Knight.HeroController 自己拿着的那份数据，它的 Start 跑过才会赋值。没找到时当作跑过了。
    private static FieldInfo? heroData;
    private static AccessTools.FieldRef<object, int>? maxHealthBase, joniBlue;
    private static AccessTools.FieldRef<object, bool>? brokenHeart;

    /// <summary>第一次上场时要重新写一遍的落刺复活点（FinishFirstStart）。</summary>
    private static (Vector3 At, bool Right)? firstMarker;

    private static void BindCharms(Type hero)
    {
        heroData = Field(hero, "playerData");
        charmUpdate = Method(hero, "CharmUpdate", 0);
        var broken = AccessTools.FieldRefAccess<object, bool>(Field(dataType, "brokenCharm_23"));
        var joni = AccessTools.FieldRefAccess<object, int>(Field(dataType, "joniHealthBlue"));
        maxHealthBase = AccessTools.FieldRefAccess<object, int>(Field(dataType, "maxHealthBase"));
        brokenHeart = broken;
        joniBlue = joni;
    }

    /// <summary>小骑士的 Start 跑过了。第一次切成他的那一帧还没有，这时调他的 CharmUpdate 会报空引用。</summary>
    internal static bool Started => knightHero() is { } hero && hero != null
        && (heroData == null || ReferenceEquals(heroData.GetValue(hero), knightData()));

    private static bool CharmsReady => Active && Started && charmUpdate != null;

    /// <summary>小骑士缺血。只在 Active 时用。</summary>
    internal static bool Hurt => knightData() is { } kd && health(kd) < MaxHealth(kd);

    /// <summary>
    /// 拍快照前把血量上限算对。新存档里它写着 5，要等小骑士第一次上场（Start → CharmUpdate）才按护符算成 9。
    /// 第一次上场要是在战斗里，快照里就是 5，打完拷回来，以后再也不重算（第六十四轮实测：之后每场都只有 5 格）。
    /// 算法照它的 CharmUpdate：坚固之心 +2；乔尼的祝福白血只剩 1，其余变蓝血。
    /// </summary>
    private static void FixMaxHealth(object kd)
    {
        if (maxHealthBase == null || brokenHeart == null || joniBlue == null || maxHealthBase(kd) <= 0)
        {
            return;
        }
        int want = maxHealthBase(kd) + (charmOn[23]!(kd) && !brokenHeart(kd) ? 2 : 0);
        int joni = charmOn[27]!(kd) ? (int)(want * 1.4f) : 0;
        if (joni > 0)
        {
            want = 1;
        }
        int had = maxHealth(kd);
        if (had == want)
        {
            return;
        }
        if (CharmsReady)
        {
            Call(charmUpdate!);
        }
        else
        {
            maxHealth(kd) = want;
            joniBlue(kd) = joni;
            health(kd) = want;
        }
        GodhomePlugin.Log.LogInfo($"[Godhome] 小骑士的血量上限按护符算好 / corrected the Knight's maximum health: {had}→{maxHealth(kd)}");
    }

    /// <summary>
    /// 玩小骑士时，KIS 把大黄蜂 PlayerData 的每次 SetInt 都抄给他。坐椅子时大黄蜂重算自己的血量上限（10），他的 9 格也跟着变成 10
    /// （第六十五轮实测，0.27.0 起大厅里就这样）。他的上限只由自己的护符算，见 CharmUpdate，不走 SetInt。
    /// </summary>
    private static bool OwnMaxHealth(string __0) => __0 != "maxHealth" || ModeController.Instance is not { InMode: true };

    /// <summary>
    /// 第一次切成小骑士：他的 Start 到下一帧才跑，会把落刺复活点写成人现在的位置（可能在半空、在刺上方），
    /// 还会按护符重算一遍。跑完以后把该是的值写回去。
    /// </summary>
    private static void FinishFirstStart()
    {
        if (!Active || !Started)
        {
            return;
        }
        if (firstMarker is { } marker)
        {
            firstMarker = null;
            // 刚上场就掉进尖刺也要写：他复活时才读这个位置。
            if (!Busy || Respawning)
            {
                hazardMarker.Invoke(knightData(), new object[] { marker.At, marker.Right });
            }
        }
        if (charmsStale && CharmsReady && !Busy)
        {
            Refresh(true, false);
        }
    }
}
