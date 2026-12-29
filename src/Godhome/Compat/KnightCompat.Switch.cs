using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Godhome;

internal static partial class KnightCompat
{
    private static bool usedKnight;
    private static FieldInfo? pendingBlue;
    private static FieldInfo facing = null!, grounded = null!;
    private static MethodInfo hazardMarker = null!;
    private static FieldInfo[] unsafeActions = Array.Empty<FieldInfo>();

    /// <summary>
    /// 0.7.1 按下切换键就在 ToggleKnight 里换人。它之后的版本里 ToggleKnight 只是登记一下，等动作结束才在 PerformSwitch 里换，
    /// 站位、速度、朝向也由它自己交接（按它 2026-12-26 的源码写的，那一版还没发布，没有实测）。
    /// </summary>
    private static bool queuedSwitch;

    /// <summary>这一次切换换人之前记下的东西，在 OnToggled 里用掉。</summary>
    private static Handoff? handoff;

    /// <summary>切成小骑士时大黄蜂的血、丝、蓝血。小骑士砍人、泡温泉时这些会跟着涨，切回来时放回去：两人各有各的。</summary>
    private static (int Hp, int Silk, int Blue)? parkedHornet;

    private static void PatchSwitch(Harmony harmony, Type main)
    {
        Type states = heroStates.FieldType;
        pendingBlue = main.GetField("pendingKnightBlueHealth", Any);
        hazardMarker = Method(dataType, "SetHazardRespawn", 2);
        facing = Field(states, "facingRight");
        grounded = Field(states, "onGround");
        unsafeActions = new[] { "swimming", "dashing", "shadowDashing", "superDashing", "backDashing",
            "attacking", "wallSliding", "recoilFrozen", "recoiling", "invulnerable", "casting", "castRecoiling",
            "spellQuake", "focusing", "nailCharging", "freezeCharge" }.Select(n => Field(states, n)).ToArray();
        MethodInfo toggle = Method(main, "ToggleKnight", 0);
        MethodInfo? perform = main.GetMethods(Any).FirstOrDefault(m => m.Name == "PerformSwitch"
            && m.GetParameters() is { Length: 2 } p && p[0].ParameterType == typeof(bool));
        HarmonyMethod First(string n) => new(AccessTools.Method(typeof(KnightCompat), n)) { priority = Priority.First };
        queuedSwitch = perform != null;
        if (perform != null)
        {
            harmony.Patch(toggle, prefix: First(nameof(RequestPrefix)));
            harmony.Patch(perform, prefix: First(nameof(PerformPrefix)));
        }
        else
        {
            harmony.Patch(toggle, prefix: First(nameof(TogglePrefix)), postfix: First(nameof(TogglePostfix)));
        }
    }

    /// <summary>途中切换接不上时的退路，和 0.27 一样：只有在大厅、人能自由活动时才切。</summary>
    private static void PatchLobbySwitch(Harmony harmony, Type main) => harmony.Patch(Method(main, "ToggleKnight", 0),
        prefix: new HarmonyMethod(typeof(KnightCompat), nameof(LobbyTogglePrefix)) { priority = Priority.First });

    private static bool LobbyTogglePrefix()
    {
        if (quitting || ModeController.Instance is not { InMode: true } mc)
        {
            return true;
        }
        if (mc.State != LoomState.Lobby || mc.Run != null)
        {
            mc.ShowNotice(L.Get("KNIGHT_SWITCH_IN_LOBBY"), 3f, error: false);
            return false;
        }
        HeroController hornet = HeroController.SilentInstance;
        // 大黄蜂的进场比小骑士晚走完，两边都到了才切。
        return hornet != null && !GameManager.instance.IsInSceneTransition && !hornet.cState.transitioning && !hornet.cState.dead
            && (Active ? !Busy && accepting(knightHero()!) && !relinquished(knightHero()!) : hornet.acceptingInput && !hornet.controlReqlinquished);
    }

    private sealed class Handoff
    {
        internal bool WasKnight, Right, Ground;
        internal float Feet;
        internal Vector2 Velocity;
        internal Vector3 Position;
        internal Vitals? Previous;
        internal (int Hp, int Silk, int Blue) Hornet;
    }

    private static bool TogglePrefix() => Prepare(mc => ModeAllows(mc) && ActionsDone());

    // 放行了却没有当场换人：说明它改成了先登记、过一会儿再换（PerformSwitch 也改了名）。站位和速度由它自己交接，别用按键那一刻的盖回去。
    private static void TogglePostfix()
    {
        if (!queuedSwitch && handoff is { } from && isKnight() == from.WasKnight && GameManager.instance.IsGameplayScene())
        {
            queuedSwitch = true;
            GodhomePlugin.Log.LogInfo("[Godhome] 小骑士模组改成了延后切换，站位由它自己处理 / the Knight mod now switches later; it handles position and speed itself");
        }
    }

    // 新版自己会等动作结束，这里只管神居的规矩：开场演出、换场、大厅面板开着时不切。
    private static bool RequestPrefix() => quitting || ModeController.Instance is not { InMode: true } mc || ModeAllows(mc) || Refuse(mc);

    private static bool PerformPrefix() => Prepare(ModeAllows);

    private static bool Prepare(Func<ModeController, bool> allowed)
    {
        handoff = null;
        if (quitting || ModeController.Instance is not { InMode: true } mc)
        {
            return true;
        }
        if (!allowed(mc))
        {
            return Refuse(mc);
        }
        ReclaimHornet();
        var hero = HeroController.SilentInstance;
        var knight = ActiveHero;
        var from = knight != null ? knight.transform : hero.transform;
        var state = knight != null ? heroStates.GetValue(knight) : null;
        PlayerData pd = PlayerData.instance;
        handoff = new Handoff
        {
            WasKnight = knight != null,
            Position = from.position,
            Feet = FeetOffset(from),
            Velocity = from.GetComponent<Rigidbody2D>().linearVelocity,
            Right = state != null ? facing.GetValue(state) is true : hero.cState.facingRight,
            Ground = state != null ? grounded.GetValue(state) is true : hero.cState.onGround,
            Previous = knight == null && usedKnight ? CaptureVitals() : null,
            Hornet = (pd.health, pd.silk, pd.healthBlue)
        };
        return true;
    }

    /// <summary>不让切：战斗和休息时说一声。总是返回 false。</summary>
    private static bool Refuse(ModeController mc)
    {
        if (mc.State is LoomState.Fight or LoomState.Rest && !GameManager.instance.IsGamePaused())
        {
            mc.ShowNotice(L.Get("KNIGHT_SWITCH_BUSY"), 1.2f, error: false);
        }
        return false;
    }

    /// <summary>神居这边能不能切：在大厅、战斗或休息点，没有换场、死亡、面板、坐着、游泳、开场演出，也没有还没到账的蓝血。</summary>
    private static bool ModeAllows(ModeController mc)
    {
        GameManager gm = GameManager.instance;
        var hero = HeroController.SilentInstance;
        if (hero == null || mc.State is not (LoomState.Lobby or LoomState.Fight or LoomState.Rest)
            || gm == null || gm.GameState != GlobalEnums.GameState.PLAYING || gm.IsInSceneTransition
            || gm.IsGamePaused() || gm.RespawningHero || hero.DoingHazardRespawn || hero.IsInputBlocked()
            || Hk1Lobby.InteractionBlocked || Sanctum.Busy || InteractManager.BlockingInteractable != null
            || PlayerData.instance is not { atBench: false, isInventoryOpen: false, health: > 0 })
        {
            return false;
        }
        var c = hero.cState;
        return !c.dead && !c.transitioning && !c.hazardDeath && !c.hazardRespawning && !c.isCaptured
            && !c.isInCutsceneMovement && !c.swimming && !SpaLifeseed.Collecting
            && !(Active ? Busy || health(knightData()!) <= 0 || pendingBlue?.GetValue(owner) is int and > 0 || bufferedFrame == Time.frameCount
                : gm.QueuedBlueHealth > 0)
            && !(mc.State == LoomState.Fight && (HeroInvincibilitySource.IsActive || IntroOrOutro(mc)));
    }

    /// <summary>手上的动作（攻击、冲刺、受击、施法……）都做完了（游泳在 ModeAllows 里拦）。0.7.1 不管这些，按下就切，要我们拦。</summary>
    private static bool ActionsDone()
    {
        var hero = HeroController.SilentInstance;
        var c = hero.cState;
        if (c.isBinding)
        {
            return false;
        }
        if (ActiveHero is { } knight)
        {
            object state = heroStates.GetValue(knight);
            return accepting(knight) && !relinquished(knight)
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

    /// <summary>换好人以后（它的 OnToggleKnight 事件，两种版本都在最后发）。</summary>
    private static void AfterSwitch(Handoff from)
    {
        var hornet = HeroController.SilentInstance;
        var knight = ActiveHero;
        if (hornet == null)
        {
            return;
        }
        if (!queuedSwitch)
        {
            // KeepHornet 只在 Update 跟随，刚切换时可能差一帧。同步物理，不跨角色复制存档。
            var target = knight != null ? knight.transform : hornet.transform;
            var p = from.Position;
            p.z = target.position.z;
            p.y += from.Feet - FeetOffset(target);
            target.position = p;
            target.GetComponent<Rigidbody2D>().linearVelocity = from.Velocity;
            if (knight != null)
            {
                // 首次创建时 KeepHornet.Start 还会从大黄蜂抄一次位置。
                hornet.transform.position = new Vector3(p.x, p.y, hornet.transform.position.z);
                grounded.SetValue(heroStates.GetValue(knight), from.Ground);
                Face(from.Right);
            }
            else
            {
                hornet.cState.onGround = from.Ground;
                if (from.Right) hornet.FaceRight();
                else hornet.FaceLeft();
            }
        }
        if (knight != null)
        {
            KnightTakesOver(from);
        }
        else
        {
            HornetTakesOver(hornet);
        }
    }

    private static void KnightTakesOver(Handoff from)
    {
        // 大黄蜂进房时，KIS 不会把新场地的落刺复活点写给未启用的小骑士。
        PlayerData pd = PlayerData.instance;
        bool right = pd.hazardRespawnFacing switch
        {
            HazardRespawnMarker.FacingDirection.Left => false,
            HazardRespawnMarker.FacingDirection.Right => true,
            _ => from.Right
        };
        hazardMarker.Invoke(knightData(), new object[] { pd.hazardRespawnLocation, right });
        firstMarker = Started ? null : (pd.hazardRespawnLocation, right);
        if (snapshot != null)
        {
            parkedHornet = from.Hornet;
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
                RestoreVitals(from.Previous, false);
            }
        }
        refreshMasks = true;
    }

    private static void HornetTakesOver(HeroController hornet)
    {
        PlayerData pd = PlayerData.instance;
        var parked = snapshot != null ? parkedHornet : null;
        parkedHornet = null;
        if (parked is { } was)
        {
            int hp = Mathf.Clamp(was.Hp, 1, Mathf.Max(1, pd.CurrentMaxHealth)), silk = Mathf.Clamp(was.Silk, 0, Mathf.Max(0, pd.CurrentSilkMax));
            if (hp != pd.health || silk != pd.silk || was.Blue != pd.healthBlue)
            {
                GodhomePlugin.Log.LogInfo($"[Godhome] 切回大黄蜂，放回她自己的血和丝 / back to Hornet with her own pools: hp {pd.health}→{hp}, silk {pd.silk}→{silk}, blue {pd.healthBlue}→{was.Blue}");
            }
            pd.health = hp;
            pd.silk = silk;
            if (was.Blue != pd.healthBlue)
            {
                ModeController.SetBlueHealth(pd, hornet, was.Blue);
            }
        }
        hornet.RefreshSilk();
        EventRegister.SendEvent(EventRegisterEvents.HealthUpdate);
        if (parked != null)
        {
            ModeController.Instance?.SyncSilkHud("switch / 切换角色");
        }
    }
}
