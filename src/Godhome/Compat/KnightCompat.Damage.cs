using System;
using GlobalEnums;
using HarmonyLib;
using UnityEngine;

namespace Godhome;

internal static partial class KnightCompat
{
    private static int bufferedFrame = -1;

    private static void PatchDamage(Harmony harmony)
    {
        Type box = AccessTools.TypeByName("Knight.HeroBox") ?? throw new MissingMemberException("Knight.HeroBox");
        harmony.Patch(Method(box, "CheckForDamage", 1),
            prefix: new HarmonyMethod(typeof(KnightCompat), nameof(BufferContact)) { priority = Priority.First });
        harmony.Patch(Method(box, "ApplyBufferedHit", 0),
            prefix: new HarmonyMethod(typeof(KnightCompat), nameof(ResolveContact)) { priority = Priority.Last });
    }

    private static bool InGodhome => Active && ModeController.Instance is { InMode: true };

    // 加蒙德的冲锋在 Setup 1 之前只是进场演出。壳王从死亡硬直到判胜后仍留有碰撞框。
    private static bool IntroOrOutro(ModeController mc) =>
        (mc.CurrentBoss?.Id == "garmond_zaza" && mc.State is LoomState.ToFight or LoomState.Fight && !Arena.Started)
        || (mc.CurrentBoss?.Id == "crust_king_khann" && mc.State == LoomState.Won);

    // 原版同一拍内的敌人碰撞取较高值。保留造成该伤害的来源和方向，避免弱判定先开无敌。
    private static bool BufferContact(Component __instance, Collider2D __0, ref GameObject ___damagingObject,
        ref int ___damageDealt, ref int ___hazardType, ref CollisionSide ___collisionSide, ref bool ___isHitBuffered)
    {
        if (!InGodhome || __0 == null || !__0.TryGetComponent<DamageHero>(out var d)
            || FSMUtility.ContainsFSM(__0.gameObject, "damages_hero"))
        {
            return true;
        }
        if (!CanHit(d))
        {
            return false;
        }
        if (d.hazardType > HazardType.ENEMY)
        {
            return true;
        }
        int amount = ContactDamage(d.damageDealt, d.hazardType, d.damagePropertyFlags);
        if (amount > 0 && (!___isHitBuffered || amount > ___damageDealt))
        {
            bool right = (d.transform.position.x > __instance.transform.position.x) ^ d.InvertCollisionSide;
            ___collisionSide = d.OverrideCollisionSide ? d.CollisionSide : right ? CollisionSide.right : CollisionSide.left;
            ___damageDealt = amount;
            ___damagingObject = d.gameObject;
            ___hazardType = (int)d.hazardType;
            ___isHitBuffered = true;
            bufferedFrame = Time.frameCount;
        }
        return false;
    }

    private static bool CanHit(DamageHero d) => d.isActiveAndEnabled && d.CanCauseDamage
        && !HeroInvincibilitySource.IsActive && !ShadowDashing() && !IntroOrOutro(ModeController.Instance!);

    // KIS 在 CheckForDamage 的后缀才记下火焰标记，即时结算和粒子会读到上次的值。
    // 在其前缀之后按本次来源重算。即使取消也让原方法走完，清掉缓冲位。
    private static void ResolveContact(GameObject ___damagingObject, ref int ___damageDealt)
    {
        if (!InGodhome)
        {
            return;
        }
        ___damageDealt = ___damagingObject != null && ___damagingObject.TryGetComponent<DamageHero>(out var d) && CanHit(d)
            ? ContactDamage(d.damageDealt, d.hazardType, d.damagePropertyFlags) : 0;
    }

    internal static int ContactDamage(int amount, HazardType hazard, DamagePropertyFlags flags)
    {
        if (amount <= 0 || (flags & DamagePropertyFlags.HazardDamageOverride) != 0)
        {
            return amount;
        }
        return hazard switch
        {
            HazardType.SPIKES or HazardType.ACID or HazardType.COAL or HazardType.COAL_SPIKES or HazardType.ZAP => 1,
            HazardType.LAVA or HazardType.STEAM => 2,
            HazardType.RESPAWN_PIT => 0,
            _ when (flags & (DamagePropertyFlags.Flame | DamagePropertyFlags.Void)) != 0 => 2,
            _ => amount,
        };
    }
}
