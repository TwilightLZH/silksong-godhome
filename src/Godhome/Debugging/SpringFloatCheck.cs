using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Godhome;

/// <summary>
/// 调试：前作温泉里大黄蜂浮在水面上（Hk1SpringSurface）。从水面上方落进去：要浮在水面上、放本作温泉的漂浮动画、
/// 前作温泉的 FSM 也认得她在水里、漂着照样回血；从水里跳起来、落回去又浮起来；离开温泉后能动、重力还原。
/// 巡视（前厅、屋顶）和第一万神殿自检的温泉休息点都跑。
/// </summary>
internal static class SpringFloatCheck
{
    private static readonly MethodInfo TryDoJump = AccessTools.Method(typeof(HeroWaterController), "TryDoJump");

    private static string B(Bounds b) => $"({b.min.x:0.00}, {b.min.y:0.00})~({b.max.x:0.00}, {b.max.y:0.00})";

    private static readonly RaycastHit2D[] Hits = new RaycastHit2D[1];

    // 地形层上往下找地面（不算触发器）。
    private static float Floor(float x, float from)
    {
        var filter = new ContactFilter2D { useTriggers = false, useLayerMask = true, layerMask = 1 << 8 };
        return Physics2D.Raycast(new Vector2(x, from), Vector2.down, filter, Hits, 30f) > 0 ? Hits[0].point.y : float.NaN;
    }

    // 离这个场景里最近的出口触发区多远（放人上岸时别放进出口里）。
    private static float GateDistance(Scene scene, Vector2 at) => TransitionPoint.TransitionPoints
        .Where(t => t != null && t.gameObject.scene == scene && t.isActiveAndEnabled)
        .Select(t => t.GetComponent<Collider2D>())
        .Where(c => c != null && c.enabled)
        .Select(c => Vector2.Distance(c.ClosestPoint(at), at))
        .DefaultIfEmpty(999f)
        .Min();

    private static IEnumerator Until(Func<bool> ok, float seconds)
    {
        float until = Time.unscaledTime + seconds;
        while (Time.unscaledTime < until && !ok())
        {
            yield return null;
        }
    }

    private static readonly AccessTools.FieldRef<DamageEnemies, string> ContactEvent = AccessTools.FieldRefAccess<DamageEnemies, string>("contactFSMEvent");

    private static string Path(Transform t) => FsmDump.PathOf(t);

    // 诊断：这个场景里所有丝之歌水面、事件名是空的伤害组件，大黄蜂身体周围的碰撞体。
    private static string Around(Scene scene, Bounds body)
    {
        var parts = new System.Collections.Generic.List<string>();
        parts.Add("水面 / surfaces: " + string.Join("；", Object.FindObjectsByType<SurfaceWaterRegion>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Select(r => $"{r.gameObject.scene.name}/{Path(r.transform)} y {r.transform.position.y:0.00} heroY {r.HeroSurfaceY:0.00} spa {r.UseSpaAnims} on {r.isActiveAndEnabled} box {B(r.Bounds)}")));
        DamageEnemies[] nullEvents = Object.FindObjectsByType<DamageEnemies>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(d => d.gameObject.scene == scene && ContactEvent(d) == null).ToArray();
        parts.Add($"事件名为空的伤害组件 / damagers with a null contact event: {nullEvents.Length}：" + string.Join("；", nullEvents.Take(12)
            .Select(d => $"{Path(d.transform)} layer {d.gameObject.layer} on {d.isActiveAndEnabled} at ({d.transform.position.x:0.0}, {d.transform.position.y:0.0})")));
        // 前作自己的水面物体（前厅有一片，叫 Surface Water Region）：组件、FSM 状态；FSM 整个写到文件里。
        var sb = new System.Text.StringBuilder();
        foreach (GameObject root in scene.GetRootGameObjects().Where(g => g.name.Contains("Water")))
        {
            foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
            {
                parts.Add($"前作水物体 / hk1 water object {Path(tr)} layer {tr.gameObject.layer} on {tr.gameObject.activeInHierarchy} at ({tr.position.x:0.00}, {tr.position.y:0.00})："
                    + string.Join(",", tr.GetComponents<Component>().Select(c => c == null ? "missing" : c is PlayMakerFSM f ? $"FSM {f.FsmName}@{f.ActiveStateName}" : c.GetType().Name)));
                foreach (PlayMakerFSM f in tr.GetComponents<PlayMakerFSM>())
                {
                    FsmDump.Write(f, sb);
                }
            }
        }
        if (sb.Length > 0)
        {
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "Godhome", $"hk1-water-fsm-{scene.name}.txt"), sb.ToString(), new System.Text.UTF8Encoding(false));
            }
            catch (Exception e)
            {
                parts.Add("FSM 写不出来 / fsm dump failed: " + e.Message);
            }
        }
        Bounds around = body;
        around.Expand(new Vector3(1f, 1f, 0f));
        parts.Add("身体周围 / around the body: " + string.Join("；", Physics2D.OverlapAreaAll(around.min, around.max)
            .Where(c => c.gameObject.layer != 9)
            .Select(c => $"{Path(c.transform)} {c.GetType().Name} layer {c.gameObject.layer}{(c.isTrigger ? " trigger" : "")}{(c.usedByEffector ? " effector" : "")} {B(c.bounds)}")));
        return string.Join("；；", parts);
    }

    /// <param name="label">报告里的名字。</param>
    /// <param name="tag">截图文件名用的短名（英文）。</param>
    /// <param name="check">(名字, 过没过, 细节)。</param>
    /// <param name="shot">按短名截一张图。</param>
    /// <summary>回蓝血的药液（资源名）。</summary>
    private const string LifebloodSyringe = "Lifeblood Syringe";

    private static ToolItemStatesLiquid? Liquid(string name) =>
        ToolItemManager.GetAllTools().OfType<ToolItemStatesLiquid>().FirstOrDefault(t => t != null && t.name == name && t.IsUnlocked);

    /// <summary>药液工具的次数和储液都清空。</summary>
    private static void Drain(ToolItemStatesLiquid? tool)
    {
        if (tool == null)
        {
            return;
        }
        PlayerData pd = PlayerData.instance;
        ToolItemsData.Data data = pd.GetToolData(tool.name);
        data.AmountLeft = 0;
        pd.SetToolData(tool.name, data);
        ToolItemLiquidsData.Data liquid = pd.ToolLiquids.GetData(tool.name);
        liquid.RefillsLeft = 0;
        pd.ToolLiquids.SetData(tool.name, liquid);
        ToolItemManager.ReportAllBoundAttackToolsUpdated();
    }

    internal static IEnumerator Run(string label, string tag, Action<string, bool, string> check, Func<string, IEnumerator> shot)
    {
        HeroController h = HeroController.instance;
        string scene = GameManager.instance.GetSceneNameString();
        Hk1SpringSurface? surf = Object.FindObjectsByType<Hk1SpringSurface>(FindObjectsSortMode.None).FirstOrDefault(s => s.gameObject.scene.name == scene);
        GameObject? spring = surf != null ? surf.gameObject.scene.GetRootGameObjects().FirstOrDefault(g => g.name == "Spa Region") : null;
        PlayMakerFSM? fsm = spring != null ? spring.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Spa Region") : null;
        BoxCollider2D? water = spring != null ? spring.GetComponent<BoxCollider2D>() : null;
        HeroWaterController? wc = h != null ? h.GetComponent<HeroWaterController>() : null;
        Collider2D? hbox = h != null ? h.GetComponent<Collider2D>() : null;
        tk2dSpriteAnimator? anim = h != null ? h.GetComponent<tk2dSpriteAnimator>() : null;
        check($"{label}：温泉水面 / spring surface", surf != null && fsm != null && water != null && wc != null && hbox != null,
            $"{scene}，水面 / surface {(surf != null ? "有 / yes" : "无 / none")}，前作区域 / spa region {(spring != null ? "有 / yes" : "无 / none")}，FSM {(fsm != null ? fsm.ActiveStateName : "-")}");
        if (h == null || surf == null || fsm == null || water == null || wc == null || hbox == null)
        {
            yield break;
        }
        PlayerData pd = PlayerData.instance;
        float surfaceY = surf.SurfaceY;
        float floatY = surfaceY + 0.4f;
        Bounds fb = surf.Box.bounds;
        string Clip() => anim != null && anim.CurrentClip != null ? anim.CurrentClip.name : "-";
        string Fsm() => fsm != null ? fsm.ActiveStateName : "-";
        string Hero() => $"人在 / hero ({h.transform.position.x:0.00}, {h.transform.position.y:0.00})，身体 / body {B(hbox.bounds)}，脚收上去 / feet lifted {Hk1SpringSurface.FeetLifted}，"
            + $"水里 / in water {wc.IsInWater}，状态 / state {wc.CurrentState}，swimming {h.cState.swimming}，动画 / clip {Clip()}，前作 FSM {Fsm()}";
        check($"{label}：温泉的样子 / spring layout", true,
            $"前作区域 / spa region ({spring!.transform.position.x:0.00}, {spring.transform.position.y:0.00}) layer {spring.layer}，前作水域 / hk1 box {B(water.bounds)}，"
            + $"水面 / surface {surfaceY:0.00}，漂浮区 / float box {B(fb)} layer {surf.gameObject.layer}（和大黄蜂相撞 / collides with hero {!Physics2D.GetIgnoreLayerCollision(surf.gameObject.layer, h.gameObject.layer)}），"
            + $"池底 / pool floor {Floor(fb.center.x, surfaceY):0.00}，左岸 / left bank {Floor(fb.min.x - 0.6f, surfaceY + 6f):0.00}，右岸 / right bank {Floor(fb.max.x + 0.6f, surfaceY + 6f):0.00}，{Hero()}");

        // 1. 从水面上方落进去。
        Vector3 back = h.transform.position;
        float bodyHeight = hbox.bounds.size.y;
        // 出水后碰撞体要和进水前一模一样：大小和偏移都比（审查：只比高度看不出偏移没还原）。
        var hb = hbox as BoxCollider2D;
        Vector2 size0 = hb != null ? hb.size : Vector2.zero, offset0 = hb != null ? hb.offset : Vector2.zero;
        bool Restored() => hb != null && (hb.size - size0).sqrMagnitude < 1e-6f && (hb.offset - offset0).sqrMagnitude < 1e-6f;
        string Box() => hb != null ? $"size ({hb.size.x:0.000}, {hb.size.y:0.000}) offset ({hb.offset.x:0.000}, {hb.offset.y:0.000})，进水前 / before ({size0.x:0.000}, {size0.y:0.000}) ({offset0.x:0.000}, {offset0.y:0.000})" : "不是方盒 / not a box";
        if (pd.health == pd.CurrentMaxHealth && pd.health > 1)
        {
            pd.health--;
        }
        int hpBefore = pd.health;
        // 温泉补的药液（0.21.0，PR #12）：跳蚤秘酿要补满次数和储液，回蓝血的血液针剂不补（只在长椅补，见 RunToolSupply.SpringLiquid）。
        // 进水前两件都清空，泡过以后看；针剂看完放回原样。没解锁的不测。
        ToolItemStatesLiquid? brew = Liquid(RunToolSupply.SpringLiquid);
        ToolItemStatesLiquid? syringe = Liquid(LifebloodSyringe);
        ToolItemsData.Data syringeTool = syringe != null ? pd.GetToolData(syringe.name) : default;
        ToolItemLiquidsData.Data syringeLiquid = syringe != null ? pd.ToolLiquids.GetData(syringe.name) : default;
        Drain(brew);
        Drain(syringe);
        h.transform.position = new Vector3(fb.center.x, surfaceY + 2f, back.z);
        if (h.Body != null)
        {
            h.Body.linearVelocity = Vector2.zero;
        }
        Physics2D.SyncTransforms();
        // 诊断：进水前后每帧的高度（变了才记）。
        var trace = new System.Text.StringBuilder();
        float t0 = Time.unscaledTime, lastY = float.NaN;
        string lastState = "";
        while (Time.unscaledTime - t0 < 2.5f)
        {
            float yy = h.transform.position.y;
            string st = $"{wc.IsInWater}/{wc.CurrentState}/{Clip()}";
            if (Mathf.Abs(yy - lastY) > 0.005f || st != lastState)
            {
                trace.Append($" {Time.unscaledTime - t0:0.00}s y{yy:0.00} {st} v{(h.Body != null ? h.Body.linearVelocity.y : 0f):0.0}");
                lastY = yy;
                lastState = st;
            }
            if (trace.Length > 3000)
            {
                break;
            }
            yield return null;
        }
        check($"{label}：进水过程 / entering", true, trace.ToString());
        yield return Until(() => wc.IsInWater && wc.CurrentState != HeroWaterController.States.Inactive, 4f);
        yield return Until(() => wc.CurrentState == HeroWaterController.States.Idle && Clip().EndsWith("Idle", StringComparison.Ordinal), 4f);
        yield return new WaitForSecondsRealtime(2.5f);
        float y = h.transform.position.y;
        check($"{label}：浮在温泉水面上 / floating on the spring",
            wc.IsInWater && wc.CurrentState == HeroWaterController.States.Idle && h.cState.swimming && Mathf.Abs(y - floatY) < 0.05f
            && Hk1SpringSurface.FeetLifted && Clip().StartsWith("Spa Surface", StringComparison.Ordinal),
            $"要浮在 / want y {floatY:0.00}，碰撞体高 / body height {bodyHeight:0.00} → {hbox.bounds.size.y:0.00}，{Hero()}；；{Around(surf.gameObject.scene, hbox.bounds)}");
        check($"{label}：前作温泉也认得她在水里 / the hk1 spring sees her in the water", Fsm() is "Stay" or "Heal Pause" or "Healing" or "Heal" or "Max Check",
            $"前作 FSM {Fsm()}，前作水域 / hk1 box {B(water.bounds)}，身体 / body {B(hbox.bounds)}");
        check($"{label}：漂着回血 / heals while floating", pd.health > hpBefore || pd.health >= pd.CurrentMaxHealth,
            $"血 / hp {hpBefore} → {pd.health}/{pd.CurrentMaxHealth}");
        if (brew != null && syringe != null)
        {
            int brewCap = ToolItemManager.GetToolStorageAmount(brew);
            int brewLeft = pd.GetToolData(brew.name).AmountLeft, brewRefills = pd.ToolLiquids.GetData(brew.name).RefillsLeft;
            int syrLeft = pd.GetToolData(syringe.name).AmountLeft, syrRefills = pd.ToolLiquids.GetData(syringe.name).RefillsLeft;
            check($"{label}：温泉补跳蚤秘酿、不补血液针剂 / the spring refills Flea Brew but not the Lifeblood Syringe",
                brewLeft >= brewCap && brewRefills >= brew.RefillsMax && syrLeft == 0 && syrRefills == 0,
                $"进水前两件都清空 / both emptied before entering；跳蚤秘酿 / Flea Brew {brewLeft}/{brewCap}，储液 / refills {brewRefills}/{brew.RefillsMax}；"
                + $"血液针剂 / Lifeblood Syringe {syrLeft}，储液 / refills {syrRefills}（放回 / restored to {syringeTool.AmountLeft}，{syringeLiquid.RefillsLeft}）");
            pd.SetToolData(syringe.name, syringeTool);
            pd.ToolLiquids.SetData(syringe.name, syringeLiquid);
            ToolItemManager.ReportAllBoundAttackToolsUpdated();
        }
        else
        {
            check($"{label}：温泉补跳蚤秘酿、不补血液针剂 / the spring refills Flea Brew but not the Lifeblood Syringe", false,
                $"工具没解锁，没有测 / tools not unlocked: Flea Brew {(brew != null)}，Lifeblood Syringe {(syringe != null)}");
        }
        yield return shot(tag + "-spring-float");

        // 2. 从水里跳起来（玩家按跳：HeroWaterController.TryDoJump）。没人按住跳键，只是一小跳，会落回水里，要再浮起来。
        object? jumped = TryDoJump.Invoke(wc, null);
        bool left = wc.CurrentState == HeroWaterController.States.Inactive && !Hk1SpringSurface.FeetLifted;
        bool leftRestored = Restored();
        string leftBox = Box();
        float top = h.transform.position.y;
        float until = Time.unscaledTime + 0.5f;
        while (Time.unscaledTime < until)
        {
            yield return null;
            top = Mathf.Max(top, h.transform.position.y);
        }
        check($"{label}：从温泉里跳起来 / jumped out of the spring", jumped is true && left && leftRestored && top > floatY + 0.8f,
            $"TryDoJump {jumped}，当时出水 / left the water {left}，碰撞体还原 / body restored {leftRestored}（{leftBox}），最高 / highest y {top:0.00}（水面上 / float y {floatY:0.00}），{Hero()}");
        yield return Until(() => wc.IsInWater && wc.CurrentState != HeroWaterController.States.Inactive, 4f);
        yield return new WaitForSecondsRealtime(1.5f);
        check($"{label}：落回去又浮起来 / floats again after falling back",
            wc.IsInWater && h.cState.swimming && Mathf.Abs(h.transform.position.y - floatY) < 0.05f && Hk1SpringSurface.FeetLifted, Hero());

        // 2b. 泡着的时候这块水面被关掉（前作温泉的区域被关）：要出水、碰撞体还原，不能在岸上还游着。再打开。
        surf.gameObject.SetActive(false);
        yield return null;
        yield return null;
        check($"{label}：水面关掉时出水 / leaves the water when the surface is switched off",
            !wc.IsInWater && wc.CurrentState == HeroWaterController.States.Inactive && !h.cState.swimming && !Hk1SpringSurface.FeetLifted && Restored(),
            $"{Box()}，{Hero()}");
        surf.gameObject.SetActive(true);
        yield return new WaitForSecondsRealtime(1.5f);

        // 3. 离开温泉：放到岸上（等于从水域里出去，翻出水面），之后能动、重力还原、碰撞体还原。
        // 不放回原处：屋顶的落点就在下面出口的触发区上，放回去会切回前厅。
        float leftX = fb.min.x - 1.5f, rightX = fb.max.x + 1.5f;
        float leftBank = Floor(leftX, surfaceY + 6f), rightBank = Floor(rightX, surfaceY + 6f);
        bool leftOk = !float.IsNaN(leftBank) && leftBank >= surfaceY, rightOk = !float.IsNaN(rightBank) && rightBank >= surfaceY;
        bool useLeft = leftOk && (!rightOk || GateDistance(surf.gameObject.scene, new Vector2(leftX, leftBank + 1f))
            >= GateDistance(surf.gameObject.scene, new Vector2(rightX, rightBank + 1f)));
        float bankX = useLeft ? leftX : rightX, bankY = useLeft ? leftBank : rightBank;
        if (!leftOk && !rightOk)
        {
            bankX = back.x;
            bankY = Floor(back.x, back.y + 1f) is float f && !float.IsNaN(f) ? f : back.y - 1f;
        }
        Sanctum.StandAt(h, bankX, bankY);
        yield return new WaitForSecondsRealtime(0.4f);
        yield return Until(() => h.acceptingInput && !h.controlReqlinquished && wc.CurrentState == HeroWaterController.States.Inactive, 4f);
        yield return new WaitForSecondsRealtime(0.8f);
        Rigidbody2D? rb = h.Body;
        check($"{label}：离开温泉后能动 / can move after leaving the spring",
            !wc.IsInWater && wc.CurrentState == HeroWaterController.States.Inactive && !h.cState.swimming && h.acceptingInput && !h.controlReqlinquished
            && rb != null && rb.gravityScale > 0f && Fsm() == "Detect" && !Hk1SpringSurface.FeetLifted && Restored(),
            $"{Hero()}，岸 / bank ({bankX:0.00}, {bankY:0.00})，碰撞体 / body {Box()}，能动 / input {h.acceptingInput}，收走控制 / relinquished {h.controlReqlinquished}，重力 / gravity {(rb != null ? rb.gravityScale : -1f):0.##}");
    }
}
