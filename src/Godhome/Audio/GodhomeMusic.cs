using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Networking;

namespace Godhome;

/// <summary>
/// [Godhome] 神居战斗音乐：像前作神居里奥罗与马托、画师希欧、大师斯莱那样，几个“从 NPC 变成对手、本来没有自己战斗曲”的 Boss
/// 在神居里改放神居的战斗曲（插件目录 music/godhome.mp3）。哪些 Boss、换掉哪首原曲写在 bosses.json 的 music.replace
/// （原版 MusicCue 的名字）。只在神居的战斗里（ModeController 的 ToFight / Fight / Won）、这一场的场景里换。
/// 设置 Audio.BossMusic（游戏“声音”设置里的一行）：
/// - 神居（Godhome）：只换 music.replace 里的；
/// - 全部（AllBosses，0.14.0）：另外，没有专属战斗曲（music.own）的 Boss，开打前、打的时候放的有声音的曲子也都换（赢了以后不换，
///   Boss 在结尾换回场景音乐照原版）；
/// - 原版（Original）：都不换。
/// 战斗中（暂停菜单里）改设置，正在放的曲子马上换过去。
///
/// 做法：AudioManager.ApplyMusicCue 的前缀把要放的 MusicCue 换成我们做的一份（主声道放这首曲子）。
/// 游戏判断“是不是同一首”是比 MusicCue 本身，所以所有要换的原曲都换成同一份替身：重复放、或者从场景的背景乐换到 Boss 的战斗曲，
/// 都接着放，不会从头开始（0.14.0 以前每首原曲一份替身，“全部”下进场的背景乐换到开打的战斗曲会重头放）。
///
/// 另外修一个模组自己带来的问题（蕾丝第一战没有音乐）：神居把人直接放在开战范围里，有的 Boss 进场零点几秒就开打、放了战斗曲
/// 或换了混音快照；场景管理器自己的背景乐和混音快照（CustomSceneManager 等镜头对准主角以后才放）晚一步到，把 Boss 的顶掉了。
/// 原版里玩家要从场景口走过去，场景的早就放了，Boss 的在后面。所以这一场里，场景管理器进场时的这两样晚于 Boss 的到了，就挡掉
/// （记日志），最后的结果和原版的先后一样：
/// - 背景乐：Boss 已经放了曲子（这一场、这个场景，现在放的还是它）就挡；
/// - 混音快照：Boss 已经换过音乐快照（这一场、这个场景）就挡；Boss 没换过就照放（原版里也是场景的快照留到最后）。
/// 只认场景管理器进场时那一次调用（看调用栈），区域音乐（MusicRegion）、战斗场景（BattleScene）、Boss 自己的 FSM 换的都不挡。
/// </summary>
internal static class GodhomeMusic
{
    internal const string FileName = "godhome.mp3";

    private enum LoadState
    {
        NotStarted,
        Loading,
        Ready,
        Failed,
    }

    private static LoadState state = LoadState.NotStarted;
    private static AudioClip? clip;
    private static string loadNote = "";

    /// <summary>替身（所有要换的原曲共用这一份）和最近一次换掉的原曲（设置改回原版时放回它）。</summary>
    private static MusicCue? swap;
    private static MusicCue? swappedFrom;

    private static bool IsSwap(MusicCue? cue) => cue != null && swap != null && ReferenceEquals(cue, swap);

    // 这一场（FightSerial）里 Boss 一方（不是场景管理器进场时）最近一次放的曲子（AudioManager 实际记下的那首：解析过替代曲、换过替身）
    // 和换的音乐快照，以及当时的场景。换一场就清空。
    private static int trackedSerial = -1;
    private static MusicCue? fightCue;
    private static string fightCueScene = "";
    private static AudioMixerSnapshot? fightSnapshot;
    private static string fightSnapshotScene = "";

    // 这一场的场景（ModeController.ScenesOf），按场次缓存。
    private static int scenesSerial = -1;
    private static HashSet<string> fightScenes = new(StringComparer.Ordinal);

    /// <summary>曲子还没读好时有一场要换：读好后把正在放的换过去。</summary>
    private static bool pendingReapply;

    private static readonly AccessTools.FieldRef<MusicCue, MusicCue.MusicChannelInfo[]> ChannelInfos =
        AccessTools.FieldRefAccess<MusicCue, MusicCue.MusicChannelInfo[]>("channelInfos");

    private static readonly AccessTools.FieldRef<MusicCue, AudioMixerSnapshot> CueSnapshot =
        AccessTools.FieldRefAccess<MusicCue, AudioMixerSnapshot>("snapshot");

    private static readonly AccessTools.FieldRef<MusicCue, string> CueEventName =
        AccessTools.FieldRefAccess<MusicCue, string>("originalMusicEventName");

    private static readonly AccessTools.FieldRef<MusicCue.MusicChannelInfo, AudioClip> InfoClip =
        AccessTools.FieldRefAccess<MusicCue.MusicChannelInfo, AudioClip>("clip");

    internal static string FilePath => Path.Combine(GodhomePlugin.PluginDir, "music", FileName);

    internal static bool Ready => state == LoadState.Ready && clip != null;

    private static BossMusicMode Mode => GodhomeConfig.BossMusic.Value;

    /// <summary>插件启动时调：设置不是原版就先把曲子读进来；改成不是原版时再读（原版不占内存）。战斗中改设置，正在放的马上换。</summary>
    internal static void Install(MonoBehaviour host)
    {
        GodhomeConfig.BossMusic.SettingChanged += (_, _) =>
        {
            if (Mode != BossMusicMode.Original)
            {
                EnsureLoaded(host);
            }
            Reapply();
        };
        if (Mode != BossMusicMode.Original)
        {
            EnsureLoaded(host);
        }
    }

    internal static void EnsureLoaded(MonoBehaviour host)
    {
        if (state != LoadState.NotStarted || host == null)
        {
            return;
        }
        state = LoadState.Loading;
        host.StartCoroutine(LoadRoutine());
    }

    private static IEnumerator LoadRoutine()
    {
        string path = FilePath;
        if (!File.Exists(path))
        {
            Fail($"找不到曲子文件 / music file not found: {path}");
            yield break;
        }
        UnityWebRequest req;
        try
        {
            req = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, AudioType.MPEG);
            if (req.downloadHandler is DownloadHandlerAudioClip dh)
            {
                // 整首读进内存、保持压缩（播放时再解码）：不常驻几十兆的 PCM，也不在战斗中从磁盘流式读。
                dh.streamAudio = false;
                dh.compressed = true;
            }
        }
        catch (Exception e)
        {
            Fail($"读不了曲子 / cannot load the music: {e.Message}");
            yield break;
        }
        using (req)
        {
            yield return req.SendWebRequest();
            AudioClip? c = null;
            string error = "";
            try
            {
                if (req.result == UnityWebRequest.Result.Success)
                {
                    c = DownloadHandlerAudioClip.GetContent(req);
                }
                else
                {
                    error = req.error ?? req.result.ToString();
                }
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            if (c == null || c.length <= 0f)
            {
                Fail($"曲子解不开 / the music could not be decoded: {(error.Length > 0 ? error : "empty clip")} ({path})");
                yield break;
            }
            c.name = "Godhome Battle";
            c.hideFlags = HideFlags.DontUnloadUnusedAsset;
            clip = c;
            state = LoadState.Ready;
            loadNote = $"{c.length:0.0}s {c.frequency}Hz x{c.channels}";
            GodhomePlugin.Log.LogInfo($"[Godhome] 神居战斗音乐已读入 / Godhome battle music loaded: {loadNote}");
        }
        if (pendingReapply)
        {
            pendingReapply = false;
            Reapply();
        }
    }

    private static void Fail(string why)
    {
        state = LoadState.Failed;
        loadNote = why;
        GodhomePlugin.Log.LogWarning($"[Godhome] {why}；这些 Boss 照常放原版音乐 / those bosses keep their original music");
    }

    /// <summary>神居的战斗（进场中、开打以后、刚赢）里。won = 已经赢了（Boss 自己在结尾换回场景音乐是正常的，不挡）。</summary>
    private static bool InFight(out BossDef boss, out bool won)
    {
        ModeController? mc = ModeController.Instance;
        boss = null!;
        won = false;
        if (mc == null || mc.CurrentBoss == null || mc.State is not (LoomState.ToFight or LoomState.Fight or LoomState.Won))
        {
            return false;
        }
        boss = mc.CurrentBoss;
        won = mc.State == LoomState.Won;
        int serial = mc.FightSerial;
        if (serial != scenesSerial)
        {
            fightScenes = new HashSet<string>(ModeController.ScenesOf(boss), StringComparer.Ordinal);
            scenesSerial = serial;
        }
        if (serial != trackedSerial)
        {
            // 换了一场（包括同一个场景里重打）：上一场记下的都不算（Codex 审查）。
            trackedSerial = serial;
            fightCue = null;
            fightCueScene = "";
            fightSnapshot = null;
            fightSnapshotScene = "";
        }
        return true;
    }

    /// <summary>当前场景是不是这一场的场景（进场时旧场景还没卸掉，那边晚到的音乐不算这一场的，Codex 审查）。</summary>
    private static bool InFightScene(string scene) => scene.Length > 0 && fightScenes.Contains(scene);

    private static bool HasSound(MusicCue? cue)
    {
        if (cue == null)
        {
            return false;
        }
        MusicCue.MusicChannelInfo[]? infos = ChannelInfos(cue);
        return infos != null && infos.Any(i => i != null && i.IsEnabled);
    }

    private static string SceneName()
    {
        GameManager? gm = GameManager.SilentInstance;
        return gm != null ? gm.sceneName ?? "" : "";
    }

    /// <summary>
    /// 这次调用是不是场景管理器进场时放场景背景乐、混音快照（CustomSceneManager.Start 里挂在“镜头对准主角”上的委托）。
    /// 游戏里只有那里从 CustomSceneManager 调 ApplyMusicCue / ApplyMusicSnapshot。看不出来就当不是（不挡）。
    /// </summary>
    private static bool FromSceneManager()
    {
        try
        {
            System.Diagnostics.StackFrame[]? frames = new System.Diagnostics.StackTrace(2, false).GetFrames();
            if (frames == null)
            {
                return false;
            }
            for (int i = 0; i < frames.Length && i < 10; i++)
            {
                Type? t = frames[i].GetMethod()?.DeclaringType;
                if (t != null && (t == typeof(CustomSceneManager) || t.DeclaringType == typeof(CustomSceneManager)))
                {
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // 取不到调用栈：当不是。
        }
        return false;
    }

    private static bool reapplying;

    /// <summary>
    /// 离场或模式重置时：替身没在放就销毁，也不再记着换掉的原曲（避免跨场钉住原场景的 MusicCue/AudioClip，
    /// 或在卸载后泄漏 DontUnloadUnusedAsset 实例）。正在放的留着（设置改回原版时还要放回原曲）。
    /// </summary>
    internal static void ReleaseSwaps()
    {
        if (swap == null)
        {
            swap = null;
            swappedFrom = null;
            return;
        }
        if (IsSwap(GameManager.UnsafeInstance?.AudioManager?.CurrentMusicCue))
        {
            return;
        }
        UnityEngine.Object.Destroy(swap);
        swap = null;
        swappedFrom = null;
    }

    /// <summary>原曲的替身：主声道放神居战斗曲，快照跟着最近换掉的原曲（AudioManager.ApplyMusicCue 不换快照，换快照的是 FSM 自己）。</summary>
    private static MusicCue SwapFor(MusicCue original)
    {
        if (swap == null)
        {
            swap = ScriptableObject.CreateInstance<MusicCue>();
            swap.name = "Godhome Battle";
            swap.hideFlags = HideFlags.DontUnloadUnusedAsset;
            var main = new MusicCue.MusicChannelInfo();
            InfoClip(main) = clip!;
            ChannelInfos(swap) = new[] { main };
            CueEventName(swap) = "Godhome";
        }
        CueSnapshot(swap) = original.Snapshot;
        swappedFrom = original;
        return swap;
    }

    /// <summary>
    /// 这一场要不要换这首原曲。神居：表里写了它。全部：另外，没有专属曲的 Boss 还没赢的时候，有声音的曲子都换
    /// （没声音的是 Boss 故意停乐，照放）。原版：不换。
    /// </summary>
    private static bool WantsSwap(BossDef boss, MusicCue resolved, bool won)
    {
        BossMusicMode mode = Mode;
        if (mode == BossMusicMode.Original || IsSwap(resolved))
        {
            return false;
        }
        if (boss.MusicReplace.Length > 0 && boss.MusicReplace.Contains(resolved.name, StringComparer.Ordinal))
        {
            return true;
        }
        return mode == BossMusicMode.AllBosses && !boss.MusicOwn && !won && HasSound(resolved);
    }

    /// <summary>AudioManager.ApplyMusicCue 的前缀（见 GodhomeMusicPatch）。返回 false = 不放。</summary>
    internal static bool BeforeApplyMusicCue(AudioManager am, ref MusicCue musicCue)
    {
        try
        {
            if (musicCue == null || AudioManager.BlockAudioChange || !InFight(out BossDef boss, out bool won))
            {
                return true;
            }
            MusicCue raw = musicCue;
            MusicCue? resolved = raw.ResolveAlternatives();
            string scene = SceneName();
            string what = raw.name + (resolved != raw ? $" → {(resolved != null ? resolved.name : "null")}" : "");
            if (!InFightScene(scene))
            {
                GodhomePlugin.Log.LogInfo($"[Godhome] 音乐 / music: {what}（{scene} 不是这一场的场景，不管 / not this fight's scene, left alone）");
                return true;
            }
            bool fromScene = FromSceneManager();

            // 场景背景乐晚到：这一场、这个场景里 Boss 已经放了曲子（现在放的还是它），就不让它顶掉。
            if (!won && fromScene && fightCue != null && fightCueScene == scene && am.CurrentMusicCue == fightCue)
            {
                GodhomePlugin.Log.LogInfo($"[Godhome] 音乐 / music: 场景背景乐 {what} 晚于 Boss 的 {fightCue.name}，挡掉 / the scene's music came after the boss's {fightCue.name}; blocked");
                return false;
            }
            if (resolved == null)
            {
                // AudioManager 自己也会直接返回。
                GodhomePlugin.Log.LogInfo($"[Godhome] 音乐 / music: {what}{(fromScene ? "（场景 / scene）" : "")}");
                return true;
            }
            MusicCue applied = resolved;
            if (WantsSwap(boss, resolved, won))
            {
                if (Ready)
                {
                    bool playing = IsSwap(am.CurrentMusicCue);
                    applied = SwapFor(resolved);
                    musicCue = applied;
                    GodhomePlugin.Log.LogInfo($"[Godhome] 音乐 / music: {what} 换成神居战斗曲 / swapped for the Godhome battle music ({boss.Id}，{Mode}{(playing ? "，接着放 / keeps playing" : "")}){(fromScene ? "（场景 / scene）" : "")}");
                }
                else
                {
                    pendingReapply = true;
                    if (state == LoadState.NotStarted && GodhomePlugin.Instance != null)
                    {
                        EnsureLoaded(GodhomePlugin.Instance);
                    }
                    GodhomePlugin.Log.LogInfo($"[Godhome] 音乐 / music: {what} 先放原版，神居战斗曲读好后换 / original for now, swapped once the Godhome music is loaded ({state} {loadNote})");
                }
            }
            else
            {
                GodhomePlugin.Log.LogInfo($"[Godhome] 音乐 / music: {what}{(fromScene ? "（场景 / scene）" : "")}");
            }
            if (!fromScene && !reapplying)
            {
                // 记 AudioManager 实际会记下的那首（解析过替代曲、换过替身；Codex 审查），有没有声音都算 Boss 接管了音乐。
                fightCue = applied;
                fightCueScene = scene;
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 音乐替换出错，照原样放 / music swap failed, playing as is: {e.Message}");
        }
        return true;
    }

    /// <summary>AudioManager.ApplyMusicSnapshot 的前缀（见 GodhomeMusicSnapshotPatch）。返回 false = 不换。</summary>
    internal static bool BeforeApplyMusicSnapshot(AudioMixerSnapshot snapshot, float delayTime)
    {
        try
        {
            if (snapshot == null || !InFight(out _, out bool won))
            {
                return true;
            }
            string scene = SceneName();
            if (!InFightScene(scene))
            {
                return true;
            }
            bool fromScene = FromSceneManager();
            if (!won && fromScene && fightSnapshot != null && fightSnapshotScene == scene)
            {
                // 场景的混音快照晚到：Boss 已经换过（原版里场景的在前面，Boss 的留到最后）。
                GodhomePlugin.Log.LogInfo($"[Godhome] 音乐快照 / music snapshot: 场景的 {snapshot.name} 晚于 Boss 的 {fightSnapshot.name}，挡掉 / the scene's snapshot came after the boss's; blocked");
                return false;
            }
            GodhomePlugin.Log.LogInfo($"[Godhome] 音乐快照 / music snapshot: {snapshot.name} 延迟 / delay {delayTime:0.##}s{(fromScene ? "（场景 / scene）" : "")}");
            if (!fromScene)
            {
                fightSnapshot = snapshot;
                fightSnapshotScene = scene;
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 音乐快照检查出错，照原样换 / music snapshot check failed, applied as is: {e.Message}");
        }
        return true;
    }

    /// <summary>
    /// 战斗中改了设置（暂停菜单里），或者曲子刚读好：正在放的马上换（换成替身，或换回原曲；从头放）。
    /// 不在神居战斗里、已经赢了、正在放的不是表里的曲子就什么都不做。
    /// </summary>
    private static void Reapply()
    {
        try
        {
            GameManager? gm = GameManager.SilentInstance;
            AudioManager? am = gm != null ? gm.AudioManager : null;
            if (am == null || !InFight(out BossDef boss, out bool won) || won || !InFightScene(SceneName()))
            {
                return;
            }
            MusicCue? cur = am.CurrentMusicCue;
            if (cur == null)
            {
                return;
            }
            if (IsSwap(cur))
            {
                // 正在放替身：新的设置下这首原曲不该换了（改成原版，或从全部改成神居而这首不在表里），放回原曲。
                MusicCue? from = swappedFrom;
                if (from != null && !WantsSwap(boss, from, won))
                {
                    GodhomePlugin.Log.LogInfo($"[Godhome] 音乐 / music: 设置改成 {Mode}，换回 {from.name} / setting switched to {Mode}, back to {from.name}");
                    Play(am, from);
                }
                return;
            }
            if (WantsSwap(boss, cur, won))
            {
                if (Ready)
                {
                    GodhomePlugin.Log.LogInfo($"[Godhome] 音乐 / music: 设置改成 {Mode}，{cur.name} 马上换 / setting switched to {Mode}, swapping {cur.name} now");
                    Play(am, cur);
                }
                else
                {
                    pendingReapply = true;
                }
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 改设置后换曲出错 / switching the music after the setting change failed: {e.Message}");
        }
    }

    /// <summary>改设置后马上换曲（从头放；不记成 Boss 放的曲子）。</summary>
    private static void Play(AudioManager am, MusicCue cue)
    {
        reapplying = true;
        try
        {
            am.ApplyMusicCue(cue, 0f, 0f, applySnapshot: false);
        }
        finally
        {
            reapplying = false;
        }
    }
}

[HarmonyPatch(typeof(AudioManager), nameof(AudioManager.ApplyMusicCue))]
internal static class GodhomeMusicPatch
{
    private static bool Prefix(AudioManager __instance, ref MusicCue musicCue) => GodhomeMusic.BeforeApplyMusicCue(__instance, ref musicCue);
}

[HarmonyPatch(typeof(AudioManager), nameof(AudioManager.ApplyMusicSnapshot), new[] { typeof(AudioMixerSnapshot), typeof(float), typeof(float), typeof(bool) })]
internal static class GodhomeMusicSnapshotPatch
{
    private static bool Prefix(AudioMixerSnapshot snapshot, float delayTime) => GodhomeMusic.BeforeApplyMusicSnapshot(snapshot, delayTime);
}
