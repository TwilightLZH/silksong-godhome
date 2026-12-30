using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Godhome;

/// <summary>
/// 前作温泉里大黄蜂浮在水面上（玩家反馈“大黄蜂不会浮起来”）。前作的 Spa Region 只管水花、热气和回复，
/// 没有丝之歌的水面（SurfaceWaterRegion），大黄蜂进去就沉到池底，被水面盖住。
/// 这里给每处温泉另放一块丝之歌的水面：和前作的水域一样宽，上沿就是前作的水面。进水后交给丝之歌自己的
/// HeroWaterController：本作温泉的漂浮动画，能左右游、能跳出来，挨打会翻出水面。
/// 水花和水声照旧由前作温泉的 FSM 放；这块水面没有预制体，它自己的对象池和水花都跳过（Hk1SpringSurfacePatch）。
/// </summary>
internal sealed class Hk1SpringSurface : MonoBehaviour
{
    internal const string ObjectName = "Godhome Spring Surface";

    /// <summary>前作温泉 FSM 的 Stay 状态把水纹放在区域原点上方 0.31 处，那就是水面。</summary>
    internal const float SurfaceAboveRegion = 0.31f;

    private static readonly AccessTools.FieldRef<SurfaceWaterRegion, bool> SpaAnims =
        AccessTools.FieldRefAccess<SurfaceWaterRegion, bool>("useSpaAnims");

    /// <summary>
    /// 1.1 起水面是钓鱼点（基类 ReelbugSource）：鱼钩抛进来按当前地图区挑鱼群。前作的场景不在丝之歌的地图区里，
    /// 前作温泉不让钓（游戏自己的“不接鱼钩”开关）。
    /// </summary>
    private static readonly AccessTools.FieldRef<ReelbugSource, bool> RejectLure =
        AccessTools.FieldRefAccess<ReelbugSource, bool>("rejectReelbugLure");

    private static readonly AccessTools.FieldRef<SurfaceWaterRegion, Collider2D?> HeroColliderInside =
        AccessTools.FieldRefAccess<SurfaceWaterRegion, Collider2D?>("heroColliderInside");

    internal BoxCollider2D Box { get; private set; } = null!;

    internal SurfaceWaterRegion Region { get; private set; } = null!;

    internal float SurfaceY => transform.position.y;

    /// <summary>这块水面是不是前作温泉的（自己没有预制体）。</summary>
    internal static bool Owns(SurfaceWaterRegion region) => region.GetComponent<Hk1SpringSurface>() != null;

    /// <summary>
    /// 前作的温泉比本作的浅：池底在水面下 0.87～0.94，大黄蜂漂着时碰撞体伸到水面下 1.16，会被池底顶高 0.2～0.3，面具悬在水面上方。
    /// 在前作温泉里游泳时把碰撞体下沿收上去这么多（上沿、宽度不变，两边的池壁照样挡着），一出水（跳出、翻出、挨打、换场景）就还原。
    /// </summary>
    internal const float FeetLift = 0.4f;
    // 小骑士脚底在原点下 1.39，漂浮时原点在水面上 0.4。收起 0.2 后水下还留 0.79，避开池底也能碰到回复区域。
    private const float KnightFeetLift = 0.2f;

    private static bool enteringOurs;
    private static SurfaceWaterRegion? enteredRegion;
    private readonly SpringLifeblood lifeblood = new();
    private static readonly List<(BoxCollider2D Box, Vector2 Size, Vector2 Offset)> lifted = new(2);

    internal static bool FeetLifted => lifted.Count != 0 && lifted[0].Box != null;

    internal static void NoteEnter(SurfaceWaterRegion region)
    {
        enteredRegion = region;
        enteringOurs = region != null && Owns(region);
    }

    internal static SpringLifeblood? CurrentSpring => enteringOurs && enteredRegion != null
        && enteredRegion.TryGetComponent(out Hk1SpringSurface spring) && spring.isActiveAndEnabled
        ? spring.lifeblood : null;

    private void LateUpdate()
    {
        lifeblood.FinishPending();
    }

    internal static bool TryExitKnightWater(HeroWaterController water)
    {
        if ((!enteringOurs && ModeController.Instance is not { InMode: true }) || !KnightCompat.Active)
        {
            return false;
        }
        // 战场的普通水面也会走 TumbleOut。DebugMod 1.2.2 在那里调用旧的 ExitedWater(bool)，
        // 大黄蜂残留的 swimming 会让 TransitionPoint 把小骑士从上下出口推回去。
        // 让大黄蜂走原生平地出水，小骑士自己跳出。KIS 在这个入口也保留了激流溺水保护。
        if (water.IsInWater)
        {
            water.ExitWaterRegionIfInside();
            return true;
        }
        // 原版在 TumbleOut 前就清掉 IsInWater 和 insideRegion。若上次出水被中断，
        // 换场时 OnNextSceneLoaded 再来，ExitWaterRegionIfInside 已不会执行任何清理。
        if (water.CurrentState != HeroWaterController.States.Inactive)
        {
            water.ExitedWaterWalking();
            return true;
        }
        return false;
    }

    private static bool Swimming(PlayMakerFSM? swim) =>
        swim != null && swim.ActiveStateName is "Enter" or "Idle" or "Swim Left" or "Swim Right";

    // KeepHornet 只在 Update 同步位置。大黄蜂先碰水时，EnteredWater 已经通过 KIS
    // 关了骑士的输入和重力。收脚后骑士可能碰不到水，必须让 Surface Water 接手游泳和跳跃。
    private static void EnterKnightSpring(HeroWaterController water, MonoBehaviour knight, BoxCollider2D box)
    {
        if (enteredRegion == null || KnightCompat.Busy)
        {
            return;
        }
        var swim = PlayMakerFSM.FindFsmOnGameObject(knight.gameObject, "Surface Water");
        var body = box.attachedRigidbody;
        if (swim != null && swim.isActiveAndEnabled && body != null)
        {
            // 只在本次入水时补发。跳出时会经过 Frame、Regain Control 和 Inactive，不能在 Stay 里反复吸回。
            if (swim.ActiveStateName == "Inactive")
            {
                body.position = new Vector2(body.position.x, enteredRegion.HeroSurfaceY);
                swim.SendEvent("SURFACE ENTER");
                GodhomePlugin.Log.LogInfo($"[Godhome] 温泉补发小骑士入水 / spring: sent SURFACE ENTER → {swim.ActiveStateName}");
            }
            if (Swimming(swim) || swim.ActiveStateName is "Jump Out" or "Translate?" or "Frame" or "Regain Control")
            {
                return;
            }
        }
        // 旧版或被其他模组停用的游泳 FSM 没接手时，不能把人留在禁止操作的状态。
        GodhomePlugin.Log.LogWarning("[Godhome] 小骑士未进入游泳状态，归还操作 / spring: Knight swim unavailable, releasing control");
        water.ExitWaterRegionIfInside();
    }

    // 骑士先触水时，Surface Water 已关掉重力，而 KeepHornet 要到 Update 才把位置抄给大黄蜂。
    // 只在等待大黄蜂入水期间补一次高度，随后交回 KnightWaterController。跳出阶段不拉回水里。
    private void OnTriggerStay2D(Collider2D collision)
    {
        var knight = KnightCompat.ActiveHero;
        if (knight == null || collision.gameObject != knight.gameObject || Region == null || KnightCompat.Busy)
        {
            return;
        }
        var hero = HeroController.SilentInstance;
        var body = collision.attachedRigidbody;
        if (hero != null && !hero.cState.swimming && body != null && !Mathf.Approximately(body.position.y, Region.HeroSurfaceY)
            && Swimming(PlayMakerFSM.FindFsmOnGameObject(knight.gameObject, "Surface Water")))
        {
            body.position = new Vector2(body.position.x, Region.HeroSurfaceY);
        }
    }

    // 丝之歌的水面关掉时只把自己从名单里拿掉，不让主角出水（换场景时主角另有出水）。
    // 前作温泉的区域在场景里被关掉、大黄蜂正泡在这块水里时，补上出水：不然她在岸上也一直游着、碰撞体收着（审查）。
    private void OnDisable()
    {
        lifeblood.FinishPending();
        // 1.1 起主角还没就位时碰到水面，入水挂在 heroInPosition 回调上，回调只看 heroColliderInside：
        // 水面关掉时清掉，免得就位后进了这块已经关掉的水（Codex 审查 1.1 适配）。
        if (Region != null)
        {
            HeroColliderInside(Region) = null;
        }
        var gm = GameManager.UnsafeInstance;
        var hero = HeroController.SilentInstance;
        if (Region == null || enteredRegion != Region || gm == null || gm.IsInSceneTransition || hero == null
            || !hero.isActiveAndEnabled && !KnightCompat.Active)
        {
            return;
        }
        var water = hero.GetComponent<HeroWaterController>();
        if (water != null && water.IsInWater)
        {
            water.ExitWaterRegion(false);
            // 1.1 起入水时把墨染（Inked）的消退加快到 10 倍，正常出水（SurfaceWaterRegion.DoHeroExit）才还原；这条兜底也还原（Codex 审查）。
            StatusVignette.SetTempStatusSpeedModifier(StatusVignette.TempStatusTypes.Inked, 1f);
        }
    }

    internal static void LiftFeet(HeroWaterController water)
    {
        // 用 Unity 的判空：主角在水里被销毁（退回主菜单）时 ExitedWater 不跑，留下的旧引用不能挡住下一次。
        if (!enteringOurs || FeetLifted || water.GetComponent<Collider2D>() is not BoxCollider2D box)
        {
            return;
        }
        lifted.Clear();
        // 0.7.1 的 Surface Water 靠小骑士触水启动，KnightWaterController 则等大黄蜂也触水才接手高度。
        // KeepHornet 只在切换时复制一次碰撞体，进出水必须同步调整两边的下沿。
        var knight = KnightCompat.ActiveHero;
        if (knight != null && knight.TryGetComponent(out BoxCollider2D knightBox))
        {
            Lift(box, KnightFeetLift);
            Lift(knightBox, KnightFeetLift);
            EnterKnightSpring(water, knight, knightBox);
        }
        else
        {
            Lift(box, FeetLift);
        }

        static void Lift(BoxCollider2D body, float amount)
        {
            lifted.Add((body, body.size, body.offset));
            body.size = new Vector2(body.size.x, body.size.y - amount);
            body.offset = new Vector2(body.offset.x, body.offset.y + amount / 2f);
        }
    }

    internal static void DropFeet()
    {
        foreach (var (box, size, offset) in lifted)
        {
            if (box != null)
            {
                box.size = size;
                box.offset = offset;
            }
        }
        bool withKnight = lifted.Count == 2;
        lifted.Clear();
        if (withKnight && KnightCompat.ActiveHero is { } knight)
        {
            // 瞬移、关闭水域时没有按跳，骑士的游泳状态机还在接管移动。正常跳出时让它自己走完。
            var swim = PlayMakerFSM.FindFsmOnGameObject(knight.gameObject, "Surface Water");
            if (Swimming(swim))
            {
                swim.SendEvent("LEAVING SCENE");
                // Cancel All 只停声音。ExitedWater 已经归还操作，照骑士正常跳出再清掉游泳标记。
                knight.SendMessage("NotSwimming", SendMessageOptions.DontRequireReceiver);
                if (!KnightCompat.Busy)
                {
                    knight.SendMessage("AffectedByGravity", true, SendMessageOptions.DontRequireReceiver);
                }
            }
        }
    }

    /// <summary>前作前厅的湖：温泉在它中间，湖比温泉宽，湖面和温泉的水面一样高。</summary>
    internal const string LakeName = "Surface Water Region";

    /// <summary>在前作温泉旁边放一块丝之歌的水面（场景刚加载、Start 还没跑时调）。水域太小、水面不在水域里就不放。</summary>
    internal static Hk1SpringSurface? Attach(GameObject spring, BoxCollider2D water, GameObject[] roots)
    {
        Bounds b = water.bounds;
        float surface = spring.transform.position.y + SurfaceAboveRegion;
        if (b.size.x < 1f || surface - b.min.y < 0.5f || surface > b.max.y + 1f)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 前作温泉的水域对不上，没加水面 / hk1 spring: water box does not fit, no surface added"
                + $"（{spring.scene.name}，水域 / box ({b.min.x:0.00}, {b.min.y:0.00})~({b.max.x:0.00}, {b.max.y:0.00})，水面 / surface {surface:0.00}）");
            return null;
        }
        // 前厅的温泉在一片前作的湖里（湖面下沿 10.9，温泉水面 11.6）。前作小骑士在整片湖里都浮着（湖的 FSM 把他放到湖面上），
        // 大黄蜂也该一样：水面照湖和温泉合起来的宽度放，免得游出温泉的范围就翻出水面、或在湖里别处沉底。
        float minX = b.min.x, maxX = b.max.x, minY = b.min.y;
        foreach (GameObject lake in roots.Where(r => r.name == LakeName))
        {
            if (lake.TryGetComponent(out BoxCollider2D lb) && lb.bounds.max.y > surface - 1.5f && lb.bounds.max.y < surface + 0.5f)
            {
                minX = Mathf.Min(minX, lb.bounds.min.x);
                maxX = Mathf.Max(maxX, lb.bounds.max.x);
                minY = Mathf.Min(minY, lb.bounds.min.y);
            }
        }
        // 关着建好、字段填完再打开：SurfaceWaterRegion 的 Awake 在打开时才跑（那时已认得出是这块水面）。
        // 放在场景根上，不挂到前作区域底下：免得它的触发事件也传给前作温泉的 FSM。
        var go = new GameObject(ObjectName);
        go.SetActive(false);
        SceneManager.MoveGameObjectToScene(go, spring.scene);
        go.layer = spring.layer;
        go.transform.position = new Vector3((minX + maxX) / 2f, surface, spring.transform.position.z);
        var box = go.AddComponent<BoxCollider2D>();
        box.isTrigger = true;
        box.size = new Vector2(maxX - minX, surface - minY);
        box.offset = new Vector2(0f, -box.size.y / 2f);
        var marker = go.AddComponent<Hk1SpringSurface>();
        var region = go.AddComponent<SurfaceWaterRegion>();
        region.Color = Color.white;
        SpaAnims(region) = true;
        RejectLure(region) = true;
        marker.Box = box;
        marker.Region = region;
        go.SetActive(true);
        GodhomePlugin.Log.LogInfo($"[Godhome] 前作温泉加了丝之歌的水面 / hk1 spring surface added: {spring.scene.name}，水面 / surface {surface:0.00}，"
            + $"范围 / span x {minX:0.00}~{maxX:0.00}，下沿 / bottom {minY:0.00}{(maxX - minX > b.size.x + 0.01f ? "（含前作的湖 / includes the hk1 lake）" : "")}");
        return marker;
    }
}

/// <summary>
/// 前作温泉的水面没有预制体：丝之歌水面自己的对象池和水花跳过，水花由前作温泉的 FSM 放。
/// 1.1 起 Awake 是 ReelbugSource.Awake 的重写（先跑基类：挂存档项、找“Corpse Splash”FSM，这块水面两样都没有），整段跳过不影响；
/// 溅水的两个方法多了“放不放声音”的参数。
/// </summary>
[HarmonyPatch(typeof(SurfaceWaterRegion))]
internal static class Hk1SpringSurfacePatch
{
    [HarmonyPrefix]
    [HarmonyPatch("Awake")]
    private static bool Awake(SurfaceWaterRegion __instance) => !Hk1SpringSurface.Owns(__instance);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(SurfaceWaterRegion.DoSplashIn), typeof(Transform), typeof(Vector3), typeof(bool), typeof(bool))]
    private static bool SplashIn(SurfaceWaterRegion __instance) => !Hk1SpringSurface.Owns(__instance);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(SurfaceWaterRegion.DoSplashInSmall))]
    private static bool SplashInSmall(SurfaceWaterRegion __instance) => !Hk1SpringSurface.Owns(__instance);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(SurfaceWaterRegion.DoSplashOut), typeof(Transform), typeof(Vector2), typeof(bool))]
    private static bool SplashOut(SurfaceWaterRegion __instance) => !Hk1SpringSurface.Owns(__instance);
}

/// <summary>在前作温泉里游泳时碰撞体下沿收上去，出水还原（见 Hk1SpringSurface.FeetLift）。</summary>
[HarmonyPatch(typeof(HeroWaterController))]
internal static class Hk1SpringSwimPatch
{
    // 跳出水面又落回去时（还在同一块水里）不再调 EnterWaterRegion，记下的是上一次进的那块。
    [HarmonyPrefix]
    [HarmonyPatch(nameof(HeroWaterController.EnterWaterRegion))]
    private static void BeforeEnter(SurfaceWaterRegion surfaceWater) => Hk1SpringSurface.NoteEnter(surfaceWater);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(HeroWaterController.ExitWaterRegion), typeof(bool))]
    private static bool BeforeExit(HeroWaterController __instance) => !Hk1SpringSurface.TryExitKnightWater(__instance);

    // EnteredWater 在危险复活途中直接返回（状态还是 Inactive，之后的出水也不会走 ExitedWater）：这时不收脚，
    // 不然上岸后碰撞体一直短一截（Codex 审查 1.1 适配）。
    [HarmonyPostfix]
    [HarmonyPatch("EnteredWater")]
    private static void AfterEntered(HeroWaterController __instance)
    {
        if (__instance.CurrentState != HeroWaterController.States.Inactive)
        {
            Hk1SpringSurface.LiftFeet(__instance);
            Hk1SpringSurface.CurrentSpring?.CheckOnEntry();
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch("ExitedWater")]
    private static void AfterExited() => Hk1SpringSurface.DropFeet();
}
