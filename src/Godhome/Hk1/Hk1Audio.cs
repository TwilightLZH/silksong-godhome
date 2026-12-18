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
///
/// 0.23.1：前作的界面声还是不受“音效”滑块管（玩家又报“神居的音量还是不受控制”；探针把音效、音乐压到 0 走了一遍，屋顶漏到 -23 dBFS）。
/// 两个原因：前作的 UI 混音器只被预制体引用（Audio Player UI，FSM 里现生成），从场景里的声源出发找不到它；它输出到前作的 DamageEffects，
/// 那一级照同名的接到了丝之歌的 Master，跳过了音效音量。丝之歌的三个音量参数各在一个混音器自己身上（Sound Options 的 SFXVolume、
/// Music Options 的 MusicVolume、UI 的 UIVolume），所以同名的混音器带着滑块时要接进它里面，不能接到它后面。现在：
/// - 前作的混音器除了顺着输出往下找，也把输出到它们里面的算上（UI 就是这样找到的），换场景也一直记着；
/// - 每个都要先经过一个带滑块的丝之歌混音器才到 Master（Target），前作的 DamageEffects、Master 接到音效那一级的入口。
/// - 丝之歌的混音器每次进前作场景都重新认（RefreshOurs）：回标题时游戏会放掉 _GameManager、_UIManager 这些再读一遍（QuitToMenu），
///   混音器可能整套换新。以前只认一次，回标题再进神居就拿着旧的去接，全都接不上（Codex 审查）。
/// 另外，暂停、开物品栏时两作都把角色混音器切到静音的快照（GameManager.SetPausedState），丝之歌只切自己那一个：前作房间的环境声在暂停时还响着。
/// 前作那一个也跟着切（OnPaused）。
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

    /// <summary>丝之歌自己的环境效果混音器：从角色混音器往下走能走到就用那个（EnviroOf），走不到才用这个（丝之歌场景的场景管理器 Awake 时记下）。</summary>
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
        AudioMixer? enviro = EnviroOf(actors);
        sm.enviroSnapshot = Swap(hk1Enviro, enviro != null ? enviro : ourEnviro != null ? ourEnviro : OtherMixer(hk1Enviro), "环境效果 / enviro")!;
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

    /// <summary>丝之歌自己的混音器（RefreshOurs 认，每次进前作场景都重新认）。</summary>
    private static HashSet<AudioMixer>? ourMixers;

    /// <summary>从丝之歌的角色混音器顺着输出往下找环境效果混音器（Actors → EnviroEffects）。这样拿到的一定是现在在用的那一套里的。</summary>
    private static AudioMixer? EnviroOf(AudioMixer? actors)
    {
        AudioMixer? m = actors;
        for (int guard = 0; m != null && guard < 32; guard++)
        {
            if (m.name == "EnviroEffects")
            {
                return m;
            }
            m = m.outputAudioMixerGroup != null ? m.outputAudioMixerGroup.audioMixer : null;
        }
        return null;
    }

    /// <summary>重新认一遍（没有前作场景时也能用，FightAudio）。游戏的管理器、混音器还没好返回 false。</summary>
    internal static bool Refresh(GameManager gm)
    {
        AudioManager? am = gm.AudioManager;
        AudioMixer? actors = gm.actorSnapshotUnpaused != null ? gm.actorSnapshotUnpaused.audioMixer : null;
        return am != null && actors != null && RefreshOurs(actors, MusicMixer(am), AtmosMixer(am));
    }

    /// <summary>
    /// 丝之歌的声源直接接在主混音器的组 g 上时（只有主音量管得到），该改接到哪个滑块的入口。别的都返回 null（不用动）：
    /// 过场的组（Cinematic）有自己的音量参数；没有混音组的、别的混音器的不归这里管。先 Refresh。
    /// </summary>
    internal static AudioMixerGroup? SliderFor(AudioMixerGroup? g)
    {
        if (g == null || g.audioMixer != OurMaster || g.name.IndexOf("Cinematic", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return null;
        }
        AudioMixer? to = g.name switch
        {
            "Music" => MusicOptions,
            "UI" => UiOptions,
            _ => SoundOptions,
        };
        return to != null ? Inlet(to) : null;
    }

    /// <summary>重新认丝之歌的混音器和带滑块的那几个。认不出来（游戏的管理器还没好）返回 false，原来认的不动。</summary>
    private static bool RefreshOurs(AudioMixer? actors, AudioMixer? music, AudioMixer? atmos)
    {
        if (actors == null || music == null)
        {
            return ourMixers != null;
        }
        hk1Mixers.RemoveWhere(m => m == null);
        ourMixers = CollectOurs(new[] { actors, music, atmos }, Resources.FindObjectsOfTypeAll<AudioMixer>());
        FindSliders(GameManager.instance);
        return true;
    }

    /// <summary>
    /// 丝之歌的混音器：从角色、音乐、环境几个混音器顺着输出往下走到 Master，再把输出到这些里面的（UI 之类）也算上。
    /// 认出来的前作混音器不算：改接过以后它们也输出到丝之歌那一套。
    /// </summary>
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
                if (m != null && !set.Contains(m) && !hk1Mixers.Contains(m) && m.outputAudioMixerGroup != null && set.Contains(m.outputAudioMixerGroup.audioMixer))
                {
                    set.Add(m);
                    grew = true;
                }
            }
        }
        return set;
    }

    private static readonly AccessTools.FieldRef<MenuAudioSlider, AudioMixer> SliderMixer =
        AccessTools.FieldRefAccess<MenuAudioSlider, AudioMixer>("masterMixer");

    private static readonly AccessTools.FieldRef<MenuAudioSlider, AudioMixer> SliderUiMixer =
        AccessTools.FieldRefAccess<MenuAudioSlider, AudioMixer>("uiMixer");

    /// <summary>丝之歌里音乐、音效两个滑块改的混音器（MenuAudioSlider：MusicVolume 在 Music Options，SFXVolume 在 Sound Options，UIVolume 在 UI）。和 ourMixers 一起认。</summary>
    private static readonly HashSet<AudioMixer> sliderMixers = new();

    /// <summary>其中音效音量（SFXVolume）、界面音量（UIVolume，也归音效滑块）、音乐音量（MusicVolume）那几个。巡视实测也用。</summary>
    internal static AudioMixer? SoundOptions { get; private set; }

    internal static AudioMixer? UiOptions { get; private set; }

    internal static AudioMixer? MusicOptions { get; private set; }

    // 只从丝之歌的音源、快照和设置界面取引用。一代还有一套完全同名的混音器。
    internal static AudioMixerGroup? TransitionOutput(bool acrossScenes)
    {
        GameManager gm = GameManager.UnsafeInstance;
        if (gm == null)
            return null;

        AudioSource prefab = GlobalSettings.Audio.Default2DAudioSourcePrefab;
        AudioMixerGroup? group = prefab != null ? prefab.outputAudioMixerGroup : null;
        AudioMixer? actors = gm.actorSnapshotPaused != null ? gm.actorSnapshotPaused.audioMixer : null;
        // 换场时 Actors 会被淡到 Off。跨场景的铃声从它的下一级进入，保留后面的音效、主音量。
        if (acrossScenes && actors != null && group != null && group.audioMixer == actors)
            group = actors.outputAudioMixerGroup;

        MenuAudioSlider? slider = gm.ui != null ? gm.ui.soundSlider : null;
        AudioMixer? sound = slider != null ? SliderMixer(slider) : null;
        if (sound == null && Refresh(gm))
            sound = SoundOptions;
        if (sound == null)
            return null;
        AudioMixerGroup? cursor = group;
        for (int i = 0; cursor != null && i < 32; i++)
        {
            if (cursor.audioMixer == sound)
                return group;
            cursor = cursor.audioMixer.outputAudioMixerGroup;
        }
        // 其他模组替换了默认音源，也不能绕过音效滑块直接输出。
        return sound.FindMatchingGroups("Master").FirstOrDefault(g => g != null && g.name == "Master");
    }

    /// <summary>认带滑块的混音器：读设置界面的滑块自己挂着的引用；读不到的按名字在丝之歌那一套里找。</summary>
    private static void FindSliders(GameManager gm)
    {
        UIManager? ui = gm.ui;
        AudioMixer? Pick(MenuAudioSlider? s, AccessTools.FieldRef<MenuAudioSlider, AudioMixer> field, string name)
        {
            AudioMixer? m = s != null ? field(s) : null;
            m = m != null && ourMixers!.Contains(m) ? m : ourMixers!.FirstOrDefault(x => x != null && x.name == name);
            if (m != null)
            {
                sliderMixers.Add(m);
            }
            return m;
        }
        sliderMixers.Clear();
        SoundOptions = Pick(ui != null ? ui.soundSlider : null, SliderMixer, "Sound Options");
        UiOptions = Pick(ui != null ? ui.soundSlider : null, SliderUiMixer, "UI");
        MusicOptions = Pick(ui != null ? ui.musicSlider : null, SliderMixer, "Music Options");
    }

    /// <summary>认出来的前作混音器。换场景也留着：UI 这样后来才读进来的，要靠它输出到哪个前作混音器认出来。</summary>
    private static readonly HashSet<AudioMixer> hk1Mixers = new();

    /// <summary>从这个混音组出去的声音经不经过丝之歌带音量滑块的混音器（音乐、音效、界面）。只到 Master 的不算：那样只有主音量管得到。</summary>
    internal static bool UnderSlider(AudioMixerGroup? g)
    {
        for (int guard = 0; g != null && guard < 32; guard++)
        {
            AudioMixer m = g.audioMixer;
            if (sliderMixers.Contains(m))
            {
                return true;
            }
            g = m.outputAudioMixerGroup;
        }
        return false;
    }

    /// <summary>接进这个丝之歌混音器的入口：丝之歌自己的混音器输出到它的哪个组就用哪个（Sound Options 的 Sound、Music Options 的 Music）；没有的用它的 Master 组（UI，丝之歌的界面声都在这个组）。</summary>
    private static AudioMixerGroup? Inlet(AudioMixer ours)
    {
        foreach (AudioMixer m in ourMixers!)
        {
            AudioMixerGroup? g = m != null ? m.outputAudioMixerGroup : null;
            if (g != null && g.audioMixer == ours)
            {
                return g;
            }
        }
        return ours.FindMatchingGroups("Master").FirstOrDefault(g => g != null && g.name == "Master");
    }

    /// <summary>
    /// 前作的这个混音器该接到哪（null = 不用动）：
    /// - 丝之歌同名的那个带滑块（Sound Options、Music Options、UI）：接进它里面；
    /// - 同名的不带滑块、它的输出后面经过滑块（Actors、EnviroEffects、Atmos、Music……）：接到它输出到的组；
    /// - 同名的已经在滑块后面（DamageEffects、Master）：接到音效那一级的入口；
    /// - 丝之歌没有同名的（前作独有的 ShadeMixer 之类）：有输出的不动（它输出到的前作混音器会改接），没有输出的接到音效那一级的入口。
    /// </summary>
    private static AudioMixerGroup? Target(AudioMixer m, Dictionary<string, AudioMixer> twins, AudioMixerGroup? soundInlet)
    {
        if (!twins.TryGetValue(m.name, out AudioMixer twin))
        {
            return m.outputAudioMixerGroup == null ? soundInlet : null;
        }
        if (sliderMixers.Contains(twin))
        {
            return Inlet(twin);
        }
        return UnderSlider(twin.outputAudioMixerGroup) ? twin.outputAudioMixerGroup : soundInlet;
    }

    /// <summary>
    /// 把前作的混音器改接到丝之歌那一套里（接到哪见 Target，为什么见类注释）。只改“前作的”：从前作场景管理器的快照所属的混音器出发，
    /// 顺着输出往下走、还没到丝之歌那一套的那些，加上输出到它们里面的。场景里声源的混音器不拿来当起点：别的模组也可能在前作场景里
    /// 放自己的声源，那一套不能动（Codex 审查）；前作自己的都和快照那几个连着。
    /// 前作场景里没有混音组的声源（直接出声，同样不受音量设置管）接到丝之歌 Actors 混音器的 Actors 组。返回一行说明。
    /// </summary>
    private static string RouteIntoOurs(Scene scene, AudioMixer?[] seeds, AudioMixer? actors, AudioMixer? music, AudioMixer? atmos)
    {
        try
        {
            if (!RefreshOurs(actors, music, atmos) || ourMixers == null)
            {
                return "前作混音器没改接（丝之歌的混音器还没认出来）/ hk1 mixers not routed (ours unknown)";
            }
            AudioSource[] sources = Resources.FindObjectsOfTypeAll<AudioSource>().Where(a => a != null && a.gameObject.scene == scene).ToArray();
            // 前作的混音器：从种子顺着输出走，走到丝之歌那一套为止；再把输出到它们里面的也算上（只被预制体引用的 UI）。
            foreach (AudioMixer? s in seeds)
            {
                AudioMixer? m = s;
                for (int guard = 0; m != null && guard < 32 && !ourMixers.Contains(m); guard++)
                {
                    hk1Mixers.Add(m);
                    m = m.outputAudioMixerGroup != null ? m.outputAudioMixerGroup.audioMixer : null;
                }
            }
            AudioMixer[] loaded = Resources.FindObjectsOfTypeAll<AudioMixer>();
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (AudioMixer m in loaded)
                {
                    if (m != null && !ourMixers.Contains(m) && m.outputAudioMixerGroup != null && hk1Mixers.Contains(m.outputAudioMixerGroup.audioMixer))
                    {
                        grew |= hk1Mixers.Add(m);
                    }
                }
            }
            // 同名的：先认滑块自己挂着的那几个，再按从游戏的管理器走到的顺序（别的模组接进来一个同名的也不会认错，Codex 审查）。
            var twins = new Dictionary<string, AudioMixer>();
            foreach (AudioMixer m in sliderMixers.Concat(ourMixers))
            {
                if (m != null && !twins.ContainsKey(m.name))
                {
                    twins[m.name] = m;
                }
            }
            AudioMixerGroup? soundInlet = SoundOptions != null ? Inlet(SoundOptions) : null;
            bool keepForTest = GodhomeConfig.DebugMode.Value;
            if (keepForTest)
            {
                foreach (AudioMixer dead in routes.Keys.Where(k => k == null).ToList())
                {
                    routes.Remove(dead);
                }
            }
            var routed = new List<string>();
            foreach (AudioMixer m in hk1Mixers)
            {
                // 每个都按 Target 接（不看它现在是不是已经间接通到丝之歌：前作 Sound Options 先改接以后，前作 EnviroEffects 也“通到”丝之歌了）。
                AudioMixerGroup? to = Target(m, twins, soundInlet);
                if (to == null || m.outputAudioMixerGroup == to)
                {
                    continue;
                }
                if (keepForTest)
                {
                    routes[m] = (routes.TryGetValue(m, out var r) ? r.Original : m.outputAudioMixerGroup, to);
                }
                m.outputAudioMixerGroup = to;
                routed.Add($"{m.name} → {to.name}@{to.audioMixer.name}");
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

    /// <summary>暂停、继续（GameManager.SetPausedState 之后）：前作的角色混音器照丝之歌那个切到同名的快照。没用过前作场景时什么都不做。</summary>
    internal static void OnPaused(GameManager gm, bool paused)
    {
        AudioMixerSnapshot? ours = paused ? gm.actorSnapshotPaused : gm.actorSnapshotUnpaused;
        if (ours == null || ours.audioMixer == null)
        {
            return;
        }
        foreach (AudioMixer m in hk1Mixers)
        {
            if (m != null && m.name == ours.audioMixer.name)
            {
                m.FindSnapshot(ours.name).TransitionToSafe(0f);
            }
        }
    }

    /// <summary>这个混音组属不属于前作的 UI 混音器（巡视实测用）。</summary>
    internal static bool IsHk1Ui(AudioMixerGroup? g) => g != null && g.audioMixer.name == "UI" && hk1Mixers.Contains(g.audioMixer);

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

    /// <summary>
    /// 不受丝之歌音量滑块管的声源，按混音器数个数。空 = 都管得到（巡视核对用）。看两类：走前作混音器（不是丝之歌那一套）却不经过滑块的，
    /// 内存里的都算，包括还没生成的预制体（0.21.2 只看场景里的，漏了 Audio Player UI）；这个场景里没有混音组的。
    /// 装着别的模组时，它们自带混音器的声源也会列出来（测试机上没有）。
    /// </summary>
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
            .Where(a => a != null && a.GetComponent<AudioPreloader>() == null
                && (a.outputAudioMixerGroup == null ? a.gameObject.scene == scene
                    : !ourMixers.Contains(a.outputAudioMixerGroup.audioMixer) && !UnderSlider(a.outputAudioMixerGroup)))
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
