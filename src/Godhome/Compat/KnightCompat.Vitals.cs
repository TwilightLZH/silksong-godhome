using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using UnityEngine;

namespace Godhome;

internal static partial class KnightCompat
{
    internal sealed class Vitals
    {
        internal readonly object Data;
        internal int Hp;
        internal readonly int Blue;
        internal int Soul, Reserve;

        internal Vitals(object kd)
        {
            Data = kd;
            Hp = health(kd);
            Blue = healthBlue(kd);
            Soul = soul(kd);
            Reserve = reserve(kd);
        }
    }

    internal static Vitals? CaptureVitals() => Installed && usedKnight && knightData() is object kd
        && ReferenceEquals(kd, snapshotOwner) ? new Vitals(kd) : null;

    // 仅限本场确已交棒、下一场尚未接手的时间。正常开战、休息、复活不受影响。
    private static bool AllowFullHeal(object __instance)
    {
        if (!ReferenceEquals(snapshotOwner, __instance) || health(__instance) <= 0
            || ModeController.Instance is not { Run: { } run } mc)
        {
            return true;
        }
        // 两个角色的进场通知未必同一帧到达，先到的会消费 Carry。
        return run.KnightCarry == null && !(Active && run.Index > 0 && mc.State == LoomState.Fight
            && transitioning(heroStates.GetValue(knightHero())));
    }

    private static void NoteLateHeal(object __instance)
    {
        if (ModeController.Instance?.Run is { CarryLate: true, KnightCarry: { } v }
            && ReferenceEquals(v.Data, __instance))
        {
            v.Hp = health(__instance);
            v.Soul = soul(__instance);
            v.Reserve = reserve(__instance);
        }
    }

    internal static void RestoreVitals(Vitals? v, bool refill)
    {
        if (v == null || v.Hp <= 0 || !ReferenceEquals(v.Data, knightData()) || !ReferenceEquals(v.Data, snapshotOwner))
        {
            return;
        }
        object kd = v.Data;
        if (health(kd) <= 0 || (Active && Respawning))
        {
            return;
        }
        int max = MaxHealth(kd);
        // 切场期间仍可能收到蓝虫延迟交付，不能把新增的蓝血抹掉。
        int hp = refill && Active ? max : Math.Min(max, v.Hp);
        if (hp != health(kd) || healthBlue(kd) < v.Blue)
        {
            GodhomePlugin.Log.LogInfo($"[Godhome] Knight carry {GameManager.instance.GetSceneNameString()} hp {health(kd)}→{hp}, blue {healthBlue(kd)} (carried {v.Blue})");
        }
        health(kd) = hp;
        healthBlue(kd) = Math.Max(v.Blue, healthBlue(kd));
        soul(kd) = Mathf.Clamp(v.Soul, 0, soulMax(kd));
        reserve(kd) = (bound & Binding.Silk) != 0 ? 0 : Mathf.Clamp(v.Reserve, 0, reserveMax(kd));
        if (Active)
        {
            refreshMasks = true;
            Refresh(false, false);
        }
    }

    private static bool refreshMasks;
    private static float nextHudCheck;
    private static readonly List<PlayMakerFSM> maskFsms = new();
    private static readonly HashSet<int> shown = new();

    // 只检查小骑士自己的 Health 子树。另一套 HUD 的全局 REMOVE BLUE HEALTH
    // 可能删除已画的蓝血而不减少数据。借用 Add Existing? 只画缺少的编号，不再加血。
    private static void CheckKnightHud()
    {
        if (!Active || Busy || (!refreshMasks && Time.unscaledTime < nextHudCheck))
        {
            return;
        }
        nextHudCheck = Time.unscaledTime + 0.25f;
        if (hudObject?.GetValue(owner) is not GameObject hud || hud == null || !hud.activeInHierarchy
            || hud.transform.Find("Health") is not { } root || knightData() is not object kd)
        {
            return;
        }
        int count = healthBlue(kd);
        int max = MaxHealth(kd);
        int hp = Math.Min(max, health(kd));
        bool redraw = refreshMasks;
        refreshMasks = false;
        root.GetComponentsInChildren(false, maskFsms);
        shown.Clear();
        PlayMakerFSM? control = null;
        foreach (var f in maskFsms)
        {
            if (f.FsmName == "health_display")
            {
                if (redraw)
                {
                    f.SendEvent("CHARM INDICATOR CHECK");
                }
                else
                {
                    SyncWhiteMask(f, hp, max);
                }
                continue;
            }
            if (f.FsmName == "Blue Health Control")
            {
                control = f;
            }
            if (f.FsmName != "blue_health_display" || f.ActiveStateName is "Health Reset" or "Destroy Self"
                || f.FsmVariables.FindFsmInt("Health Number") is not { } n || n.Value <= 0)
            {
                continue;
            }
            shown.Add(n.Value);
            if (n.Value <= count && f.ActiveStateName is "Idle" or "Appear" && !charmOn[27]!(kd))
            {
                // KIS 0.7.1 的 Blue Spawn X 与 Spawn Offset Multiplier，编号从 1 开始。
                var p = f.transform.localPosition;
                float x = -10.32f + 0.94f * (maxHealth(kd) + n.Value - 1);
                if (Mathf.Abs(p.x - x) > 0.01f)
                {
                    p.x = x;
                    f.transform.localPosition = p;
                }
            }
        }
        maskFsms.Clear();
        if (redraw || count <= 0 || charmOn[27]!(kd) || control == null || control.ActiveStateName != "Idle"
            || control.Fsm.GetState("Add Existing?") == null || control.FsmVariables.FindFsmInt("Blues Added") is not { } added
            || control.FsmVariables.FindFsmInt("Blue HP counter") is not { } left
            || control.FsmVariables.FindFsmInt("Joni HP Counter") is not { } joni)
        {
            return;
        }
        for (int i = 1; i <= count; i++)
        {
            if (!shown.Contains(i))
            {
                added.Value = i - 1;
                left.Value = 1;
                joni.Value = 0;
                control.SetState("Add Existing?");
                break;
            }
        }
    }

    // 直接从 Check if Full 进 Empty 时跳过了 Break? 的两次 SetMeshRenderer。
    // 此时状态已经为空，但上一轮的白面具还会叠在空槽上。只对齐静止帧，保留破碎、回复和封印。
    private static void SyncWhiteMask(PlayMakerFSM f, int hp, int max)
    {
        if (!f.isActiveAndEnabled || f.ActiveStateName is not ("Idle" or "Empty")
            || f.FsmVariables.FindFsmInt("Health Number") is not { } n || n.Value < 1 || n.Value > max)
        {
            return;
        }
        bool full = n.Value <= hp;
        string want = full ? "Idle" : "Empty";
        if (f.ActiveStateName != want)
        {
            f.SetState(want);
        }
        SetVisible(f.gameObject, !full);
        SetVisible(f.FsmVariables.FindFsmGameObject("Idle Sprite")?.Value, full);
        SetVisible(f.FsmVariables.FindFsmGameObject("Idle Sprite Other")?.Value, false);
        SetVisible(f.FsmVariables.FindFsmGameObject("Bound Sprite")?.Value, false);

        static void SetVisible(GameObject? go, bool show)
        {
            if (go != null && go.TryGetComponent<MeshRenderer>(out var mesh) && mesh.enabled != show)
            {
                mesh.enabled = show;
            }
        }
    }
}
