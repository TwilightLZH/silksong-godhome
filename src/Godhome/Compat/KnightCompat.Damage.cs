using System;
using System.Collections;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using UnityEngine;

namespace Godhome;

internal static partial class KnightCompat
{
    private static int bufferedFrame = -1;

    /// <summary>缓冲着的那一下碰到时算好的伤害和来源。结算时来源可能已经关掉、回收了（很多攻击一碰到人就关判定）。</summary>
    private static int contactAmount;
    private static GameObject? contactSource;

    /// <summary>同一拍里还碰到了坠落坑：先挨那一下，再送回复活点。</summary>
    private static int pitFrame = -1;

    private static AccessTools.FieldRef<object, bool> shadow = null!;
    private static MethodInfo dieFromHazard = null!;

    private static void PatchDamage(Harmony harmony, Type hero)
    {
        Type box = AccessTools.TypeByName("Knight.HeroBox") ?? throw new MissingMemberException("Knight.HeroBox");
        MethodInfo check = Method(box, "CheckForDamage", 1), apply = Method(box, "ApplyBufferedHit", 0);
        foreach (string field in new[] { "damagingObject", "damageDealt", "hazardType", "collisionSide", "isHitBuffered" })
        {
            Field(box, field);
        }
        shadow = AccessTools.FieldRefAccess<object, bool>(Field(heroStates.FieldType, "shadowDashing"));
        dieFromHazard = Method(hero, "DieFromHazard", 2);
        harmony.Patch(check, prefix: new HarmonyMethod(typeof(KnightCompat), nameof(BufferContact)) { priority = Priority.First });
        harmony.Patch(apply, prefix: new HarmonyMethod(typeof(KnightCompat), nameof(ResolveContact)) { priority = Priority.Last },
            postfix: new HarmonyMethod(typeof(KnightCompat), nameof(AfterContact)));
    }

    private static bool ShadowDashing() => shadow(heroStates.GetValue(knightHero()));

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
        if (d.hazardType == HazardType.RESPAWN_PIT)
        {
            // 坠落坑不扣血，不占用那一下的位置：有还没结算的攻击就等它结算完。
            if (___isHitBuffered && bufferedFrame == Time.frameCount)
            {
                pitFrame = Time.frameCount;
            }
            else
            {
                PitRespawn();
            }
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
            contactAmount = amount;
            contactSource = d.gameObject;
            bufferedFrame = Time.frameCount;
        }
        return false;
    }

    // 和游戏自己的 HeroBox 一样只看组件开没开，不看物体：攻击自己的碰撞回调可能先跑，把物体关掉，那也是碰到了。
    private static bool CanHit(DamageHero d) => d.enabled && d.CanCauseDamage && !Untouchable();

    private static bool Untouchable() => HeroInvincibilitySource.IsActive || ShadowDashing() || IntroOrOutro(ModeController.Instance!);

    // KIS 在 CheckForDamage 的后缀才记下火焰标记，即时结算和粒子会读到上次的值。
    // 在其前缀之后按本次来源重算。即使取消也让原方法走完，清掉缓冲位。
    // 缓冲的那一下用碰到时算好的数：和游戏自己的 HeroBox 一样，碰到就算数，来源随后关掉也照样扣血。
    private static void ResolveContact(GameObject ___damagingObject, ref int ___damageDealt, int ___hazardType)
    {
        int amount = bufferedFrame == Time.frameCount ? contactAmount : 0;
        bool ours = amount > 0 && ReferenceEquals(contactSource, ___damagingObject);
        contactAmount = 0;
        contactSource = null;
        if (!InGodhome)
        {
            return;
        }
        if (Untouchable())
        {
            ___damageDealt = 0;
        }
        else if (___hazardType <= (int)HazardType.ENEMY && ours)
        {
            ___damageDealt = amount;
        }
        else if (___damagingObject != null && ___damagingObject.TryGetComponent<DamageHero>(out var d))
        {
            // 尖刺、爆炸这些当场就结算，会盖掉同一拍里先碰到、还没结算的那一下：两下取较高的，和游戏自己的 HeroBox 一样。
            ___damageDealt = Math.Max(amount, CanHit(d) ? ContactDamage(d.damageDealt, d.hazardType, d.damagePropertyFlags) : 0);
        }
    }

    private static void AfterContact()
    {
        if (pitFrame == Time.frameCount && InGodhome)
        {
            pitFrame = -1;
            PitRespawn();
        }
    }

    // 坠落坑不扣血，只把人送回复活点（游戏的 HeroController.TakeDamage 也是伤害改 0、照样走 DieFromHazard）。
    // 小骑士的 TakeDamage 见到 0 就直接返回，所以自己走这一步。
    private static void PitRespawn()
    {
        if (!Busy && knightHero() is { } knight && health(knightData()!) > 0)
        {
            knight.StartCoroutine((IEnumerator)dieFromHazard.Invoke(knight, new object[] { HazardType.PIT, 0f }));
        }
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
