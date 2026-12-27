using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

namespace Godhome;

/// <summary>
/// [Godhome] 神居战场里绕过音量滑块的声源（0.23.1）。丝之歌自己的战斗场景里，有的声源直接接在主混音器上，原版游戏里也只有主音量管得到：
/// 例如 Coral_29 的 Audio Tension（音乐 Tension Two，Music@Master），音乐拉到 0 照样响，实测最响 -18.7 dBFS。
/// 进战场时（场景刚加载）把它们接到对应滑块的入口：音乐接音乐，界面接界面，别的接音效。实测换组前后同一个声音响度差不到 0.3 dB。
/// 只改战场场景里的、只改直接接在主混音器上的；没有混音组的声源（战斗门之类）实测从没响过，不动（Codex 审查：那里面可能有别的模组的）。
/// </summary>
internal static class FightAudio
{
    internal static void Route(Scene scene)
    {
        try
        {
            GameManager gm = GameManager.UnsafeInstance;
            if (gm == null || !Hk1Audio.Refresh(gm))
            {
                return;
            }
            var moved = new List<string>();
            foreach (AudioSource a in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AudioSource>(true)))
            {
                AudioMixerGroup? from = a.outputAudioMixerGroup;
                AudioMixerGroup? to = Hk1Audio.SliderFor(from);
                if (to == null)
                {
                    continue;
                }
                a.outputAudioMixerGroup = to;
                moved.Add($"{a.name}（{from!.name}@{from.audioMixer.name} → {to.name}@{to.audioMixer.name}）");
            }
            if (moved.Count > 0)
            {
                GodhomePlugin.Log.LogInfo($"[Godhome] 场地的声音接到音量滑块 / arena sounds moved under the volume sliders（{scene.name}）：{string.Join("，", moved)}");
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 场地的声音接音量滑块出错 / moving arena sounds under the sliders failed: {e.Message}");
        }
    }

    /// <summary>
    /// 开战前的紧张音乐（Audio Boss Tension、Audio Loop Tension、Tension Range）在神居里不放（issue #29：赛斯、恐怖之爪整场都垫着它；实测还有格洛）。
    /// 原版里玩家走进它的范围就响，开战时 Boss 发一个事件（TENSION END、BATTLE START 等）让它停；人没走进范围之前，多数场地的这张 FSM 不认这个事件。
    /// 神居把人直接放在开战的位置：事件先到，它不理会，之后人在范围里（赛斯）或者走进去（恐怖之爪）它才响，就没有东西再让它停了。
    /// 只静音、不动 FSM：它自己的流程照走。只认名字带 Tension、靠触发区响的声源；由 Boss 自己放、停的（机枢舞者、伏特维姆）不动。
    /// </summary>
    internal static void MuteTension(Scene scene)
    {
        try
        {
            var muted = new List<string>();
            foreach (AudioSource a in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AudioSource>(true)))
            {
                if (a.name.IndexOf("Tension", StringComparison.Ordinal) < 0 || a.GetComponent<PlayMakerFSM>() == null
                    || !a.GetComponents<Collider2D>().Any(c => c.isTrigger))
                {
                    continue;
                }
                a.mute = true;
                muted.Add(SceneTools.Describe(a.gameObject));
            }
            if (muted.Count > 0)
            {
                GodhomePlugin.Log.LogInfo($"[Godhome] 开战前的紧张音乐不放 / pre-fight tension music muted（{scene.name}）：{string.Join("，", muted)}");
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 关掉开战前的紧张音乐出错 / muting the tension music failed: {e.Message}");
        }
    }
}