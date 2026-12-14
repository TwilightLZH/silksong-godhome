using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

namespace Godhome;

/// <summary>
/// [Godhome] 前作神居场景的音频（玩家反馈：神居一进来没声音、声音时有时无；探针实测大厅输出 -50 ~ -100 dBFS，战斗场地 -10 ~ -20）。
/// 前作场景的场景管理器挂的音频快照（音乐、环境、环境效果、角色、阴影）属于前作的混音器（跟前作场景一起读进来的那一份），
/// 丝之歌套用它们只动了前作的混音器，丝之歌自己的混音器没人管（反编译 CustomSceneManager.Start、AudioManager）：
/// - 角色：换场景时丝之歌把自己的角色混音器切到“暂停”（静音），由场景管理器的角色快照、或者 GameManager 的默认恢复切回来；
///   场景管理器挂了角色快照，默认恢复就让给它（AudioManager.CustomSceneManagerSnapshotReady），它切的却是前作那一份，
///   于是在前作神居里大黄蜂、敌人、机关的声音一直是静音。
/// - 音乐：丝之歌的音乐混音器停在上一个场景的快照（织巢、不少战斗场景是 Silent），前作场景的音乐放出来也听不见；
///   AudioManager 记的当前音乐快照也成了前作的，之后丝之歌场景混合音乐标记时拿它去混丝之歌的混音器。
/// - 环境音：前作的环境音（AtmosCue）结构不同，不套用（Hk1SceneManagerAwakePatch），上一个场景（织巢、熔岩场地……）的环境音一直接着放。
/// 这里在场景管理器 Awake（Start 套用之前）把这些快照换成丝之歌混音器里同名的快照；没有同名的就不套（角色的交给 GameManager 默认恢复）。
/// 前作的快照照样切到前作混音器上（前作场景自己的声源还走前作混音器，原来 Start 里就是这么切的）。上一个场景留下的环境音停掉。
/// 只在前作神居的场景里改（Hk1SceneManagerAwakePatch 判过）。
///
/// 0.21.2：前作的声音太响（你的反馈：进神居以后切换 Boss 的“叮”之类特别大，原版游戏的声音正常）。前作场景读进来一整套前作的混音器
/// （Actors → EnviroEffects → Sound Options → DamageEffects → Master，探针实测 Actors#282156 那一套），前作的声源（雕像、拉杆、门……）
/// 都走它，最后从前作自己的 Master 出去；丝之歌的音量设置（MenuAudioSlider 改主混音器的 MasterVolume、SFXVolume 等）只改丝之歌那一套，
/// 所以把音量调低以后前作的声音还是满音量。RouteIntoOurs 把前作的每个混音器改接到丝之歌同名混音器的输出组上
/// （前作 Actors → 丝之歌 EnviroEffects/Actors，和丝之歌自己的 Actors 一样）：前作的声音在自己的混音器里混完，再走丝之歌的整条链，
/// 音量设置、环境效果都和丝之歌自己的声音一样。
/// </summary>
internal static class Hk1Audio
{
    private static readonly AccessTools.FieldRef<CustomSceneManager, AudioMixerSnapshot> MusicSnapshot =
        AccessTools.FieldRefAccess<CustomSceneManager, AudioMixerSnapshot>("musicSnapshot");

    private static readonly AccessTools.FieldRef<CustomSceneManager, MusicCue> SceneMusicCue =
        AccessTools.FieldRefAccess<CustomSceneManager, MusicCue>("musicCue");

    private static readonly AccessTools.FieldRef<AudioManager, AudioMixer> MusicMixer =
        AccessTools.FieldRefAccess<AudioManager, AudioMixer>("musicMixer");

    private static readonly AccessTools.FieldRef<AudioManager, AudioMixer> AtmosMixer =
        AccessTools.FieldRefAccess<AudioManager, AudioMixer>("atmosMixer");

    /// <summary>丝之歌自己的环境效果混音器（AudioManager、GameManager 上没有它的引用，丝之歌场景的场景管理器 Awake 时记下）。</summary>
    private static AudioMixer? ourEnviro;

    /// <summary>丝之歌场景的场景管理器 Awake：记下丝之歌的环境效果混音器（只读）。</summary>
    internal static void NoteOurs(CustomSceneManager sm)
    {
        AudioMixerSnapshot? s = sm.enviroSnapshot;
        if (s != null && s.audioMixer != null)
        {
            ourEnviro = s.audioMixer;
        }
    }

    /// <summary>前作场景的场景管理器 Awake：换快照、停掉上一个场景的环境音。返回一行说明（记日志）。</summary>
    internal static string Adopt(CustomSceneManager sm)
    {
        GameManager gm = GameManager.instance;
        AudioManager? am = gm != null ? gm.AudioManager : null;
        AudioMixer? music = am != null ? MusicMixer(am) : null;
        AudioMixer? atmos = am != null ? AtmosMixer(am) : null;
        AudioMixer? actors = gm != null && gm.actorSnapshotUnpaused != null ? gm.actorSnapshotUnpaused.audioMixer : null;
        var notes = new List<string>();
        // 前作场景管理器挂的快照属于前作的混音器：换掉之前记下来，后面只改接从这些（和前作场景里的声源）出发找得到的混音器（Codex 审查）。
        AudioMixer?[] hk1Seeds = { MusicSnapshot(sm)?.audioMixer, sm.atmosSnapshot?.audioMixer, sm.enviroSnapshot?.audioMixer, sm.actorSnapshot?.audioMixer, sm.shadeSnapshot?.audioMixer };

        AudioMixerSnapshot? Swap(AudioMixerSnapshot? hk1, AudioMixer? ours, string role, string? fallbackName = null)
        {
            if (hk1 == null)
            {
                return null;
            }
            if (ours != null && hk1.audioMixer == ours)
            {
                return hk1;
            }
            AudioMixerSnapshot? s = null;
            if (ours != null)
            {
                try
                {
                    s = ours.FindSnapshot(hk1.name);
                    if (s == null && !string.IsNullOrEmpty(fallbackName))
                    {
                        s = ours.FindSnapshot(fallbackName);
                    }
                }
                catch (Exception)
                {
                    s = null;
                }
            }
            try
            {
                hk1.TransitionTo(0f);
            }
            catch (Exception e)
            {
                notes.Add($"{role} 前作快照切换出错 / hk1 snapshot failed: {e.Message}");
            }
            notes.Add($"{role} {hk1.name} → {(s != null ? $"{s.name}@{ours!.name}" : "-")}");
            return s;
        }

        MusicSnapshot(sm) = Swap(MusicSnapshot(sm), music, "音乐 / music", "Normal")!;
        sm.atmosSnapshot = Swap(sm.atmosSnapshot, atmos, "环境 / atmos")!;
        AudioMixerSnapshot? hk1Enviro = sm.enviroSnapshot;
        sm.enviroSnapshot = Swap(hk1Enviro, ourEnviro != null ? ourEnviro : OtherMixer(hk1Enviro), "环境效果 / enviro")!;
        sm.actorSnapshot = Swap(sm.actorSnapshot, actors, "角色 / actor")!;
        sm.shadeSnapshot = Swap(sm.shadeSnapshot, null, "阴影 / shade")!;

        // 前作的音乐配置（MusicCue）和丝之歌的字段一样，照常交给 AudioManager 放（丝之歌的音乐声源、丝之歌的音乐混音器）。
        // 只是“替代版本”结构不同（前作按 PlayerData 的布尔名选，丝之歌按 PlayerDataTest）：读进来的条件不可信，清掉。
        MusicCue? cue = SceneMusicCue(sm);
        if (cue != null)
        {
            Traverse alts = Traverse.Create(cue).Field("alternatives");
            if (alts.GetValue() is Array a && a.Length > 0)
            {
                alts.SetValue(Array.CreateInstance(a.GetType().GetElementType()!, 0));
                notes.Add($"音乐替代版本清掉 / music alternatives cleared ({a.Length})");
            }
            notes.Add($"音乐 / music cue {cue.name}（{Clips(cue)}）");
        }
        else
        {
            notes.Add("没有音乐配置 / no music cue");
        }

        if (am != null && am.CurrentAtmosCue != null)
        {
            string was = am.CurrentAtmosCue.name;
            am.StopAndClearAtmos();
            notes.Add($"停掉上一个场景的环境音 / stopped the leftover atmos {was}");
        }
        notes.Add(RouteIntoOurs(sm.gameObject.scene, hk1Seeds, actors, music, atmos));
        return string.Join("，", notes);
    }

    /// <summary>丝之歌自己的混音器（第一次改接之前记下，之后不再重算：改接过的前作混音器也输出到丝之歌那一套，不能拿来判断）。</summary>
    private static HashSet<AudioMixer>? ourMixers;

    /// <summary>丝之歌的混音器：从角色、音乐、环境、环境效果几个混音器顺着输出往下走到 Master，再把输出到这些里面的（UI 之类）也算上。</summary>
    private static HashSet<AudioMixer> CollectOurs(IEnumerable<AudioMixer?> seeds, AudioMixer[] all)
    {
        var set = new HashSet<AudioMixer>();
        foreach (AudioMixer? s in seeds)
        {
            AudioMixer? m = s;
            for (int guard = 0; m != null && guard < 32 && set.Add(m); guard++)
            {
                m = m.outputAudioMixerGroup != null ? m.outputAudioMixerGroup.audioMixer : null;
            }
        }
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (AudioMixer m in all)
            {
                if (m != null && !set.Contains(m) && m.outputAudioMixerGroup != null && set.Contains(m.outputAudioMixerGroup.audioMixer))
                {
                    set.Add(m);
                    grew = true;
                }
            }
        }
        return set;
    }

    /// <summary>这个混音器顺着输出最后到的是不是丝之歌那一套（是的话它的声音受丝之歌的音量设置管）。</summary>
    internal static bool EndsInOurs(AudioMixer? m)
    {
        if (ourMixers == null)
        {
            return false;
        }
        for (int guard = 0; m != null && guard < 32; guard++)
        {
            if (ourMixers.Contains(m))
            {
                return true;
            }
            m = m.outputAudioMixerGroup != null ? m.outputAudioMixerGroup.audioMixer : null;
        }
        return false;
    }

    /// <summary>
    /// 把前作的混音器改接到丝之歌同名混音器的输出组上（见类注释）。只改“前作的”：从前作场景管理器的快照、前作场景里声源的混音器出发，
    /// 顺着输出往下走、还没到丝之歌那一套的那些（别的模组同名的混音器碰不到，Codex 审查）。丝之歌没有同名的（前作独有的 ShadeMixer 之类，
    /// 它的输出那一级会被改接）、丝之歌同名的没有输出（Master）不改。前作场景里没有混音组的声源（直接出声，同样不受音量设置管）
    /// 接到丝之歌 Actors 混音器的 Actors 组。返回一行说明。
    /// </summary>
    private static string RouteIntoOurs(Scene scene, AudioMixer?[] seeds, AudioMixer? actors, AudioMixer? music, AudioMixer? atmos)
    {
        try
        {
            if (ourMixers == null)
            {
                if (actors == null || music == null)
                {
                    return "前作混音器没改接（丝之歌的混音器还没认出来）/ hk1 mixers not routed (ours unknown)";
                }
                ourMixers = CollectOurs(new[] { actors, music, atmos, ourEnviro }, Resources.FindObjectsOfTypeAll<AudioMixer>());
            }
            AudioSource[] sources = Resources.FindObjectsOfTypeAll<AudioSource>().Where(a => a != null && a.gameObject.scene == scene).ToArray();
            // 前作的混音器：从种子顺着输出走，走到丝之歌那一套为止。
            var hk1 = new HashSet<AudioMixer>();
            foreach (AudioMixer? s in seeds.Concat(sources.Select(a => a.outputAudioMixerGroup != null ? a.outputAudioMixerGroup.audioMixer : null)))
            {
                AudioMixer? m = s;
                for (int guard = 0; m != null && guard < 32 && !ourMixers.Contains(m) && hk1.Add(m); guard++)
                {
                    m = m.outputAudioMixerGroup != null ? m.outputAudioMixerGroup.audioMixer : null;
                }
            }
            var twins = new Dictionary<string, AudioMixer>();
            foreach (AudioMixer m in ourMixers)
            {
                if (m != null && !twins.ContainsKey(m.name))
                {
                    twins[m.name] = m;
                }
            }
            bool keepForTest = GodhomeConfig.DebugMode.Value;
            if (keepForTest)
            {
                foreach (AudioMixer dead in routes.Keys.Where(k => k == null).ToList())
                {
                    routes.Remove(dead);
                }
            }
            var routed = new List<string>();
            foreach (AudioMixer m in hk1)
            {
                // 每个前作混音器都接到它在丝之歌里的同名混音器去的地方（不看它现在是不是已经间接通到丝之歌：
                // 前作 Sound Options 先改接以后，前作 EnviroEffects 也“通到”丝之歌了，但会绕过丝之歌 Sound Options 的音效音量这一级）。
                if (!twins.TryGetValue(m.name, out AudioMixer twin) || twin.outputAudioMixerGroup == null || m.outputAudioMixerGroup == twin.outputAudioMixerGroup)
                {
                    continue;
                }
                if (keepForTest)
                {
                    routes[m] = (routes.TryGetValue(m, out var r) ? r.Original : m.outputAudioMixerGroup, twin.outputAudioMixerGroup);
                }
                m.outputAudioMixerGroup = twin.outputAudioMixerGroup;
                routed.Add($"{m.name} → {twin.outputAudioMixerGroup.name}@{twin.outputAudioMixerGroup.audioMixer.name}");
            }
            // 没有混音组的声源：接到丝之歌 Actors 混音器的 Actors 组（和前作 Actors 改接后去的地方一样走丝之歌的整条链）。
            int bare = 0;
            AudioMixerGroup? actorsGroup = actors != null ? actors.FindMatchingGroups("Actors").FirstOrDefault(g => g != null && g.name == "Actors") : null;
            if (actorsGroup != null)
            {
                foreach (AudioSource a in sources)
                {
                    if (a.outputAudioMixerGroup == null && a.GetComponent<AudioPreloader>() == null)
                    {
                        a.outputAudioMixerGroup = actorsGroup;
                        bare++;
                    }
                }
            }
            string note = routed.Count > 0
                ? $"前作混音器改接到丝之歌那一套（音量设置管得到）/ hk1 mixers routed into ours: {string.Join("、", routed)}"
                : "前作混音器都已经接在丝之歌那一套上 / hk1 mixers already routed";
            return bare > 0 ? $"{note}；没有混音组的声源接到 Actors / sources without a group routed: {bare}" : note;
        }
        catch (Exception e)
        {
            return "前作混音器改接出错 / hk1 mixer routing failed: " + e.Message;
        }
    }

    /// <summary>改接过的前作混音器：原来输出到哪、现在接到哪（只在调试模式下记，巡视对照实测用）。</summary>
    private static readonly Dictionary<AudioMixer, (AudioMixerGroup? Original, AudioMixerGroup Ours)> routes = new();

    /// <summary>只给巡视用：临时撤掉 / 恢复改接（撤掉就是修之前的样子）。返回改了几个。</summary>
    internal static int SetRoutingForTest(bool routed)
    {
        int n = 0;
        foreach (var kv in routes)
        {
            if (kv.Key == null)
            {
                continue;
            }
            kv.Key.outputAudioMixerGroup = routed ? kv.Value.Ours : kv.Value.Original!;
            n++;
        }
        return n;
    }

    /// <summary>丝之歌的主混音器（音量设置的 MasterVolume 在它上面；巡视实测用）。还没认出来返回 null。</summary>
    internal static AudioMixer? OurMaster => ourMixers?.FirstOrDefault(m => m != null && m.outputAudioMixerGroup == null);

    /// <summary>场景里不受丝之歌音量设置管的声源（输出到的混音器最后不到丝之歌那一套），按混音器数个数。空 = 都管得到（巡视核对用）。</summary>
    internal static string LooseSources(Scene scene)
    {
        if (ourMixers == null)
        {
            return "丝之歌的混音器还没认出来 / ours unknown";
        }
        // 没有混音组的声源直接出声，也不受音量设置管（Codex 审查）：单独算，并列出是哪几个（物体路径、声音、在不在放）。
        static string Where(AudioSource a)
        {
            var names = new List<string>();
            for (Transform? t = a.transform; t != null && names.Count < 6; t = t.parent)
            {
                names.Insert(0, t.name);
            }
            return $"{string.Join("/", names)}（{(a.clip != null ? a.clip.name : "-")}，{(a.isPlaying ? "在放 / playing" : "没放")}）";
        }
        // 丝之歌自己的 AudioPreloader（预加载音乐时建在当前场景里，声源只用来 LoadAudioData，不放）不算。
        return string.Join("、", Resources.FindObjectsOfTypeAll<AudioSource>()
            .Where(a => a != null && a.gameObject.scene == scene && a.GetComponent<AudioPreloader>() == null
                && (a.outputAudioMixerGroup == null || !EndsInOurs(a.outputAudioMixerGroup.audioMixer)))
            .GroupBy(a => a.outputAudioMixerGroup == null ? "没有混音组 / no group" : $"{a.outputAudioMixerGroup.audioMixer.name}#{a.outputAudioMixerGroup.audioMixer.GetInstanceID()}/{a.outputAudioMixerGroup.name}")
            .Select(g => g.First().outputAudioMixerGroup == null
                ? $"{g.Key} ×{g.Count()} [{string.Join("；", g.Take(5).Select(Where))}]"
                : $"{g.Key} ×{g.Count()}"));
    }

    /// <summary>附加试验加载（非本次切场景目的地）：清空前作场景管理器上的所有音频快照与 MusicCue，防止 Start 污染全局 AudioManager。</summary>
    internal static void SuppressForAdditive(CustomSceneManager sm)
    {
        MusicSnapshot(sm) = null!;
        SceneMusicCue(sm) = null!;
        sm.atmosSnapshot = null!;
        sm.enviroSnapshot = null!;
        sm.actorSnapshot = null!;
        sm.shadeSnapshot = null!;
    }

    /// <summary>和前作那份同名、但不是它的混音器（丝之歌自己的；找不到返回 null）。</summary>
    private static AudioMixer? OtherMixer(AudioMixerSnapshot? hk1)
    {
        if (hk1 == null || hk1.audioMixer == null)
        {
            return null;
        }
        AudioMixer theirs = hk1.audioMixer;
        return Resources.FindObjectsOfTypeAll<AudioMixer>().FirstOrDefault(m => m != null && m != theirs && m.name == theirs.name);
    }

    private static string Clips(MusicCue cue)
    {
        try
        {
            var names = new List<string>();
            foreach (MusicChannels ch in Enum.GetValues(typeof(MusicChannels)))
            {
                MusicCue.MusicChannelInfo? info = cue.GetChannelInfo(ch);
                if (info != null && info.IsEnabled)
                {
                    names.Add($"{ch} {info.Clip.name}");
                }
            }
            return names.Count > 0 ? string.Join(", ", names) : "没有音轨 / no clips";
        }
        catch (Exception e)
        {
            return "读不了音轨 / clips unreadable: " + e.Message;
        }
    }
}
