using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Godhome;

internal sealed class SpaLifeseed : MonoBehaviour
{
    private tk2dSprite? sprite;
    private BoxCollider2D? trigger;
    private Bounds original;
    internal static bool Collecting => collecting > 0;
    private static int collecting;
    private bool awaitingReward;

    internal void Killed()
    {
        if (isActiveAndEnabled && !awaitingReward)
        {
            awaitingReward = true;
            collecting++;
        }
    }

    private void OnDisable()
    {
        if (awaitingReward)
        {
            collecting--;
            awaitingReward = false;
        }
    }

    private void Start()
    {
        sprite = GetComponent<tk2dSprite>();
        // Health Flyer 的第一个框由 tk2d 更新，优先使用独立的触发框。
        trigger = GetComponents<BoxCollider2D>().LastOrDefault(box => box.enabled && box.isTrigger);
        if (sprite == null || trigger == null)
        {
            return;
        }
        original = new Bounds(trigger.offset, trigger.size);
        sprite.SpriteChanged += FitTrigger;
        FitTrigger(sprite);
    }

    private void FitTrigger(tk2dBaseSprite frame)
    {
        // 飞行和落地帧会伸出原触发框。每帧从原框取并集，保留原判定，不动落地检测。
        Bounds bounds = original;
        bounds.Encapsulate(frame.GetBounds());
        trigger!.offset = bounds.center;
        trigger.size = bounds.size;
    }

    private void OnDestroy()
    {
        if (sprite != null)
        {
            sprite.SpriteChanged -= FitTrigger;
        }
    }
}

[HarmonyPatch(typeof(HealthFlyer))]
internal static class SpaFlyerPatch
{
    // Heal 延迟 1.2 秒才决定把奖励交给谁，领奖前不切角色。
    [HarmonyPostfix, HarmonyPatch(nameof(HealthFlyer.Hit))]
    private static void AfterHit(HealthFlyer __instance, bool ___alive)
    {
        if (!___alive && __instance.TryGetComponent<SpaLifeseed>(out var seed))
        {
            seed.Killed();
        }
    }
}
