using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Godhome;

/// <summary>
/// [Godhome] HUD 上深海珍珠的护盾（PR #18）。每格面具下面都有一个“Deep Pearl Effect”，各自的 FSM（模板 health_deep_pearl_effect）
/// 收到血量、装备事件时对照 PlayerData：有蓝血时是最后一格蓝血，没有时是编号等于 health 的那格红血。
/// 我们直接写 PlayerData（拷回快照、带血进下一场）时它收不到事件，可能停在旧的那格，所以到场、坐稳后重查一次。
/// </summary>
internal static class PearlHud
{
    private readonly struct Slot
    {
        internal readonly PlayMakerFSM Fsm;
        internal readonly bool Blue;

        /// <summary>这格的编号：红血从 1 数，蓝血从 0 数（原版 FSM 的 Health Number）。读不到是 -1。</summary>
        internal readonly int Number;

        internal Slot(PlayMakerFSM fsm, bool blue, int number)
        {
            Fsm = fsm;
            Blue = blue;
            Number = number;
        }

        internal string State => Fsm.ActiveStateName;

        /// <summary>护盾该在这格上（和模板 FSM 的 Is Last Health? / Is Last Blue Health? 一样判）。</summary>
        internal bool Right(PlayerData pd) => Blue ? pd.healthBlue > 0 && Number + 1 == pd.healthBlue : pd.healthBlue <= 0 && Number == pd.health;

        /// <summary>护盾的图开着（充能到一半的也算；Recharging Idle、刚破裂时是关着的）。</summary>
        internal bool Drawn
        {
            get
            {
                GameObject? shield = Fsm.FsmVariables.FindFsmGameObject("Shield")?.Value;
                return shield != null && shield.activeInHierarchy;
            }
        }

        /// <summary>这格没有护盾。</summary>
        internal bool Idle => State is "Inert" or "Wait For HUD" or "Init";

        /// <summary>
        /// 护盾在这格上，正亮着、充能、破裂或者冒出来。这时再发一次血量变化没有好处：
        /// Recharging Hit 会走到 Recharging Idle，把充到一半的护盾收掉，再放一次破裂的特效和声音（实测）。
        /// Recharging Idle 不算在内：换配装后它停在那里不画护盾，重查会按剩下的次数把半成品画回来。
        /// </summary>
        internal bool Settled => State is "Glow" or "Already Up" or "Reappear" or "Burst" or "Burst Idle" or "Recharging Hit";
    }

    private static List<Slot> Slots(Transform health)
    {
        var slots = new List<Slot>();
        foreach (Transform mask in health)
        {
            Transform? effect = mask.Find("Deep Pearl Effect");
            PlayMakerFSM? fsm = effect != null && effect.gameObject.activeInHierarchy ? effect.GetComponent<PlayMakerFSM>() : null;
            if (fsm == null)
            {
                continue;
            }
            bool blue = mask.GetComponent("BlueHealth") != null;
            // 不能用 PlayMakerFSM.FindFsmOnGameObject：它只找启用着的，血格的显示 FSM 平时自己停用（实测读成 -1）。
            string display = blue ? "blue_health_display" : "health_display";
            PlayMakerFSM? numbers = mask.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == display);
            slots.Add(new Slot(fsm, blue, numbers != null ? numbers.FsmVariables.FindFsmInt("Health Number")?.Value ?? -1 : -1));
        }
        return slots;
    }

    private static Transform? Health()
    {
        GameCameras gc = GameCameras.SilentInstance;
        return gc != null && gc.hudCanvasSlideOut != null ? gc.hudCanvasSlideOut.transform.Find("Health") : null;
    }

    /// <summary>装着深海珍珠，而且没被第三种束缚封住。</summary>
    internal static bool Equipped
    {
        get
        {
            ToolItem pearl = GlobalSettings.Gameplay.DeepPearlTool;
            return pearl != null && pearl.Status.IsEquipped;
        }
    }

    /// <summary>让放错格的护盾按现在的血量重选位置。已经在对的那格上的不打扰，受击、充能的动画照常由原版放。</summary>
    internal static void Sync(PlayerData pd)
    {
        Transform? health = Health();
        if (health == null || pd == null || !Equipped)
        {
            return;
        }
        foreach (Slot slot in Slots(health))
        {
            // 编号读不到（以后游戏改了名字）就照发，和没有这一步时一样。
            if (slot.Number >= 0 && (slot.Right(pd) ? slot.Settled : slot.Idle))
            {
                continue;
            }
            // 只通知这一格的护盾。该监听器会按原版规则唤醒 FSM 并转发 HERO HEALTH CHANGE。
            // 不能广播 UPDATE BLUE HEALTH：那个事件会清掉玩家的蓝血。
            slot.Fsm.GetComponents<EventRegister>().FirstOrDefault(r => r.SubscribedEvent == "BLUE HEALTH UPDATE")?.ReceiveEvent();
        }
    }

    /// <summary>
    /// 自检用：只有最后一格血上有护盾；充满时（charged）那格还要真的画着。HUD 收着、找不到面具或编号时返回 null（没查成，不算通过）。
    /// </summary>
    internal static bool? Placed(PlayerData pd, bool charged)
    {
        GameCameras gc = GameCameras.SilentInstance;
        Transform? health = Health();
        if (health == null || !gc.IsHudVisible)
        {
            return null;
        }
        List<Slot> slots = Slots(health);
        if (slots.Count == 0 || slots.Any(s => s.Number < 0))
        {
            return null;
        }
        List<Slot> up = slots.Where(s => !s.Idle).ToList();
        return up.Count == 1 && up[0].Right(pd) && (!charged || up[0].Drawn);
    }

    /// <summary>自检用：哪几格上有护盾、各在什么状态。</summary>
    internal static string Describe()
    {
        Transform? health = Health();
        string up = health == null ? "" : string.Join(", ", Slots(health).Where(s => !s.Idle).Select(s => $"{(s.Blue ? "blue" : "red")}{s.Number} {s.State}{(s.Drawn ? "" : "（没画 / not drawn）")}"));
        return up.Length > 0 ? up : "none";
    }
}
