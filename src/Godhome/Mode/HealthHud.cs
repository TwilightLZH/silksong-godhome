using System;
using System.Linq;
using UnityEngine;

namespace Godhome;

/// <summary>只在神居里补上血量变化时漏掉的显示事件，不广播回血、换装或刷新蓝血。</summary>
internal sealed class HealthHud
{
    private int blueFrames;
    private bool regenChecked;
    private int wireLimit;
    private int wireWait;
    private (int Hp, int Max, bool EnoughSilk)? eggChecked;

    internal void EquipmentChanged()
    {
        wireLimit = 0;
        wireWait = 0;
        eggChecked = null;
    }

    // 面具收起时会发 HEALTH INACTIVE，荆棘环却只在初次显示时接这个事件。
    // 让超出上限的格子走原版 Deactivate → Health Inert，受击也不再闪。
    // 解开束缚时由父格的 HEALTH ACTIVE 按当时的配装重新激活。
    internal static bool HideBoundWire(Transform health, int max)
    {
        bool settled = true;
        foreach (Transform mask in health)
        {
            if (mask.GetComponent<BlueHealth>() != null || mask.Find("Barbed Wire") is not { } wire
                || !wire.gameObject.activeInHierarchy || wire.GetComponent<PlayMakerFSM>() is not { } fsm)
            {
                continue;
            }
            // 显示 FSM 待机时会停用，不能用 FindFsmOnGameObject。
            var display = mask.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "health_display");
            if (display?.FsmVariables.FindFsmInt("Health Number") is not { } number || number.Value <= max)
            {
                continue;
            }
            if (fsm.ActiveStateName is "Health Active?" or "Wait For HUD" or "Health Active Wait" or "Disappear")
            {
                settled = false;
            }
            else if (fsm.ActiveStateName is ("Active" or "Impact" or "Appear" or "Inert") && fsm.Fsm.GetState("Deactivate") != null)
            {
                fsm.enabled = true;
                fsm.SetState("Deactivate");
            }
        }
        return settled;
    }

    internal void Check(GameManager gm)
    {
        PlayerData pd = gm.playerData;
        GameCameras gc = GameCameras.SilentInstance;
        if (pd == null || pd.health <= 0 || gm.IsInSceneTransition || gc == null || !gc.IsHudVisible
            || gc.hudCanvasSlideOut == null || !gc.hudCanvasSlideOut.gameObject.activeInHierarchy || KnightCompat.Active)
        {
            blueFrames = 0;
            regenChecked = false;
            EquipmentChanged();
            return;
        }

        try
        {
            CheckMasks(pd, gm, gc.hudCanvasSlideOut.transform);
            CheckEggStatus(pd);
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 血量显示刷新失败 / Health HUD refresh failed: {e.Message}");
        }
    }

    private void CheckMasks(PlayerData pd, GameManager gm, Transform canvas)
    {
        // 进门时 HUD 可能还没创建，换场或切回大黄蜂后等它重新显示再检查。
        int max = pd.CurrentMaxHealth;
        if (!Bindings.HasFor(pd, Binding.Mask))
        {
            wireLimit = 0;
            wireWait = 0;
        }
        else if (wireWait > 0)
        {
            wireWait--;
        }
        else if (max != wireLimit && canvas.Find("Health") is { } health)
        {
            // 原版 Health Active? 有一秒等待，过渡时稍后再检查，不逐帧扫面具。
            if (HideBoundWire(health, max))
            {
                wireLimit = max;
            }
            else
            {
                wireWait = 15;
            }
        }

        // 变身标志早于蓝血结算。等队列清空，再给原版 HEALTH UPDATE → Pause → Break? 留一帧。
        HeroController hero = HeroController.SilentInstance;
        if (gm.QueuedBlueHealth != 0 || hero == null || !hero.IsInLifebloodState)
        {
            blueFrames = 0;
            regenChecked = false;
            return;
        }
        if (pd.healthBlue == 0 && !regenChecked && canvas.Find("Health") is { } root)
        {
            // 变身已结算，只唤醒漏了事件的回血 FSM。不能重置已经开始的回血计时。
            regenChecked = true;
            var regen = root.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Hive Health Regen");
            if (regen != null && regen.ActiveStateName == "Inert")
            {
                regen.SendEvent("CHARM INDICATOR CHECK");
            }
        }
        if (BlueHealth.ActiveCount <= pd.healthBlue)
        {
            blueFrames = 0;
        }
        else if (blueFrames < 3 && ++blueFrames == 3 && !ClearSpentMasks(canvas.Find("Health"), pd.healthBlue))
        {
            blueFrames = 0;
        }
    }

    private void CheckEggStatus(PlayerData pd)
    {
        // 只在血量或丝的门槛变化时检查。和原版 Activate? 一致，只丢蓝血时仍算满血。
        var status = (Hp: pd.health, Max: pd.CurrentMaxHealth, EnoughSilk: pd.silk >= 3);
        if (eggChecked == status || SilkSpool.Instance == null)
        {
            return;
        }
        eggChecked = status;
        if (status.Hp >= status.Max && status.EnoughSilk)
        {
            return;
        }
        ToolItem egg = GlobalSettings.Gameplay.FleaCharmTool;
        if (egg != null && egg.IsEquippedHud && !CheckEgg(SilkSpool.Instance))
        {
            eggChecked = null;
        }
    }

    private static bool ClearSpentMasks(Transform? health, int blue)
    {
        if (health == null)
        {
            return false;
        }
        bool settled = true;
        foreach (Transform mask in health)
        {
            // 变蓝的普通面具没有 BlueHealth。只收掉漏过刷新、还在出现或待机的临时格。
            if (!mask.gameObject.activeInHierarchy || mask.GetComponent<BlueHealth>() == null)
            {
                continue;
            }
            PlayMakerFSM? display = mask.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "blue_health_display");
            if (display?.ActiveStateName is "Starting Idle?" or "Idle Enter")
            {
                settled = false;
            }
            if (display == null || display.ActiveStateName is not ("Appear" or "Idle" or "Frosted Antic Idle"))
            {
                continue;
            }
            // 额外蓝血从 0 编号。如果变身后又拿了蓝血，保留有效格和读不到编号的格。
            if (blue > 0 && (display.FsmVariables.FindFsmInt("Health Number")?.Value ?? -1) < blue)
            {
                continue;
            }
            // 只唤醒这一格，走原版 Health Reset → Destroy Self，由 BlueHealth.OnDisable 回收计数。
            mask.GetComponents<EventRegister>().FirstOrDefault(r => r.SubscribedEvent == "HERO HEALED FULL")?.ReceiveEvent();
        }
        return settled;
    }

    private static bool CheckEgg(SilkSpool spool)
    {
        Transform? egg = spool.transform.Find("Thread Spool/Parent/Tool Flea Egg HUD");
        PlayMakerFSM? fsm = egg != null ? egg.GetComponent<PlayMakerFSM>() : null;
        if (fsm == null || fsm.FsmName != "Animation" || !fsm.gameObject.activeInHierarchy)
        {
            return true;
        }
        switch (fsm.ActiveStateName)
        {
            case "Idle Active":
                // 待机时 FSM 会停用自己。由它自己的监听器唤醒并重查血量和丝。
                fsm.GetComponents<EventRegister>().FirstOrDefault(r => r.SubscribedEvent == "HEALTH UPDATE")?.ReceiveEvent();
                return fsm.ActiveStateName == "Idle Active"; // 已进入判定时，等它结束再核对动画。
            case "Idle Inactive":
                // 换装刷新可直接经 Activate? 退到未激活，跳过 Deactivate，动画却仍在发光。
                Animator animator = fsm.GetComponent<Animator>();
                if (animator != null && animator.isActiveAndEnabled)
                {
                    AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);
                    if (state.IsName("Base Layer.Active") || state.IsName("Base Layer.Activate"))
                    {
                        animator.Play("Deactivate", 0, 0f);
                    }
                }
                break;
            case "Activate?":
            case "Deactivate?":
            case "Activate":
            case "Appear":
                return false; // 让原版先完成判定，下帧再看。
        }
        return true;
    }
}
