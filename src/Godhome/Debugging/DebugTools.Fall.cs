using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Godhome;

/// <summary>
/// 调试：坠落保护专项（arena.fallRespawnY，0.21.0，PR #12：针姬、阿伯沙姆的高台不加墙，开战后掉到线下就扣一次原版尖刺伤害、回到落点，
/// 见 Arena.CheckFall）。只对写了 fallRespawnY 的 Boss 跑，开战以后、开打之前：
/// 1. 坠落线和落点之间有没有站得住、却不会触发保护的地方（往下打射线找朝上的地面，头顶留得下人）。审查时阿伯沙姆巢下的石柱顶就是这种。
/// 2. 关掉无敌，放到平台一边外面、线下一格的空中：要只走一次危险复活、回到落点附近、能动、扣了血、Boss 血量没变、还在战斗。
/// 3. 开着无敌（尖刺伤害被挡掉），放到另一边：要被直接接回落点、没走危险复活、不扣血。
/// 人放过去是瞬移（自检做不了平台跳跃）。最后放回落点接着打。致死坠落走游戏自己的死亡流程，这里不测。
/// </summary>
internal sealed partial class DebugTools
{
    private static bool FallChecked(BossDef b) => b.Arena.FallRespawnY.HasValue;

    private IEnumerator FallChecks(ModeController mc, BossDef b, string shot, Row row)
    {
        float limit = b.Arena.FallRespawnY!.Value;
        HeroController hero = HeroController.instance;
        Collider2D? heroCol = hero != null ? hero.GetComponent<Collider2D>() : null;
        if (hero == null || heroCol == null || Arena.Landed is not Vector2 home)
        {
            EntryNote(row, false, "坠落保护 / fall guard", $"找不到 / missing：人 / hero {hero != null}，落点 / landing {Arena.Landed.HasValue}");
            yield break;
        }
        yield return Settle(6f, new Vector2[1]);
        Vector2 size = heroCol.bounds.size;
        RaycastHit2D floorHit = Physics2D.Raycast(home, Vector2.down, 10f, 1 << 8);
        float floorY = floorHit.collider != null ? floorHit.point.y : home.y - 1.6f;
        float stand = home.y - floorY;

        // 1. 坠落线和落点之间站得住的地方：落点左右 30 格，从落点下面 2 格往下找到“站上去的高度低于线”为止。
        var ledges = new List<Vector2>();
        float reach = home.y - 2f - (limit - stand - 2f);
        for (float x = home.x - 30f; x <= home.x + 30f; x += 0.5f)
        {
            foreach (RaycastHit2D h in Physics2D.RaycastAll(new Vector2(x, home.y - 2f), Vector2.down, reach, 1 << 8).OrderBy(h => h.distance))
            {
                // 射线起点就在里面的那个碰撞体（距离 0）不算地面。
                if (h.collider == null || h.collider.isTrigger || h.normal.y < 0.7f || h.distance < 0.01f)
                {
                    continue;
                }
                float standY = h.point.y + stand;
                if (standY < limit)
                {
                    break;
                }
                Vector2 centre = h.point + new Vector2(0f, size.y * 0.5f + 0.1f);
                if (Physics2D.OverlapBox(centre, size * 0.9f, 0f, 1 << 8) == null)
                {
                    ledges.Add(new Vector2(x, standY));
                    break;
                }
            }
        }
        EntryNote(row, ledges.Count == 0, "坠落线下面没有站得住的地方 / no standable ledge above the fall line",
            $"线 / line y {limit:0.0}，落点 / landed ({home.x:0.0}, {home.y:0.0})，脚下 / floor y {floorY:0.0}（站着高 / stand {stand:0.0}）；"
            + (ledges.Count == 0 ? "没有 / none" : $"{ledges.Count} 处 / spots：" + string.Join(" ", ledges.Take(16).Select(p => $"({p.x:0.0},{p.y:0.0})"))));

        // 2、3. 平台两边各放一次：一边扣血，一边开着无敌。
        Vector2? left = FallDrop(home, stand, size, limit, -1f, out string leftWhy);
        Vector2? right = FallDrop(home, stand, size, limit, 1f, out string rightWhy);
        GodhomePlugin.Log.LogInfo($"[Godhome]   坠落保护 / fall guard {b.Id}：左边放在 / left drop {leftWhy}，右边放在 / right drop {rightWhy}");
        if (left == null && right == null)
        {
            EntryNote(row, false, "坠落保护 / fall guard", $"两边都找不到能放人的空中 / no drop spot on either side（左 / left {leftWhy}，右 / right {rightWhy}）");
            yield break;
        }
        Vector2 hurtAt = left ?? right!.Value;
        Vector2? caughtAt = left != null ? right : null;
        yield return FallOnce(mc, b, shot, row, home, limit, hurtAt, true);
        if (caughtAt is Vector2 c && mc.State == LoomState.Fight && Allowed())
        {
            yield return Wait(1.5f);
            yield return FallOnce(mc, b, shot, row, home, limit, c, false);
        }
        else
        {
            EntryNote(row, false, "坠落保护（无敌接住）/ fall guard (caught while invincible)", $"另一边没找到能放人的空中，没有测 / no drop spot on the other side（{(left == null ? leftWhy : rightWhy)}）");
        }
        if (mc.State == LoomState.Fight && Allowed())
        {
            Sanctum.StandAt(hero, home.x, floorY);
            yield return Wait(1f);
        }
    }

    /// <summary>
    /// 平台一边外面、线下一格、碰不到地形和伤害的空中。从落点往 side 那边走，脚下 stand + 0.8 格内没有地面就是平台边；
    /// 先碰到墙就没有（这一边不是悬崖）。
    /// </summary>
    private static Vector2? FallDrop(Vector2 home, float stand, Vector2 size, float limit, float side, out string why)
    {
        for (float dx = 0.5f; dx <= 40f; dx += 0.5f)
        {
            float x = home.x + side * dx;
            if (Physics2D.OverlapBox(new Vector2(x, home.y), size * 0.9f, 0f, 1 << 8) != null)
            {
                why = $"先碰到墙 / wall at x {x:0.0}";
                return null;
            }
            if (Physics2D.Raycast(new Vector2(x, home.y), Vector2.down, stand + 0.8f, 1 << 8).collider != null)
            {
                continue;
            }
            for (int k = 0; k < 6; k++)
            {
                var p = new Vector2(x + side * (size.x + 0.6f + k), limit - 1f);
                bool hazard = Physics2D.OverlapBoxAll(p, size * 1.5f, 0f).Any(col => col != null && col.enabled && col.GetComponent<DamageHero>() != null);
                if (!hazard && Physics2D.OverlapBox(p, size, 0f, 1 << 8) == null)
                {
                    why = $"({p.x:0.0}, {p.y:0.0})，平台边 / edge x {x:0.0}";
                    return p;
                }
            }
            why = $"平台边 / edge x {x:0.0} 外面没有空处 / no free air outside";
            return null;
        }
        why = "40 格内没有平台边 / no edge within 40";
        return null;
    }

    private IEnumerator FallOnce(ModeController mc, BossDef b, string shot, Row row, Vector2 home, float limit, Vector2 drop, bool hurt)
    {
        string what = hurt ? "坠落保护（扣血拉回）/ fall guard (hurt and back)" : "坠落保护（无敌接住）/ fall guard (caught while invincible)";
        HeroController hero = HeroController.instance;
        PlayerData pd = PlayerData.instance;
        AllowHeroDamage = hurt;
        yield return WaitFor(() => hurt ? !InvincibleActive && hero.CanTakeDamage() : InvincibleActive, 8f);
        if ((hurt ? InvincibleActive || !hero.CanTakeDamage() : !InvincibleActive) || mc.State != LoomState.Fight || !Allowed())
        {
            AllowHeroDamage = false;
            EntryNote(row, false, what, $"无敌没切过去，没有测 / could not set invincibility (invincible={InvincibleActive}, can={hero.CanTakeDamage()}, state={mc.State})");
            yield break;
        }
        if (hurt && pd.health <= 2)
        {
            hero.AddHealth(3 - pd.health);
        }
        int life0 = pd.health + pd.healthBlue;
        mc.ScanBoss();
        List<HealthManager> hms = mc.BossHealth.Where(h => h != null).ToList();
        string BossHp() => string.Join(",", hms.Select(h => h != null ? h.hp.ToString() : "-"));
        string boss0 = BossHp();
        MoveHero(hero, drop);
        int hazards = 0;
        bool was = false;
        float t = 0f, near = -1f, back = -1f, lowest = drop.y;
        while (t < 12f && Allowed())
        {
            Beat();
            bool hz = hero.cState.hazardDeath || hero.cState.hazardRespawning;
            if (hz && !was)
            {
                hazards++;
            }
            was = hz;
            Vector2 p = hero.transform.position;
            lowest = Mathf.Min(lowest, p.y);
            if (near < 0f && Vector2.Distance(p, home) < 2f)
            {
                near = t;
            }
            if (back < 0f && near >= 0f && !hz && hero.acceptingInput && !hero.controlReqlinquished && hero.cState.onGround)
            {
                back = t;
            }
            if (back >= 0f && t - back >= 1f)
            {
                break;
            }
            yield return null;
            t += IsPaused() ? 0f : Time.unscaledDeltaTime;
        }
        AllowHeroDamage = false;
        Vector2 at = hero.transform.position;
        float off = Vector2.Distance(at, home);
        int life1 = pd.health + pd.healthBlue;
        string boss1 = BossHp();
        bool common = back >= 0f && off < 2f && mc.State == LoomState.Fight && boss1 == boss0;
        bool ok = hurt ? common && hazards == 1 && life1 < life0 : common && hazards == 0 && life1 == life0 && near >= 0f && near < 0.5f;
        EntryNote(row, ok, what,
            $"放在 / dropped at ({drop.x:0.0}, {drop.y:0.0})（线 / line {limit:0.0}），最低到 / lowest y {lowest:0.0}；危险复活 / hazard respawns {hazards}；"
            + $"{(near >= 0f ? $"{near:0.00} 秒回到落点附近 / s back near the landing" : "没回到落点 / never back")}，{(back >= 0f ? $"{back:0.00} 秒能动 / s to control" : "没恢复操作 / no control")}；"
            + $"最后在 / ended at ({at.x:0.0}, {at.y:0.0})，离落点 / from landing {off:0.0}；血加蓝血 / hp+blue {life0}→{life1}；Boss 血量 / boss hp {boss0}→{boss1}；状态 / state {mc.State}");
        yield return Shots.Capture($"{shot}-fall-{(hurt ? "hurt" : "caught")}.jpg", row.Shots);
    }
}
