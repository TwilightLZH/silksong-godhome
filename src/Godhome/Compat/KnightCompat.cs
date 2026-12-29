using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using HutongGames.PlayMaker;
using UnityEngine;

namespace Godhome;

/// <summary>
/// [Godhome] 和小骑士模组（KnightInSilksong，作者 MCXGK3 / shownyoung）一起用（第五十九轮，按 0.7.1 的源码和实机核对）。
///
/// 它的做法：大黄蜂的物体还在场上，但 HeroController 关着、不画出来；真正在玩的是另一个物体，组件叫 Knight.HeroController，
/// 位置每帧抄给大黄蜂。血、灵魂、护符、骨钉伤害在单独一份 Knight.PlayerData 里，写在它自己的文件里。
/// 大黄蜂的不少方法（收放操作、进场、复活、MaxHealth、AddSilk……）它会照样转给小骑士，所以走门、面板、开战、判胜本来就能用。
///
/// 这里补上它转不过来的：
/// - 死亡：小骑士死时不经过 HeroController.Die（0.7.1 是先把大黄蜂标成已死再调），我们的死亡处理一次都没跑，
///   战斗被当成中途离开，回到大厅人一直是死的。改成在 Knight.HeroController.Die 开头通知我们。
/// - 挨打：万神殿的无伤判定挂在大黄蜂的受伤事件上，小骑士挨打不发。看 Knight.PlayerData.TakeHealth。
/// - 数据：开战前给 Knight.PlayerData 也拍一份快照，回大厅拷回，战斗中它写文件时写快照（和 SaveGuard 对大黄蜂的做法一样）。
///   战斗里掉的吉欧、碎的易碎护符、裂的魂瓶、束缚压低的数值都不会留下来。
/// - 束缚：骨钉伤害、灵魂上限、护符（面具上限走 BossSequenceController.BoundShell，小骑士本来就看它）。
/// - 站位、坠落保护、温泉、长椅的灵魂、开场演出的输入锁、换场时的保护。
/// - 进场通知来两次（两个角色各走一遍进场），第二次不算（ModeController.OnSceneEntered 的 arrivedRoom）。
/// - 切换角色：战斗和休息时也可以切，保护受击、死亡与换场等动作。两人各有各的血、魂（丝），互不影响（用户定，2026-12-29）。
///
/// 全部用反射，不引用它的程序集：没装时什么都不做；它改了成员名、对不上时只记一条警告，本模组照常用。
/// 分两层：死亡、无伤判定、数据快照是核心，对不上就整个不开；其余（途中切换、碰撞伤害、超冲过门……）各自一组（Extra），
/// 对不上只关那一组，不连累核心。
/// </summary>
internal static partial class KnightCompat
{
    internal const string PluginId = "io.github.shownyoung.knightinsilksong";

    /// <summary>前作的灵魂束缚：灵魂上限 33（一次法术或一次回血），没有备用容器。</summary>
    private const int BoundSoulMax = 33;

    /// <summary>温泉、长椅每一格灵魂回多少（前作一次普通命中是 11）。</summary>
    private const int RestSoulStep = 11;

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// 拷回快照时保留现在的值：这些说的是“人现在在哪、在做什么”，不是战斗里改掉的进度。
    /// 危险复活点要是拷回旧的，在大厅掉下去会被送到别的房间的坐标。
    /// </summary>
    private static readonly HashSet<string> LiveFields = new()
    {
        "isInvincible", "disablePause", "atBench", "respawnScene", "respawnMarkerName", "respawnType", "respawnFacingRight",
        "hazardRespawnLocation", "hazardRespawnFacingRight", "hazardRespawnFacing", "mapZone", "currentArea", "environmentType", "environmentTypeDefault",
    };

    private static Func<bool> isKnight = () => false;
    private static Func<MonoBehaviour?> knightHero = () => null;
    private static Func<object?> knightData = () => null;

    private static AccessTools.FieldRef<object, int> health = null!, healthBlue = null!, maxHealth = null!, nailDamage = null!, soul = null!, soulMax = null!, reserve = null!, reserveMax = null!;
    private static AccessTools.FieldRef<object, bool> overcharmed = null!, dead = null!, hazardDeath = null!, hazardRespawning = null!, transitioning = null!;
    private static readonly AccessTools.FieldRef<object, bool>?[] charmOn = new AccessTools.FieldRef<object, bool>?[41];
    private static AccessTools.FieldRef<object, bool> accepting = null!, relinquished = null!;
    private static FieldInfo heroStates = null!, heroBody = null!, heroDeath = null!, slotData = null!;
    private static FieldInfo[] liveFields = Array.Empty<FieldInfo>();
    private static MethodInfo currentMax = null!, takeDamage = null!, addHealth = null!, addSoul = null!, faceLeft = null!, faceRight = null!, ignoreInput = null!, acceptInput = null!;
    private static Type dataType = null!;
    private static object owner = null!;
    private static FieldInfo? hudObject;
    private static PlayMakerFSM? hudSlide;

    /// <summary>开战前那份小骑士数据（Knight.PlayerData 的 JSON）和它属于哪个对象。</summary>
    private static string? snapshot;
    private static object? snapshotOwner;

    // 套着的束缚和套之前的值。
    private static Binding bound;
    private static object? boundData;
    private static int nailBefore, soulMaxBefore;
    private static bool overcharmedBefore;
    private static readonly List<int> charmsBefore = new();

    /// <summary>小骑士模组装着，而且接上了。</summary>
    internal static bool Installed { get; private set; }

    /// <summary>现在玩的是小骑士。</summary>
    internal static bool Active => Installed && isKnight() && knightHero() != null;

    internal static MonoBehaviour? ActiveHero => Active ? knightHero() : null;

    /// <summary>小骑士这次死亡由我们处理（死亡演出的 FSM 看它，见 KnightDeathEvent）。</summary>
    internal static bool DyingInMode { get; private set; }

    /// <summary>小骑士现在的骨钉伤害（束缚着就是压低以后的）。只在 Active 时用。</summary>
    internal static int NailDamage => nailDamage(knightData()!);

    /// <summary>正在死、掉进危险区、危险复活或者换场：这时不要挪它、不要再伤害它。</summary>
    internal static bool Busy
    {
        get
        {
            object? c = knightHero() is MonoBehaviour h && h != null ? heroStates.GetValue(h) : null;
            return c == null || dead(c) || hazardDeath(c) || hazardRespawning(c) || transitioning(c);
        }
    }

    /// <summary>掉进危险区、还没复活好。</summary>
    internal static bool Respawning => Active && heroStates.GetValue(knightHero()) is { } c && (hazardDeath(c) || hazardRespawning(c));

    /// <summary>
    /// 小骑士自己的血条被收起来了（前作 HudCanvas 的 “Slide Out”）。玩小骑士时大黄蜂的血条一直藏着，要不要叫回来只看这个；
    /// 叫的办法不变：GameCameras.HUDIn 它会转给小骑士的血条。
    /// </summary>
    internal static bool HudHidden
    {
        get
        {
            if (!Active || hudObject?.GetValue(owner) is not GameObject hud || hud == null)
            {
                return false;
            }
            if (hudSlide == null || hudSlide.gameObject != hud)
            {
                hudSlide = PlayMakerFSM.FindFsmOnGameObject(hud, "Slide Out");
            }
            return hudSlide != null && hudSlide.ActiveStateName == "Out";
        }
    }

    // ───────────────────────────── 接上 ─────────────────────────────

    /// <summary>插件加载时调（小骑士模组是软依赖，装着的话已经先加载好了）。</summary>
    internal static void Install()
    {
        if (!Chainloader.PluginInfos.TryGetValue(PluginId, out var info) || info?.Instance == null)
        {
            return;
        }
        var harmony = new Harmony("local.silksong.godhome.knight");
        try
        {
            Bind(info.Instance);
            Patch(harmony, info.Instance);
            Installed = true;
            GodhomePlugin.Log.LogInfo($"[Godhome] 已适配小骑士模组 / Knight in Silksong {info.Metadata.Version} supported");
        }
        catch (Exception e)
        {
            Installed = false;
            try
            {
                harmony.UnpatchSelf();
            }
            catch (Exception u)
            {
                GodhomePlugin.Log.LogWarning($"[Godhome] 撤掉小骑士适配出错 / removing the Knight patches failed: {u.Message}");
            }
            GodhomePlugin.Log.LogWarning($"[Godhome] 小骑士模组 {info.Metadata.Version} 和适配对不上，适配没开（用大黄蜂不受影响）/ this Knight in Silksong version does not match our support code; support is off: {e.Message}");
        }
    }

    private static void Bind(object plugin)
    {
        Type main = plugin.GetType();
        owner = plugin;
        hudObject = main.GetField("hud_instance", Any);
        Type hero = AccessTools.TypeByName("Knight.HeroController") ?? throw new MissingMemberException("Knight.HeroController");
        dataType = AccessTools.TypeByName("Knight.PlayerData") ?? throw new MissingMemberException("Knight.PlayerData");
        Type states = Field(hero, "cState").FieldType;

        isKnight = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), Getter(main, "IsKnight"));
        knightHero = (Func<MonoBehaviour?>)Delegate.CreateDelegate(typeof(Func<MonoBehaviour?>), Getter(hero, "UnsafeInstance"));
        knightData = (Func<object?>)Delegate.CreateDelegate(typeof(Func<object?>), Getter(dataType, "instance"));

        AccessTools.FieldRef<object, int> Int(string n) => AccessTools.FieldRefAccess<object, int>(Field(dataType, n));
        health = Int("health");
        healthBlue = Int("healthBlue");
        maxHealth = Int("maxHealth");
        nailDamage = Int("nailDamage");
        soul = Int("MPCharge");
        soulMax = Int("maxMP");
        reserve = Int("MPReserve");
        reserveMax = Int("MPReserveMax");
        overcharmed = AccessTools.FieldRefAccess<object, bool>(Field(dataType, "overcharmed"));
        for (int i = 1; i < charmOn.Length; i++)
        {
            charmOn[i] = AccessTools.FieldRefAccess<object, bool>(Field(dataType, "equippedCharm_" + i));
        }
        dead = AccessTools.FieldRefAccess<object, bool>(Field(states, "dead"));
        hazardDeath = AccessTools.FieldRefAccess<object, bool>(Field(states, "hazardDeath"));
        hazardRespawning = AccessTools.FieldRefAccess<object, bool>(Field(states, "hazardRespawning"));
        transitioning = AccessTools.FieldRefAccess<object, bool>(Field(states, "transitioning"));
        heroStates = Field(hero, "cState");
        accepting = AccessTools.FieldRefAccess<object, bool>(Field(hero, "acceptingInput"));
        relinquished = AccessTools.FieldRefAccess<object, bool>(Field(hero, "controlReqlinquished"));
        heroBody = Field(hero, "rb2d");
        heroDeath = Field(hero, "heroDeathPrefab");
        slotData = Field(SlotType(main), "playerData");
        liveFields = dataType.GetFields(BindingFlags.Instance | BindingFlags.Public).Where(f => LiveFields.Contains(f.Name)).ToArray();

        currentMax = Getter(dataType, "CurrentMaxHealth");
        takeDamage = Method(hero, "TakeDamage", 4);
        addHealth = Method(hero, "AddHealth", 1);
        addSoul = Method(hero, "AddMPCharge", 1);
        faceLeft = Method(hero, "FaceLeft", 0);
        faceRight = Method(hero, "FaceRight", 0);
        ignoreInput = Method(hero, "IgnoreInput", 0);
        acceptInput = Method(hero, "AcceptInput", 0);
    }

    private static void Patch(Harmony harmony, object plugin)
    {
        Type main = plugin.GetType();
        Type hero = heroStates.DeclaringType!;
        HarmonyMethod My(string n, int priority = Priority.Normal) => new(AccessTools.Method(typeof(KnightCompat), n)) { priority = priority };
        harmony.Patch(Method(hero, "Die", 0), prefix: My(nameof(DiePrefix), Priority.First));
        harmony.Patch(takeDamage, prefix: My(nameof(TakeDamagePrefix), Priority.First));
        harmony.Patch(Method(hero, "TakeHealth", 1), prefix: My(nameof(SpecialDamagePrefix), Priority.First));
        harmony.Patch(Method(dataType, "TakeHealth", 1), prefix: My(nameof(HurtPrefix)), postfix: My(nameof(HurtPostfix)));
        harmony.Patch(Method(SlotType(main), "SaveSave", 0), prefix: My(nameof(SavePrefix)), finalizer: My(nameof(SaveFinalizer)));
        // 回标题时 0.7.1 也用 ToggleKnight 切回大黄蜂，那一次必须放行。它在这个方法的前缀里切，我们排在它前面。
        harmony.Patch(AccessTools.Method(typeof(GameManager), nameof(GameManager.ReturnToMainMenu)), prefix: My(nameof(QuitPrefix), Priority.First), finalizer: My(nameof(QuitFinalizer)));

        // 从这里起都是额外的适配点。以后小骑士改了成员名，只关对不上的那一组，不能连带撤掉上面的死亡、无伤和存档保护。
        watchToggle = !Extra("toggle-event", "切换的通知，改成每帧看 / switch event, checking every frame instead", _ =>
        {
            FieldInfo toggled = Field(main, "OnToggleKnight");
            toggled.SetValue(plugin, Delegate.Combine((Delegate?)toggled.GetValue(plugin), new Action<bool>(OnToggled)));
        });
        Extra("charms", "护符重算 / charm refresh", _ => BindCharms(hero));
        Extra("platform", "平台只加载一次 / load its platform once", h => h.Patch(
            Method(main.Assembly.GetType("KIS.ProgressionManager") ?? throw new MissingMemberException("KIS.ProgressionManager"), "setupPlatform", 0),
            prefix: My(nameof(LoadPlatformOnce))));
        Extra("max-health", "他自己的血量上限 / his own maximum health", h => h.Patch(Method(dataType, "SetInt", 2), prefix: My(nameof(OwnMaxHealth))));
        if (!Extra("switch", "途中切换角色 / mid-fight switching", h => PatchSwitch(h, main)))
        {
            // 接不上就退回 0.27 的规矩：只在大厅切。
            Extra("lobby-switch", "只在大厅切换 / lobby-only switching", h => PatchLobbySwitch(h, main));
        }
        Extra("carry", "万神殿带血 / pantheon carry", h =>
        {
            MethodInfo max = Method(dataType, "MaxHealth", 0), add = Method(dataType, "AddHealth", 1);
            h.Patch(max, prefix: My(nameof(AllowFullHeal)));
            h.Patch(add, postfix: My(nameof(NoteLateHeal)));
        });
        Extra("contact", "碰撞伤害 / contact damage", h => PatchDamage(h, hero));
        Extra("dash", "超冲过门 / crystal dash through doors", h => PatchDashTransition(h, hero));
        Extra("unlocks", "神居解锁 / Godhome unlocks", h =>
        {
            MethodInfo get = Method(dataType, "GetBool", 1), set = Method(dataType, "SetBool", 2);
            h.Patch(get, prefix: My(nameof(ProgressBoolPrefix)));
            h.Patch(set, prefix: My(nameof(ProgressSetBoolPrefix)));
        });
        Extra("interact", "交互 / interaction", h =>
        {
            knightCanInteract = Method(hero, "CanInteract", 0);
            h.Patch(AccessTools.Method(typeof(HeroController), nameof(HeroController.CanInteract)), prefix: My(nameof(CanInteractPrefix)));
        });
        Extra("soul-hud", "灵魂束缚的显示 / soul binding display", h =>
            h.Patch(AccessTools.Method(typeof(GGCheckBoundSoul), nameof(GGCheckBoundSoul.OnEnter)), prefix: My(nameof(SoulHudPrefix))));
    }

    /// <summary>一组额外的适配。先把要用的成员都找齐再打补丁；中途出错就撤掉这一组，别的照常。</summary>
    private static bool Extra(string id, string what, Action<Harmony> apply)
    {
        var harmony = new Harmony("local.silksong.godhome.knight." + id);
        try
        {
            apply(harmony);
            return true;
        }
        catch (Exception e)
        {
            try
            {
                harmony.UnpatchSelf();
            }
            catch (Exception u)
            {
                GodhomePlugin.Log.LogWarning($"[Godhome] 撤掉小骑士适配出错 / removing Knight patches failed ({id}): {u.Message}");
            }
            GodhomePlugin.Log.LogWarning($"[Godhome] 小骑士适配的这一项没开，其余照常 / this part of the Knight support is off, the rest works: {what}: {e.Message}");
            return false;
        }
    }

    private static Type SlotType(Type main) => (AccessTools.Property(main, "current_data") ?? throw new MissingMemberException(main.Name + ".current_data")).PropertyType;

    private static FieldInfo Field(Type t, string n) => t.GetField(n, Any) ?? throw new MissingFieldException(t.FullName, n);

    private static MethodInfo Getter(Type t, string n) => t.GetProperty(n, Any)?.GetGetMethod(true) ?? throw new MissingMemberException(t.FullName, n);

    private static MethodInfo Method(Type t, string n, int args) =>
        t.GetMethods(Any).FirstOrDefault(m => m.Name == n && m.GetParameters().Length == args) ?? throw new MissingMethodException(t.FullName, n);

    private static void Call(MethodInfo m, params object?[] args) => m.Invoke(knightHero(), args);

    // ───────────────────────────── 死亡、挨打 ─────────────────────────────

    /// <summary>小骑士要死了（Die 是迭代器方法，这里在它的第一步之前）。和 HeroDiePatch 对大黄蜂做的一样。</summary>
    private static void DiePrefix(MonoBehaviour __instance)
    {
        try
        {
            if (!Active || dead(heroStates.GetValue(__instance)))
            {
                return;
            }
            DyingInMode = ModeController.Instance is { } mc && mc.OnHeroDying();
            if (DyingInMode)
            {
                PrepareDeath(__instance);
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogError($"[Godhome] 处理小骑士死亡出错 / handling the Knight's death failed: {e}");
        }
    }

    /// <summary>
    /// 死亡演出走前作神居的那条路（梦境死亡：人碎成光、画面变白），不走普通死亡：那条会掉吉欧、碎易碎护符、裂魂瓶、留暗影，
    /// 还会弹出护符碎掉的提示。演出放完它自己会切去前作的场景，改成它给白色宫殿用的那条：等复活，换好场景再把白幕揭开。
    /// 换场照旧由 GameManager.PlayerDead 发起，我们在 FilterTransition 里改目的地。
    /// </summary>
    private static void PrepareDeath(MonoBehaviour hero)
    {
        PlayMakerFSM? pm = (heroDeath.GetValue(hero) as GameObject)?.GetComponents<PlayMakerFSM>().FirstOrDefault(p => p.FsmName == "Hero Death Anim");
        FsmState? zone = pm?.Fsm.GetState("Map Zone");
        FsmState? end = pm?.Fsm.GetState("WP Check");
        if (zone == null || end == null || zone.Transitions.All(t => t.EventName != "DREAM") || end.Transitions.All(t => t.EventName != "WHITE PALACE"))
        {
            GodhomePlugin.Log.LogWarning("[Godhome] 小骑士的死亡演出和认得的不一样，照它原来的放 / the Knight's death animation is not the one we know; leaving it as it is");
            return;
        }
        if (zone.Actions.Any(a => a is KnightDeathEvent))
        {
            return;
        }
        // 前面的动作要先找好光爆的位置，所以加在最后。
        zone.Actions = zone.Actions.Concat(new FsmStateAction[] { new KnightDeathEvent { EventName = "DREAM" } }).ToArray();
        end.Actions = new FsmStateAction[] { new KnightDeathEvent { EventName = "WHITE PALACE" } }.Concat(end.Actions).ToArray();
    }

    private static bool TakeDamagePrefix() => !(InGodhome && HeroInvincibilitySource.IsActive) && !Shielded(special: false);

    /// <summary>不走 TakeDamage 的伤害（激流、盐）：和大黄蜂的 DoSpecialDamage 一样算难度（TierSpecialDamagePatch），换场后不再受旧场地的伤害。</summary>
    private static bool SpecialDamagePrefix(ref int __0)
    {
        if (Shielded(special: true))
        {
            return false;
        }
        if (__0 > 0 && Active && ModeController.Instance is { InMode: true })
        {
            __0 = TierDamage.Scale(__0);
        }
        return true;
    }

    private static bool Shielded(bool special) => Active && !Busy && health(knightData()!) > 0 && VictoryProtection.InEffect(special);

    private static void HurtPrefix(object __instance, out int __state) => __state = health(__instance) + healthBlue(__instance);

    private static void HurtPostfix(object __instance, int __state)
    {
        if (health(__instance) + healthBlue(__instance) < __state && Active)
        {
            ModeController.Instance?.NoteRunDamage("Knight / 小骑士");
        }
    }

    // ───────────────────────────── 快照 ─────────────────────────────

    /// <summary>开战前（和 SaveGuard.Take 一起）。装着就拍，不管现在是不是小骑士。</summary>
    internal static void Take()
    {
        if (!Installed || knightData() is not object kd)
        {
            return;
        }
        if (snapshot != null)
        {
            // 上次没拷回来（出过错）：再试一次；还不行就留着旧的那份，那才是真正的进度。
            Restore(done: true);
            if (snapshot != null)
            {
                return;
            }
        }
        FixMaxHealth(kd);
        snapshotOwner = kd;
        usedKnight = Active;
        parkedHornet = null;
        snapshot = JsonUtility.ToJson(kd);
    }

    /// <summary>离开战场、到达大厅：拷回开战前的样子。done = 到了，快照丢掉。</summary>
    internal static void Restore(bool done)
    {
        if (snapshot == null)
        {
            return;
        }
        try
        {
            object? kd = knightData();
            if (kd != null && ReferenceEquals(kd, snapshotOwner))
            {
                bool[] charms = Charms(kd);
                CopyBack(snapshot, kd);
                if (!charms.SequenceEqual(Charms(kd)))
                {
                    if (CharmsReady)
                    {
                        Call(charmUpdate!);
                    }
                    else
                    {
                        charmsStale = true;
                    }
                }
            }
        }
        catch (Exception e)
        {
            // 快照留着：它写存档时写的还是快照。
            GodhomePlugin.Log.LogError($"[Godhome] 还原小骑士的数据出错 / restoring the Knight's data failed: {e}");
            return;
        }
        if (done)
        {
            Forget();
        }
    }

    /// <summary>回标题、读了别的档：先拷回（它写文件可能比我们丢快照晚），再丢掉。</summary>
    internal static void Drop() => Restore(done: true);

    private static void Forget()
    {
        usedKnight = false;
        parkedHornet = null;
        snapshot = null;
        snapshotOwner = null;
    }

    private static void CopyBack(string json, object kd)
    {
        object?[] live = liveFields.Select(f => f.GetValue(kd)).ToArray();
        JsonUtility.FromJsonOverwrite(json, kd);
        for (int i = 0; i < live.Length; i++)
        {
            liveFields[i].SetValue(kd, live[i]);
        }
    }

    /// <summary>战斗中它写存档：写开战前的那份。换不成就这次不写，不能把战斗里的数据写进去。</summary>
    private static bool SavePrefix(object __instance, out object? __state)
    {
        __state = null;
        try
        {
            object? kd = slotData.GetValue(__instance);
            if (snapshot == null || kd == null || !ReferenceEquals(kd, snapshotOwner))
            {
                return true;
            }
            object copy = Activator.CreateInstance(dataType, nonPublic: true)!;
            JsonUtility.FromJsonOverwrite(snapshot, copy);
            slotData.SetValue(__instance, copy);
            __state = kd;
            return true;
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogError($"[Godhome] 战斗中换成小骑士开战前的数据出错，这次不写它的存档 / swapping in the Knight's data for a save failed; its file is not written this time: {e}");
            return false;
        }
    }

    private static void SaveFinalizer(object __instance, object? __state)
    {
        if (__state != null)
        {
            slotData.SetValue(__instance, __state);
        }
    }

    // ───────────────────────────── 束缚 ─────────────────────────────

    private static bool[] Charms(object kd) => charmOn.Select(c => c != null && c(kd)).ToArray();

    /// <summary>
    /// 套上束缚（Bindings.Apply 之后，快照已经拍好）。骨钉压到和织针束缚同一级的伤害；护符照前作全部不算装备；
    /// 灵魂上限 33、没有备用。面具保留原有格数，超出 CurrentMaxHealth 的格子由前作 HUD 显示封印。
    /// </summary>
    internal static void ApplyBindings(Binding b)
    {
        ClearBindings();
        if (!Installed || b == Binding.None || knightData() is not object kd)
        {
            return;
        }
        bound = b;
        boundData = kd;
        nailBefore = nailDamage(kd);
        soulMaxBefore = soulMax(kd);
        overcharmedBefore = overcharmed(kd);
        charmsBefore.AddRange(Enumerable.Range(1, charmOn.Length - 1).Where(i => charmOn[i]!(kd)));
        Press(kd);
    }

    /// <summary>把数值压到束缚以内（套上时；战斗中切成小骑士时再来一次，它切换时会按大黄蜂的数据同步一遍）。</summary>
    private static void Press(object kd)
    {
        bool charms = false;
        if ((bound & Binding.Needle) != 0)
        {
            // 前作骨钉每升一级 +4，初始 5（和丝之歌的织针一样）。
            nailDamage(kd) = Math.Min(nailBefore, 5 + 4 * PantheonCatalog.Bindings.NeedleMaxLevel);
        }
        if ((bound & Binding.Charm) != 0)
        {
            charms = Charms(kd).Any(on => on);
            foreach (int i in Enumerable.Range(1, charmOn.Length - 1))
            {
                charmOn[i]!(kd) = false;
            }
            overcharmed(kd) = false;
        }
        if ((bound & Binding.Silk) != 0)
        {
            soulMax(kd) = BoundSoulMax;
            soul(kd) = Math.Min(soul(kd), BoundSoulMax);
            reserve(kd) = 0;
        }
        if ((bound & Binding.Mask) != 0 && Active)
        {
            health(kd) = Math.Min(health(kd), MaxHealth(kd));
        }
        Refresh(charms || charmsStale, (bound & Binding.Mask) != 0);
    }

    /// <summary>解开束缚：改回套之前的值。</summary>
    internal static void ClearBindings()
    {
        if (bound == Binding.None)
        {
            return;
        }
        Binding was = bound;
        object? kd = boundData;
        bound = Binding.None;
        boundData = null;
        if (kd != null && ReferenceEquals(kd, knightData()))
        {
            nailDamage(kd) = nailBefore;
            soulMax(kd) = soulMaxBefore;
            overcharmed(kd) = overcharmedBefore;
            if ((was & Binding.Charm) != 0)
            {
                charmsBefore.ForEach(i => charmOn[i]!(kd) = true);
            }
            Refresh((was & Binding.Charm) != 0, (was & Binding.Mask) != 0);
        }
        charmsBefore.Clear();
    }

    /// <summary>数值改了以后通知小骑士和它的血条、魂瓶（照前作 BossSequenceController.ApplyBindings / RestoreBindings 发的事件）。</summary>
    private static void Refresh(bool charms, bool masks)
    {
        if (charms && !CharmsReady)
        {
            // 小骑士不在场上：护符的开关改了，算好的上限和攻速还是旧的。等他上场再算（Tick、OnToggled）。
            charmsStale = true;
            charms = false;
        }
        if (!Active)
        {
            return;
        }
        try
        {
            if (charms)
            {
                // 护符影响的攻速、血量上限在这里重算。它会顺带回满血，把原来的血放回去。
                object kd = knightData()!;
                int hp = health(kd), blue = healthBlue(kd);
                Call(charmUpdate!);
                charmsStale = false;
                health(kd) = Mathf.Clamp(hp, 0, MaxHealth(kd));
                healthBlue(kd) = Math.Min(blue, healthBlue(kd));
            }
            PlayMakerFSM.BroadcastEvent("UPDATE NAIL DAMAGE");
            if (masks && hudObject?.GetValue(owner) is GameObject hud && hud != null)
            {
                // HERO HEALED FULL 只补空格，已经亮着的面具要重新走 Check Bound 才能上锁和解锁。
                foreach (PlayMakerFSM fsm in hud.GetComponentsInChildren<PlayMakerFSM>())
                {
                    if (fsm.FsmName == "health_display")
                    {
                        fsm.SendEvent("CHARM INDICATOR CHECK");
                    }
                }
            }
            EventRegister.SendEvent((bound & Binding.Silk) != 0 ? EventRegisterEvents.BindVesselOrb : EventRegisterEvents.UnbindVesselOrb);
            GameManager gm = GameManager.instance;
            // Bound 隐藏整瓶贴图却不清它的标记。满魂进场且全程没用魂时，解锁后也要能重新点亮。
            if ((bound & Binding.Silk) != 0 && gm.soulOrb_fsm.FsmVariables.FindFsmBool("Orb Filled") is { } filled)
            {
                filled.Value = false;
            }
            // MP LOSE 会等液面收缩的动画，期间收不到紧接着开战回满发来的 MP GAIN。
            // MP SET 也检查束缚，但直接按当前值重画，同一帧就能继续接收加魂。
            gm.soulOrb_fsm.SendEvent("MP SET");
            gm.soulVessel_fsm.SendEvent("MP RESERVE DOWN");
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 刷新小骑士的状态出错 / refreshing the Knight failed: {e.Message}");
        }
    }

    private static int MaxHealth(object kd) => (int)currentMax.Invoke(kd, null);

    // 前作的动作先查 IsInSequence，神居的连战和单挑都没有那份数据。
    // 只让小骑士当前的魂瓶走自己的 Bound / Bound Full 分支，保留原来的液面刻度和消耗动画。
    private static bool SoulHudPrefix(GGCheckBoundSoul __instance)
    {
        if (!Bindings.Has(Binding.Silk) || !Active || GameManager.UnsafeInstance?.soulOrb_fsm is not { } orb
            || orb == null || !ReferenceEquals(__instance.Fsm, orb.Fsm))
        {
            return true;
        }
        __instance.Fsm.Event(__instance.boundEvent);
        __instance.Finish();
        return false;
    }

    // ───────────────────────────── 切换 ─────────────────────────────

    private static bool quitting;

    private static void QuitPrefix()
    {
        quitting = true;
        // KIS 在回标题的前缀里就切回大黄蜂。要在 KeepHornet 还原碰撞体之前退出当前水域，
        // 否则切场时会走 TumbleOut，部分旧版 DebugMod 在这里调用了已移除的 ExitedWater(bool)。
        if (Active && HeroController.SilentInstance is { } hero && hero != null
            && hero.TryGetComponent(out HeroWaterController water))
        {
            Hk1SpringSurface.TryExitKnightWater(water);
        }
    }

    private static void QuitFinalizer() => quitting = false;

    /// <summary>接不上它的切换事件时，改成每帧看有没有换人。</summary>
    private static bool watchToggle, watchedActive;

    /// <summary>切换后每帧的收尾。</summary>
    private static void WatchSwitch()
    {
        if (watchToggle && Active != watchedActive)
        {
            watchedActive = Active;
            OnToggled(watchedActive);
        }
        ReclaimHornet();
    }

    /// <summary>回标题时它先切回大黄蜂，那一次不经过我们。存档失败、没退成的话，大黄蜂要拿回她自己的血和丝。</summary>
    private static void ReclaimHornet()
    {
        if (parkedHornet != null && !Active && !quitting && HeroController.SilentInstance is { } hornet && hornet != null)
        {
            HornetTakesOver(hornet);
        }
    }

    private static float platformSince = -1f;

    /// <summary>
    /// 每次切换，它都看一块平台加载好没有，没好就去额外加载 Tut_01b 场景。上一次还没加载完又切一次，就会重复加载：
    /// 资源包报错，平台永远是空的，多出来的场景留着不走，之后每次进场都慢一拍，进哪一场都被当成进错场景
    /// （第六十五轮实测：连着切两下就遇上了，那一局后面的战斗全打不成）。正在加载时不让它再开第二次。
    /// </summary>
    private static bool LoadPlatformOnce()
    {
        if (platformSince >= 0f && Time.realtimeSinceStartup - platformSince < 20f)
        {
            return false;
        }
        platformSince = Time.realtimeSinceStartup;
        return true;
    }

    private static void OnToggled(bool knight)
    {
        Handoff? from = handoff;
        handoff = null;
        try
        {
            if (knight && Active)
            {
                if (bound != Binding.None && ReferenceEquals(boundData, knightData()))
                {
                    Press(boundData!);
                }
                else if (charmsStale)
                {
                    Refresh(true, false);
                }
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogError($"[Godhome] 切成小骑士以后套束缚出错 / binding the Knight after a switch failed: {e}");
        }
        try
        {
            if (from != null && from.WasKnight != knight)
            {
                AfterSwitch(from);
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogError($"[Godhome] 切换角色的收尾出错 / finishing the character switch failed: {e}");
        }
    }

    // ───────────────────────────── 回复 ─────────────────────────────

    /// <summary>开战、回大厅回满（大黄蜂那边回满丝，这里回满灵魂；血由它自己跟着 HeroController.MaxHealth 回）。</summary>
    internal static void FillSoul()
    {
        if (Active && knightData() is object kd)
        {
            // 从空的加起：死亡演出把魂瓶画空以后，拷回快照只改数据，魂瓶要收到“加灵魂”才重画。
            int all = soulMax(kd) + reserveMax(kd);
            soul(kd) = 0;
            reserve(kd) = 0;
            AddSoul(all);
        }
    }

    /// <summary>温泉回一格血。</summary>
    internal static void RestHealth()
    {
        if (!Active || knightData() is not object kd || Busy)
        {
            return;
        }
        int max = MaxHealth(kd);
        if (health(kd) < max)
        {
            // AddHealth 回到上限时写的是没束缚的上限，压回来。
            Call(addHealth, 1);
            health(kd) = Math.Min(health(kd), max);
        }
    }

    /// <summary>温泉、长椅回一点灵魂。</summary>
    internal static void RestSoul()
    {
        if (Active && !Busy)
        {
            AddSoul(RestSoulStep);
        }
    }

    private static void AddSoul(int amount)
    {
        object kd = knightData()!;
        bool silkBound = (bound & Binding.Silk) != 0;
        if (soul(kd) < soulMax(kd) || !silkBound && reserve(kd) < reserveMax(kd))
        {
            Call(addSoul, amount);
        }
    }

    // ───────────────────────────── 位置、操作 ─────────────────────────────

    /// <summary>大黄蜂的位置是抄小骑士的：挪人要挪小骑士。</summary>
    internal static void MoveTo(Vector3 at)
    {
        if (!Active || knightHero() is not MonoBehaviour h)
        {
            return;
        }
        h.transform.position = new Vector3(at.x, at.y, h.transform.position.z);
        if (heroBody.GetValue(h) is Rigidbody2D body && body != null)
        {
            body.linearVelocity = Vector2.zero;
        }
    }

    internal static void Face(bool right)
    {
        if (Active)
        {
            Call(right ? faceRight : faceLeft);
        }
    }

    private static float hiddenFor;
    private static MonoBehaviour? keptAwake;

    /// <summary>每帧（没暂停时）。</summary>
    internal static void Tick()
    {
        CheckVisible();
        KeepAwake();
        WatchSwitch();
        FinishFirstStart();
        CheckKnightHud();
    }

    /// <summary>
    /// 小骑士身上有前作“从梦境回来”的流程（FSM “Dream Return”）：换场时标记开着，就让他躺下，等按键才起身，起身时再把操作还给他。
    /// 前作的场景会设这个标记，下一次换场才生效，于是开战时他躺着；没按键就回大厅的话，按上开门的那一下变成起身，门打不开。
    /// 神居里用不到它，判断之前先把标记关掉。
    /// </summary>
    private static void KeepAwake()
    {
        if (!Active || knightHero() is not MonoBehaviour h || ReferenceEquals(h, keptAwake))
        {
            return;
        }
        keptAwake = h;
        FsmState? check = h.GetComponents<PlayMakerFSM>().FirstOrDefault(p => p.FsmName == "Dream Return")?.Fsm.GetState("Check");
        if (check == null || check.Transitions.All(t => t.EventName != "DREAM RETURN"))
        {
            GodhomePlugin.Log.LogWarning("[Godhome] 小骑士“从梦境回来”的流程和认得的不一样，没有改 / the Knight's dream return is not the one we know; leaving it as it is");
            return;
        }
        if (!check.Actions.Any(a => a is KnightStayAwake))
        {
            check.Actions = new FsmStateAction[] { new KnightStayAwake() }.Concat(check.Actions).ToArray();
        }
    }

    /// <summary>
    /// 能操作却看不见，就显示出来。有的 Boss 演出直接把“玩家”那个物体藏起来，放完只显示大黄蜂
    /// （打幽影时实测：小骑士一直隐形，到下一场也不恢复）。
    /// </summary>
    private static void CheckVisible()
    {
        MonoBehaviour? h = Active ? knightHero() : null;
        if (h == null || !h.TryGetComponent(out MeshRenderer mesh) || mesh.enabled || Busy || !accepting(h) || relinquished(h))
        {
            hiddenFor = 0f;
            return;
        }
        hiddenFor += Time.deltaTime;
        if (hiddenFor > 0.25f)
        {
            hiddenFor = 0f;
            mesh.enabled = true;
            GodhomePlugin.Log.LogInfo($"[Godhome] 小骑士能动却看不见，显示出来 / the Knight could act but was hidden; showing him（{ModeController.Instance?.CurrentBoss?.Id}）");
        }
    }

    /// <summary>尖刺伤害（坠落保护用）：扣血、判死、危险复活都照它自己的来。</summary>
    internal static void TakeSpikes(GameObject source)
    {
        ParameterInfo[] p = takeDamage.GetParameters();
        Call(takeDamage, source, Enum.ToObject(p[1].ParameterType, (int)GlobalEnums.CollisionSide.bottom), 1, (int)GlobalEnums.HazardType.SPIKES);
    }

    /// <summary>开场演出锁输入（ArenaIntroInput）：大黄蜂的输入锁管不到小骑士。</summary>
    internal static void HoldInput(bool hold)
    {
        if (!Active || !hold && Busy)
        {
            return;
        }
        Call(hold ? ignoreInput : acceptInput);
    }
}

/// <summary>小骑士“从梦境回来”的判断前加的一步：神居存档里不走那套流程（KnightCompat.KeepAwake）。</summary>
internal sealed class KnightStayAwake : FsmStateAction
{
    public override void OnEnter()
    {
        FsmBool? returning = ModeController.Instance is { InMode: true } ? Fsm?.Variables.FindFsmBool("Dream Returning") : null;
        if (returning is { Value: true })
        {
            returning.Value = false;
            GodhomePlugin.Log.LogInfo("[Godhome] 小骑士不走“从梦境回来” / skipped the Knight's dream return");
        }
        Finish();
    }
}

/// <summary>小骑士死亡演出里加的一步：这次死亡由我们处理时，改走指定的事件（KnightCompat.PrepareDeath）。</summary>
internal sealed class KnightDeathEvent : FsmStateAction
{
    public string EventName = "";

    public override void OnEnter()
    {
        Finish();
        if (KnightCompat.DyingInMode)
        {
            Fsm?.Event(FsmEvent.GetFsmEvent(EventName));
        }
    }
}
