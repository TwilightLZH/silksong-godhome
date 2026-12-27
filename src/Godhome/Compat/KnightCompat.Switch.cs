using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Godhome;

internal static partial class KnightCompat
{
    private static bool usedKnight;
    private static FieldInfo pendingBlue = null!, facing = null!, grounded = null!;
    private static MethodInfo hazardMarker = null!;
    private static FieldInfo[] unsafeActions = Array.Empty<FieldInfo>();
    private static AccessTools.FieldRef<object, bool> shadow = null!;

    private static void BindSwitch(Type main)
    {
        Type states = heroStates.FieldType;
        pendingBlue = Field(main, "pendingKnightBlueHealth");
        hazardMarker = Method(dataType, "SetHazardRespawn", 2);
        facing = Field(states, "facingRight");
        grounded = Field(states, "onGround");
        shadow = AccessTools.FieldRefAccess<object, bool>(Field(states, "shadowDashing"));
        unsafeActions = new[] { "swimming", "dashing", "shadowDashing", "superDashing", "backDashing",
            "attacking", "wallSliding", "recoilFrozen", "recoiling", "invulnerable", "casting", "castRecoiling",
            "spellQuake", "focusing", "nailCharging", "freezeCharge" }.Select(n => Field(states, n)).ToArray();
    }

    private static bool ShadowDashing() => shadow(heroStates.GetValue(knightHero()));

    private sealed class Handoff
    {
        internal bool WasKnight, Right, Ground;
        internal float Feet;
        internal Vector2 Velocity;
        internal Vector3 Position;
        internal Vitals? Previous;
    }

    private static bool TogglePrefix(out Handoff? __state)
    {
        __state = null;
        if (quitting || ModeController.Instance is not { InMode: true } mc)
        {
            return true;
        }
        var hero = HeroController.SilentInstance;
        if (hero == null || !CanSwitch(mc, hero))
        {
            if (mc.State is LoomState.Fight or LoomState.Rest && !GameManager.instance.IsGamePaused())
            {
                mc.ShowNotice(L.Get("KNIGHT_SWITCH_BUSY"), 1.2f, error: false);
            }
            return false;
        }
        var knight = ActiveHero;
        var from = knight != null ? knight.transform : hero.transform;
        var state = knight != null ? heroStates.GetValue(knight) : null;
        __state = new Handoff
        {
            WasKnight = knight != null,
            Position = from.position,
            Feet = FeetOffset(from),
            Velocity = from.GetComponent<Rigidbody2D>().linearVelocity,
            Right = state != null ? facing.GetValue(state) is true : hero.cState.facingRight,
            Ground = state != null ? grounded.GetValue(state) is true : hero.cState.onGround,
            Previous = knight == null && usedKnight ? CaptureVitals() : null
        };
        return true;
    }

    private static bool CanSwitch(ModeController mc, HeroController hero)
    {
        GameManager gm = GameManager.instance;
        var c = hero.cState;
        if (mc.State is not (LoomState.Lobby or LoomState.Fight or LoomState.Rest)
            || gm == null || gm.GameState != GlobalEnums.GameState.PLAYING || gm.IsInSceneTransition
            || gm.IsGamePaused() || gm.RespawningHero || hero.DoingHazardRespawn || hero.IsInputBlocked()
            || Hk1Lobby.InteractionBlocked || Sanctum.Busy || InteractManager.BlockingInteractable != null
            || PlayerData.instance is not { atBench: false, isInventoryOpen: false, health: > 0 }
            || c.dead || c.transitioning || c.hazardDeath || c.hazardRespawning || c.isCaptured
            || c.isInCutsceneMovement || c.swimming || c.isBinding || SpaLifeseed.Collecting
            || (Active ? (int)pendingBlue.GetValue(owner) > 0 || bufferedFrame == Time.frameCount : gm.QueuedBlueHealth > 0)
            || (mc.State == LoomState.Fight && (HeroInvincibilitySource.IsActive || IntroOrOutro(mc))))
        {
            return false;
        }
        if (ActiveHero is { } knight)
        {
            object state = heroStates.GetValue(knight);
            return !Busy && health(knightData()!) > 0 && accepting(knight) && !relinquished(knight)
                && hero.acceptingInput && !hero.controlReqlinquished
                && !unsafeActions.Any(field => field.GetValue(state) is true);
        }
        return hero.acceptingInput && !hero.controlReqlinquished && !c.recoiling && !c.recoilFrozen
            && !c.invulnerable && !c.attacking && !c.casting && !c.focusing && !c.dashing && !c.shadowDashing
            && !c.wallSliding && !c.isHarpoonDashing && !c.isUsingSilkSkill && !c.isToolThrowing && !c.spellQuake
            && !c.superDashing && !c.backDashing && !c.airDashing && !c.castRecoiling
            && !c.nailCharging && !c.freezeCharge;
    }

    // KeepHornet 换回原来的碰撞框后，中心到脚底的距离变了。使用本地框，不依赖物理同步。
    private static float FeetOffset(Transform hero) => hero.TryGetComponent<BoxCollider2D>(out var box)
        ? (box.offset.y - box.size.y * 0.5f) * hero.lossyScale.y : 0f;

    private static void TogglePostfix(Handoff? __state)
    {
        if (__state == null || __state.WasKnight == Active)
        {
            return;
        }
        // KeepHornet 只在 Update 跟随，刚切换时可能差一帧。同步物理，不跨角色复制存档。
        var hornet = HeroController.SilentInstance;
        var knight = ActiveHero;
        var target = knight != null ? knight.transform : hornet.transform;
        var p = __state.Position;
        p.z = target.position.z;
        p.y += __state.Feet - FeetOffset(target);
        target.position = p;
        target.GetComponent<Rigidbody2D>().linearVelocity = __state.Velocity;
        if (knight != null)
        {
            // 首次创建时 KeepHornet.Start 还会从大黄蜂抄一次位置。
            hornet.transform.position = new Vector3(p.x, p.y, hornet.transform.position.z);
            grounded.SetValue(heroStates.GetValue(knight), __state.Ground);
            Face(__state.Right);
            // 大黄蜂进房时，KIS 不会把新场地的落刺复活点写给未启用的小骑士。
            PlayerData pd = PlayerData.instance;
            bool right = pd.hazardRespawnFacing switch
            {
                HazardRespawnMarker.FacingDirection.Left => false,
                HazardRespawnMarker.FacingDirection.Right => true,
                _ => __state.Right
            };
            hazardMarker.Invoke(knightData(), new object[] { pd.hazardRespawnLocation, right });
            if (snapshot != null)
            {
                if (!usedKnight)
                {
                    usedKnight = true;
                    // 初次实例化时 KIS 要到 Start 才给 hero.playerData 赋值。
                    object kd = knightData()!;
                    health(kd) = MaxHealth(kd);
                    soul(kd) = soulMax(kd);
                    reserve(kd) = (bound & Binding.Silk) != 0 ? 0 : reserveMax(kd);
                    Refresh(false, false);
                }
                else
                {
                    RestoreVitals(__state.Previous, false);
                }
            }
            refreshMasks = true;
        }
        else
        {
            hornet.cState.onGround = __state.Ground;
            if (__state.Right) hornet.FaceRight();
            else hornet.FaceLeft();
            hornet.RefreshSilk();
            EventRegister.SendEvent(EventRegisterEvents.HealthUpdate);
        }
    }
}
