using System.Linq;
using UnityEngine;

namespace Godhome;

/// <summary>
/// 屋顶温泉左边的暗墙（#16）。前作从 TAKE DAMAGE 的发送者读 damages_enemy，丝之歌的针击
/// 不给这面没有 HealthManager 的墙发这个事件。只接管命中判定，后面仍走墙自己的四次受击、
/// 移除 Camera Locks 里的第二道碰撞、揭开遮罩和 PersistentBoolItem 记录。
/// </summary>
internal sealed class Hk1RoofSpringWall : MonoBehaviour, IHitResponder
{
    private PlayMakerFSM control = null!;

    internal static void Prepare(GameObject[] roots)
    {
        GameObject? wall = roots.FirstOrDefault(r => r.name == "Breakable Wall_Silhouette");
        PlayMakerFSM? fsm = wall?.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "breakable_wall_v2");
        if (wall == null || fsm == null || fsm.Fsm.GetState("Hit") == null)
        {
            GodhomePlugin.Log.LogWarning("[Godhome] 找不到屋顶温泉左侧的暗墙机关 / roof spring wall FSM not found");
            return;
        }
        if (wall.GetComponent<Hk1RoofSpringWall>() == null)
        {
            wall.AddComponent<Hk1RoofSpringWall>().control = fsm;
        }
    }

    public bool HitOncePerAttack => true;

    public IHitResponder.HitResponse Hit(HitInstance hit)
    {
        if (!hit.IsFirstHit || !hit.IsNailDamage || ModeController.Instance?.State != LoomState.Lobby
            || !control.isActiveAndEnabled || control.ActiveStateName != "Idle")
        {
            return IHitResponder.Response.None;
        }
        // 只有竖井侧的触发区会唤醒墙。离开后有一秒延迟，温泉侧子碰撞体的命中也会传到父物体。
        HeroController? hero = HeroController.SilentInstance;
        if (hero == null || hero.transform.position.x >= transform.position.x)
        {
            return IHitResponder.Response.None;
        }
        control.SetState("Hit");
        return IHitResponder.Response.GenericHit;
    }
}
