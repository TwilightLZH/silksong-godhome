using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Godhome;

internal static partial class KnightCompat
{
    private static AccessTools.FieldRef<object, bool> superDashing = null!, superOnWall = null!, exitedDash = null!;

    private static bool dashReady;

    private static void PatchDashTransition(Harmony harmony, Type hero)
    {
        superDashing = AccessTools.FieldRefAccess<object, bool>(Field(heroStates.FieldType, "superDashing"));
        superOnWall = AccessTools.FieldRefAccess<object, bool>(Field(heroStates.FieldType, "superDashOnWall"));
        exitedDash = AccessTools.FieldRefAccess<object, bool>(Field(hero, "exitedSuperDashing"));
        MethodInfo leave = Method(hero, "LeaveScene", 1), enter = Method(hero, "EnterScene", 2), dream = Method(hero, "EnterSceneDreamGate", 0);
        var stop = new HarmonyMethod(typeof(KnightCompat), nameof(StopRoomDash)) { priority = Priority.First };
        // 直接改道、梦门没有走普通门的完整离场流程。KIS 也可能刚在 EnterScene 的前缀里
        // 写入 SetSuperDashExit。必须赶在小骑士进场协程读取标记之前处理。
        harmony.Patch(leave, prefix: stop);
        harmony.Patch(enter, prefix: stop);
        harmony.Patch(dream, prefix: stop);
        dashReady = true;
    }

    internal static void StopRoomDash()
    {
        if (!dashReady || !InGodhome || quitting || ActiveHero is not { } knight)
        {
            return;
        }
        object state = heroStates.GetValue(knight);
        bool resume = exitedDash(knight);
        exitedDash(knight) = false;
        PlayMakerFSM? dash = PlayMakerFSM.FindFsmOnGameObject(knight.gameObject, "Superdash");
        bool running = dash != null && dash.ActiveStateName is not (null or "" or "Init" or "Inactive" or "Cancel");
        if (!running && !superDashing(state) && !superOnWall(state) && !resume)
        {
            return;
        }
        // Cancel 负责收尾迹、关伤害框和停声音，但不归还控制。仅让实际持有操作的超冲
        // 再执行原生 Regain Control。之后由 LeaveScene/EnterScene 自己接管移动和输入。
        bool release = (running || superDashing(state) || superOnWall(state)) && relinquished(knight)
            && !dead(state) && !hazardDeath(state) && !hazardRespawning(state);
        if (dash != null && dash.isActiveAndEnabled)
        {
            dash.SendEvent("FSM CANCEL");
            if (release && dash.Fsm.GetState("Regain Control") != null)
            {
                dash.SetState("Regain Control");
            }
        }
        superDashing(state) = false;
        superOnWall(state) = false;
        if (heroBody.GetValue(knight) is Rigidbody2D body && body != null && !dead(state))
        {
            body.linearVelocityX = 0f;
        }
        GodhomePlugin.Log.LogInfo($"[Godhome] 超冲止于本房间 / stopped room superdash: {GameManager.instance.GetSceneNameString()}");
    }
}
