using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;

namespace Godhome;

/// <summary>
/// [Godhome] Boss 开场演出期间锁住玩家输入（bosses.json 的 arena.patch，type = holdInput，见 docs/arena.md；0.10.8，PR #2）。
///
/// 神居的入场门就在场地里，人落地就能动；原初罪者、崇高圣母灵丝、失心蕾丝的开场演出很长，演出里人能乱跑、
/// 被演出里的动作打到。这个动作插在表里列出的开场状态的最前面：进状态时给主角加一个输入锁
/// （HeroController.AddInputBlocker），离开状态时拿掉。
/// 它自己立刻 Finish，状态什么时候走由原来的动作（动画、等待）决定，不改原版的时间。
///
/// 输入锁是按对象记的：不清游戏和别的组件加的锁，只还自己加的。
/// </summary>
internal sealed class ArenaIntroInput : FsmStateAction
{
    /// <summary>正拿着输入锁的动作（放弃战斗、清场地时一起还，见 ReleaseAll）。</summary>
    private static readonly HashSet<ArenaIntroInput> held = new();

    /// <summary>场次号：每次清场地加一。打补丁时记下当时的号，过了这一场的动作不再加锁。</summary>
    private static int generation;

    private readonly int fight = generation;
    private HeroController? hero;

    public override void OnEnter()
    {
        // 转场期间旧场景的 FSM 还能再走一步，只在当前战场接管输入。
        if (fight == generation && HeroController.SilentInstance is HeroController current && current != null)
        {
            hero = current;
            hero.AddInputBlocker(this);
            held.Add(this);
            KnightCompat.HoldInput(true);
        }
        // 由原来的动画动作决定何时发 FINISHED，输入锁随状态一起释放。
        Finish();
    }

    public override void OnExit()
    {
        bool mine = held.Remove(this);
        if (hero != null)
        {
            hero.RemoveInputBlocker(this);
            if (mine && held.Count == 0 && hero.acceptingInput)
            {
                KnightCompat.HoldInput(false);
            }
        }
        hero = null;
    }

    /// <summary>清场地（Arena.Clear）：还掉所有还拿着的输入锁，这一场的动作作废。</summary>
    internal static void ReleaseAll()
    {
        // 放弃战斗时可能先清理场地，之后旧状态才收到 OnExit。
        generation++;
        foreach (var action in held.ToArray())
        {
            action.OnExit();
        }
        ArenaIntroInvincible.ReleaseAll();
    }
}

/// <summary>
/// [Godhome] Boss 开场战吼 / 演出期间保持无敌（bosses.json 的 arena.patch，type = holdInvincible）：
/// 插在指定状态动作列表末尾，防止状态自身（例如加蒙德 Setup 2）过早取消无敌导致战吼期间被偷刀或被提前放置的工具打伤。
/// 离开所有标注状态或清场地时恢复 IsInvincible = false。
/// </summary>
internal sealed class ArenaIntroInvincible : FsmStateAction
{
    private static readonly Dictionary<HealthManager, int> counts = new();
    private static readonly HashSet<ArenaIntroInvincible> held = new();
    private static int generation;

    private readonly int fight = generation;
    private HealthManager? target;

    public override void OnEnter()
    {
        if (fight == generation && Fsm?.GameObject != null)
        {
            HealthManager? hm = Fsm.GameObject.GetComponent<HealthManager>();
            if (hm != null)
            {
                target = hm;
                counts.TryGetValue(hm, out int c);
                counts[hm] = c + 1;
                hm.IsInvincible = true;
                held.Add(this);
            }
        }
        Finish();
    }

    public override void OnExit()
    {
        if (target != null)
        {
            if (counts.TryGetValue(target, out int c))
            {
                if (c <= 1)
                {
                    counts.Remove(target);
                    target.IsInvincible = false;
                }
                else
                {
                    counts[target] = c - 1;
                }
            }
            target = null;
        }
        held.Remove(this);
    }

    internal static void ReleaseAll()
    {
        generation++;
        foreach (var action in held.ToArray())
        {
            action.OnExit();
        }
        counts.Clear();
    }
}
