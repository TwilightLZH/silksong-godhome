using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using HutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnitySceneRepacker;
using Object = UnityEngine.Object;

namespace Godhome;

/// <summary>
/// [Godhome] 前作（空洞骑士，装在本机）的神居场景：用 UnitySceneRepacker 把前作的场景文件重新打包成丝之歌能读的包
/// （缓存在 BepInEx\cache\unity-scene-repacker，第一次约 4 秒，之后直接用缓存），交给游戏自己的转场去加载
/// （SceneLoadInfo.SceneResourceLocation）。只读前作的游戏文件，不改。
/// 这个类的公开成员不带 UnitySceneRepacker 的类型：没装那个插件时插件照样能加载，用到它的只在 NoInlining 的方法里。
/// </summary>
internal static class Hk1Assets
{
    /// <summary>重新打包的名字（缓存里按它分开；试验用的另起名字，免得两份请求互相覆盖）。</summary>
    internal const string PackName = "godhome-hk1";

    /// <summary>要打包的前作场景：前厅、屋顶、手办屋、万神殿的温泉和前厅左侧的蓝血房。</summary>
    internal static readonly string[] Scenes = { Hk1Lobby.Atrium, Hk1Lobby.Roof, Hk1Lobby.Workshop, Hk1Lobby.Spa, Hk1Lobby.BlueRoom };

    /// <summary>
    /// 前作连战转场特效（gg_battle_transitions）的“载体”：手办屋里复仇蝇雕像的回程门，它的“Return from boss” FSM 在 Transition Wait 里
    /// 生成这个特效（读前作场景的 FSM 导出核实）。单独打包这个物体（不实例化），从 FSM 的参数里取出特效的预制体。
    /// 不用等进手办屋：从前厅直接进万神殿也有前作的转场。
    /// 场景文件里回程门叫 door_dreamReturnGG（37 个，扫前作 level470 核实），雕像 Awake 时才接上雕像名（运行时的导出里是 door_dreamReturnGG_GG_Statue_Vengefly）。
    /// </summary>
    internal static readonly (string Scene, string Path) TransitionsHolder = (Hk1Lobby.Workshop, "GG_Statue_Vengefly/door_dreamReturnGG");
    private const string BindingsHolderPath = "GG_Challenge_Door/Door/Unlocked Set/Inspect";
    private const string PlatformSidecarSuffix = ".godhome-platform";

    /// <summary>有这个文件：这份包里有可选房间坏了，下次启动时（前作还在的话）重新打包。</summary>
    private const string RepairMarkSuffix = ".godhome-repair";

    private static object? assets;
    private static object? transitionsAsset;
    private static object? bindingsAsset;
    private static object? cachedCatalogHandle;
    private static string? cachedPackName;
    private static string? cachedTransitionsKey;
    private static string? cachedBindingsKey;
    private static bool usingOfflineCache;
    private static bool platformSidecarWritten;

    /// <summary>缓存坏了重新打包过几次（这次游戏里最多两次：目录坏了时先补目录，才看得出依赖包坏没坏）。</summary>
    private static int repairs;

    /// <summary>前作不在时还能试的缓存，好的在前。</summary>
    private static readonly Queue<(string CatalogPath, string CacheDir, string PackName, bool HasTrans, bool HasBinds)> offlineLeft = new();

    /// <summary>换过几次包（重新打包、换了一份缓存都算）。变了的话，之前找好的场景位置都不算数了。</summary>
    internal static int Generation { get; private set; }

    /// <summary>
    /// 带着载体打包失败过（插件找不到这个物体时整份包都失败）：已经不带它重新打包了。
    /// 转场特效只是锦上添花，不能连累前作神居本身（实测：路径写错时前厅也进不去，退回了织忆圣所）。
    /// </summary>
    private static bool holderDropped;

    /// <summary>这份包的载体开始加载过（之后不能再换一份包，见 Locate）。</summary>
    private static bool holderLoaded;
    private static readonly Dictionary<string, object> requested = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, IResourceLocation> located = new(StringComparer.Ordinal);
    private static readonly HashSet<string> failedScenes = new(StringComparer.Ordinal);

    internal static string? GameDir { get; private set; }

    /// <summary>为什么用不了（日志用）。</summary>
    internal static string Failure { get; private set; } = "";

    internal static bool Failed { get; private set; }

    internal static bool Started => assets != null || cachedCatalogHandle != null;

    /// <summary>开始在后台打包（已经开始、或者已经失败就什么都不做）。要在第一次用到之前（标题画面）调。</summary>
    internal static void StartPrepare()
    {
        if (assets != null || cachedCatalogHandle != null || Failed)
        {
            return;
        }
        if (!Hk1Probe.Available)
        {
            Fail("没装 UnitySceneRepacker 插件 / the UnitySceneRepacker plugin is not installed");
            return;
        }
        // 前作的场景管理器没改绑到丝之歌的 CustomSceneManager，场景进去了游戏也找不到它（镜头、场景设置都坏）：当成用不了。
        if (!Hk1Gate.Remapped)
        {
            Fail("前作的场景管理器没改绑 / the hk1 scene manager was not remapped (see the earlier log)");
            return;
        }
        GameDir = Hk1Probe.FindGame(out string? rejectReason);
        if (GameDir == null)
        {
            bool reused = false;
            try
            {
                reused = TryBeginFromOfflineCache(rejectReason);
            }
            catch (Exception e)
            {
                // 这里在标题画面每帧都会来：抛出去就一直重试，存档也进不去。当成没有缓存。
                GodhomePlugin.Log.LogWarning($"[Godhome] 检查前作本地缓存出错 / checking the local hk1 cache failed: {e.GetBaseException().Message}");
            }
            if (reused)
            {
                return;
            }
            if (!string.IsNullOrEmpty(rejectReason))
            {
                Fail($"没有兼容的 Unity 6 前作目录（{rejectReason}），且无可用本地缓存 / no compatible Unity 6 Hollow Knight install ({rejectReason}) and no usable local cache");
            }
            else
            {
                Fail("找不到前作（空洞骑士）的安装目录，且无可用本地缓存 / Hollow Knight install not found and no usable local cache");
            }
            return;
        }
        try
        {
            RepairMarked(GameDir);
            Begin(GameDir, PackName, withHolder: true);
            GodhomePlugin.Log.LogInfo($"[Godhome] 前作神居：开始打包 / hk1 godhome: repacking {string.Join(", ", Scenes)} from {GameDir}");
        }
        catch (Exception e)
        {
            // 同步就出错：先试一次不带载体（转场特效）的。
            if (!DropHolder("打包出错 / repack failed to start: " + e.GetBaseException().Message))
            {
                Fail("打包出错 / repack failed to start: " + e.Message);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Begin(string dir, string name, bool withHolder)
    {
        RepackedAssets a = UnitySceneRepackerPlugin.RepackedAssets(dir, name);
        var nextReq = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (string s in Scenes)
        {
            nextReq[s] = a.RequestScene(s);
        }
        object? trans = withHolder ? a.Request(TransitionsHolder.Scene, TransitionsHolder.Path) : null;
        object? binds = a.Request(Hk1Lobby.Atrium, BindingsHolderPath);
        a.Prepare();
        // Prepare 成功后再替换旧状态，并释放先前未加载的旧 RepackedAssets 句柄。
        DisposeQuietly(assets);
        ReleaseCatalogQuietly(cachedCatalogHandle);
        cachedCatalogHandle = null;
        cachedPackName = null;
        cachedTransitionsKey = null;
        cachedBindingsKey = null;
        usingOfflineCache = false;
        platformSidecarWritten = false;
        requested.Clear();
        located.Clear();
        failedScenes.Clear();
        Generation++;
        foreach (KeyValuePair<string, object> kv in nextReq)
        {
            requested[kv.Key] = kv.Value;
        }
        transitionsAsset = trans;
        bindingsAsset = binds;
        assets = a;
    }

    /// <summary>
    /// 当前本机没有兼容的 Unity 6 前作目录时（例如玩家把 Steam 一代切回 1.5.78 / 1.4.3.2 玩一代 Mod，或卸载了一代），
    /// 扫描 UnitySceneRepacker 缓存目录，若存在之前由本机正版 Unity 6 一代打包好的完整缓存，则直接通过 RepackedCatalog.Load 复用。
    /// </summary>
    private static bool TryBeginFromOfflineCache(string? rejectReason)
    {
        string? cacheRoot;
        uint formatVersion;
        try
        {
            cacheRoot = GetRepackerCacheDir();
            formatVersion = GetRepackerFormatVersion();
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 检查前作本地缓存失败 / checking local hk1 cache failed: {e.GetBaseException().Message}");
            return false;
        }
        if (string.IsNullOrEmpty(cacheRoot) || !Directory.Exists(cacheRoot))
        {
            return false;
        }

        string currentPlatform = Application.platform.ToString();
        var found = new List<(string CatalogPath, string CacheDir, string PackName, bool HasTrans, bool HasBinds, DateTime UpdatedUtc)>();
        string[] packCandidates = { PackName, PackName + "-scenes" };

        string[] subDirs;
        try
        {
            subDirs = Directory.GetDirectories(cacheRoot);
        }
        catch (Exception)
        {
            return false;
        }

        foreach (string subDir in subDirs)
        {
            if (!ValidateCacheFingerprint(subDir, formatVersion, currentPlatform, out string? skipReason))
            {
                if (skipReason != null)
                {
                    GodhomePlugin.Log.LogInfo($"[Godhome] 跳过不可复用的前作缓存 {Path.GetFileName(subDir)} / skipping cached hk1 pack {Path.GetFileName(subDir)}: {skipReason}");
                }
                continue;
            }
            string depsDir = Path.Combine(subDir, "deps");
            if (!Directory.Exists(depsDir))
            {
                continue;
            }
            foreach (string pack in packCandidates)
            {
                string catalogPath = Path.Combine(subDir, pack + ".catalog.bin");
                string scenesBundle = Path.Combine(subDir, pack + ".scenes.bundle");
                string reqPath = Path.Combine(subDir, pack + ".requests.json");
                if (!File.Exists(catalogPath) || !File.Exists(scenesBundle) || !File.Exists(reqPath))
                {
                    continue;
                }
                if (!ValidateCachePlatform(Path.Combine(subDir, pack + PlatformSidecarSuffix), currentPlatform, out string? platformReason))
                {
                    GodhomePlugin.Log.LogInfo($"[Godhome] 跳过前作缓存 {Path.GetFileName(subDir)}/{pack} / skipping cached hk1 pack: {platformReason}");
                    continue;
                }
                if (!ValidateCacheRequests(reqPath, out bool hasTrans, out bool hasBinds, out string? missing))
                {
                    GodhomePlugin.Log.LogInfo($"[Godhome] 跳过前作缓存 {Path.GetFileName(subDir)}/{pack} / skipping cached hk1 pack: {missing}");
                    continue;
                }
                bool hasBundle = File.Exists(Path.Combine(subDir, pack + ".bundle"));
                if ((hasTrans || hasBinds) && !hasBundle)
                {
                    hasTrans = false;
                    hasBinds = false;
                }
                found.Add((catalogPath, subDir, pack, hasTrans, hasBinds, File.GetLastWriteTimeUtc(catalogPath)));
            }
        }
        // 带载体的完整包（godhome-hk1）在前，同一种里新打包的在前。前面的坏了就换后面的（Codex 审查 0.27.3 #5）。
        offlineLeft.Clear();
        foreach (var c in found.OrderByDescending(c => c.PackName == PackName).ThenByDescending(c => c.UpdatedUtc))
        {
            offlineLeft.Enqueue((c.CatalogPath, c.CacheDir, c.PackName, c.HasTrans, c.HasBinds));
        }
        if (!BeginNextOfflineCache())
        {
            return false;
        }
        string why = !string.IsNullOrEmpty(rejectReason) ? $"当前前作不可用：{rejectReason}" : "未检测到当前安装的 Unity 6 前作 / no usable Hollow Knight install found";
        GodhomePlugin.Log.LogInfo($"[Godhome] 前作神居：前作不可用，用以前打包好的缓存 / hk1 godhome: using rooms repacked earlier（{why}）");
        return true;
    }

    /// <summary>换用下一份以前打包好的缓存。没有了返回 false。</summary>
    private static bool BeginNextOfflineCache()
    {
        while (offlineLeft.Count > 0)
        {
            (string catalogPath, string cacheDir, string pack, bool hasTrans, bool hasBinds) = offlineLeft.Dequeue();
            try
            {
                object handle = BeginFromCatalog(catalogPath);
                DisposeQuietly(assets);
                ReleaseCatalogQuietly(cachedCatalogHandle);
                assets = null;
                transitionsAsset = null;
                bindingsAsset = null;
                cachedCatalogHandle = handle;
                cachedPackName = pack;
                cachedTransitionsKey = hasTrans ? $"{pack}/{TransitionsHolder.Scene}/{TransitionsHolder.Path}.prefab".ToLowerInvariant() : null;
                cachedBindingsKey = hasBinds ? $"{pack}/{Hk1Lobby.Atrium}/{BindingsHolderPath}.prefab".ToLowerInvariant() : null;
                usingOfflineCache = true;
                platformSidecarWritten = true;
                requested.Clear();
                located.Clear();
                failedScenes.Clear();
                Generation++;
                foreach (string s in Scenes)
                {
                    requested[s] = $"{pack}/{s}";
                }
                GameDir = $"cache:{cacheDir}";
                GodhomePlugin.Log.LogInfo($"[Godhome] 前作神居：复用本机已打包缓存 / hk1 godhome: reusing local repacked cache {cacheDir} ({pack})");
                return true;
            }
            catch (Exception e)
            {
                GodhomePlugin.Log.LogWarning($"[Godhome] 复用前作本地缓存失败 / reusing local hk1 cache failed ({catalogPath}): {e.GetBaseException().Message}");
            }
        }
        return false;
    }

    private static bool ValidateCacheFingerprint(string cacheSubDir, uint expectedFormatVersion, string currentPlatform, out string? skipReason)
    {
        skipReason = null;
        string fpPath = Path.Combine(cacheSubDir, "fingerprint");
        if (!File.Exists(fpPath))
        {
            return false;
        }
        string[] lines;
        try
        {
            lines = File.ReadAllLines(fpPath);
        }
        catch (Exception)
        {
            return false;
        }
        if (lines.Length < 4)
        {
            skipReason = "fingerprint 格式不完整 / incomplete fingerprint";
            return false;
        }
        if (lines[0].Trim() != expectedFormatVersion.ToString())
        {
            skipReason = $"缓存格式版本 {lines[0].Trim()} != {expectedFormatVersion} / format version mismatch";
            return false;
        }
        string origPath = lines[1].Trim();
        if (!IsCachedSourcePathCompatible(origPath, currentPlatform))
        {
            skipReason = $"来源路径疑似属于其他操作系统（{origPath}）/ cached source path appears to be from another OS";
            return false;
        }
        string rules = lines[3];
        if (!rules.Contains("\"script\":\"SceneManager\"") || !rules.Contains("\"script\":\"CustomSceneManager\"")
            || !rules.Contains("fsm.preprocessed") || !rules.Contains("eventHandlerComponentsAdded"))
        {
            skipReason = "缓存缺少必需的脚本重写规则 / missing required script rewrite rules";
            return false;
        }
        return true;
    }

    private static bool IsCachedSourcePathCompatible(string origPath, string currentPlatform)
    {
        if (string.IsNullOrEmpty(origPath))
        {
            return true;
        }
        bool looksWindows = (origPath.Length >= 2 && origPath[1] == ':') || origPath.StartsWith("\\\\", StringComparison.Ordinal);
        bool looksPosix = origPath.StartsWith("/", StringComparison.Ordinal);
        bool looksMac = origPath.StartsWith("/Users/", StringComparison.Ordinal) || origPath.StartsWith("/Applications/", StringComparison.Ordinal);
        bool looksLinux = origPath.StartsWith("/home/", StringComparison.Ordinal) || origPath.StartsWith("/mnt/", StringComparison.Ordinal) || origPath.StartsWith("/run/media/", StringComparison.Ordinal);
        if (currentPlatform == nameof(RuntimePlatform.WindowsPlayer) || currentPlatform == nameof(RuntimePlatform.WindowsEditor))
        {
            return !looksPosix;
        }
        if (currentPlatform == nameof(RuntimePlatform.OSXPlayer) || currentPlatform == nameof(RuntimePlatform.OSXEditor))
        {
            // CrossOver 之类的瓶子（…/drive_c/…）也在 /Users 下面，里面装的是 Windows 版前作（Codex 审查 0.27.3 #8）。
            return !looksWindows && !looksLinux && !origPath.Contains("/drive_c/", StringComparison.OrdinalIgnoreCase);
        }
        if (currentPlatform == nameof(RuntimePlatform.LinuxPlayer) || currentPlatform == nameof(RuntimePlatform.LinuxEditor))
        {
            return !looksWindows && !looksMac;
        }
        return true;
    }

    /// <summary>
    /// 这份缓存是不是给当前平台打的（着色器按平台分，别的平台的用不了）。打包成功时旁边会记下平台（TryWritePlatformSidecar）。
    /// 旧版本打的缓存没有记录：Windows、macOS 上从来源路径就认得出（IsCachedSourcePathCompatible）；
    /// Linux 上给 Proton 用的 Windows 版前作，路径和原生版一样，认不出来，只能当成用不了（PR #31 拦的就是这种，画面会变洋红）。
    /// </summary>
    private static bool ValidateCachePlatform(string sidecarPath, string currentPlatform, out string? skipReason)
    {
        skipReason = null;
        string saved = "";
        if (File.Exists(sidecarPath))
        {
            try
            {
                saved = File.ReadAllText(sidecarPath).Trim();
            }
            catch (Exception e)
            {
                skipReason = $"平台记录读不了 / the platform record cannot be read: {e.GetBaseException().Message}";
                return false;
            }
        }
        if (saved.Length == 0)
        {
            if (currentPlatform is nameof(RuntimePlatform.LinuxPlayer) or nameof(RuntimePlatform.LinuxEditor))
            {
                skipReason = "没有平台记录，分不出是不是 Windows 版前作打的 / no platform record, it may come from the Windows build";
                return false;
            }
            return true;
        }
        if (!string.Equals(saved, currentPlatform, StringComparison.OrdinalIgnoreCase))
        {
            skipReason = $"缓存平台 {saved}，当前 {currentPlatform} / built for {saved}, running {currentPlatform}";
            return false;
        }
        return true;
    }

    private static bool ValidateCacheRequests(string reqPath, out bool hasTrans, out bool hasBinds, out string? skipReason)
    {
        hasTrans = false;
        hasBinds = false;
        skipReason = "请求记录读不了 / the request record cannot be read";
        var cachedScenes = new HashSet<string>(StringComparer.Ordinal);
        string[] lines;
        try
        {
            lines = File.ReadAllLines(reqPath);
        }
        catch (Exception)
        {
            return false;
        }
        if (lines.Length < 2)
        {
            return false;
        }
        string objectsJson = lines[0];
        for (int i = 1; i < lines.Length; i++)
        {
            string s = lines[i].Trim();
            if (s.Length > 0)
            {
                cachedScenes.Add(s);
            }
        }
        // 五个场景都要在：少了蓝血房，前厅的蓝门照样能走进去，然后一直黑屏。
        string[] absent = Scenes.Where(s => !cachedScenes.Contains(s)).ToArray();
        if (absent.Length > 0)
        {
            skipReason = $"缺场景 / missing scenes: {string.Join(", ", absent)}";
            return false;
        }
        skipReason = null;
        hasTrans = objectsJson.Contains(TransitionsHolder.Path, StringComparison.Ordinal);
        hasBinds = objectsJson.Contains(BindingsHolderPath, StringComparison.Ordinal);
        return true;
    }

    private static void TryWritePlatformSidecar()
    {
        if (platformSidecarWritten || usingOfflineCache || string.IsNullOrEmpty(GameDir))
        {
            return;
        }
        platformSidecarWritten = true;
        try
        {
            string? cacheRoot = GetRepackerCacheDir();
            if (string.IsNullOrEmpty(cacheRoot) || !Directory.Exists(cacheRoot))
            {
                return;
            }
            string expectedFull = Path.GetFullPath(GameDir);
            StringComparison cmp = Hk1Probe.IsCaseInsensitiveFileSystem ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string pack = holderDropped ? PackName + "-scenes" : PackName;
            foreach (string subDir in Directory.GetDirectories(cacheRoot))
            {
                string fpPath = Path.Combine(subDir, "fingerprint");
                if (!File.Exists(fpPath))
                {
                    continue;
                }
                string[] lines = File.ReadAllLines(fpPath);
                if (lines.Length >= 2 && string.Equals(lines[1].Trim(), expectedFull, cmp))
                {
                    File.WriteAllText(Path.Combine(subDir, pack + PlatformSidecarSuffix), Application.platform.ToString());
                    break;
                }
            }
        }
        catch (Exception)
        {
            // 侧车平台标记写失败不影响正常运行。
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string GetRepackerCacheDir() => UnitySceneRepackerPlugin.CacheDir;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint GetRepackerFormatVersion() => GameRepacker.FormatVersion;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object BeginFromCatalog(string catalogPath) => RepackedCatalog.Load(catalogPath);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReleaseCatalogQuietly(object? boxedHandle)
    {
        if (boxedHandle == null)
        {
            return;
        }
        try
        {
            var handle = (AsyncOperationHandle<RepackedCatalog>)boxedHandle;
            if (handle.IsValid())
            {
                if (handle.IsDone && handle.Status == AsyncOperationStatus.Succeeded)
                {
                    handle.Result?.Dispose();
                }
                Addressables.Release(handle);
            }
        }
        catch (Exception)
        {
            // 释放旧缓存目录句柄失败可忽略。
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IResourceLocation LocateFromCatalog(object boxedHandle, string key)
    {
        var handle = (AsyncOperationHandle<RepackedCatalog>)boxedHandle;
        RepackedCatalog catalog = handle.WaitForCompletion();
        if (handle.Status != AsyncOperationStatus.Succeeded || catalog == null)
        {
            throw new InvalidOperationException($"loading cached catalog failed: {handle.OperationException?.Message ?? handle.Status.ToString()}");
        }
        if (!catalog.Locator.Locate(key, typeof(SceneInstance), out IList<IResourceLocation> locs) || locs == null || locs.Count == 0)
        {
            throw new KeyNotFoundException($"{key} is not in the cached catalog");
        }
        return locs[0];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static AsyncOperationHandle<GameObject> LoadAssetFromCatalog(object boxedHandle, string key)
    {
        var handle = (AsyncOperationHandle<RepackedCatalog>)boxedHandle;
        RepackedCatalog catalog = handle.WaitForCompletion();
        if (handle.Status != AsyncOperationStatus.Succeeded || catalog == null)
        {
            throw new InvalidOperationException($"loading cached catalog failed: {handle.OperationException?.Message ?? handle.Status.ToString()}");
        }
        if (!catalog.Locator.Locate(key, typeof(GameObject), out IList<IResourceLocation> locs) || locs == null || locs.Count == 0)
        {
            throw new KeyNotFoundException($"{key} is not in the cached catalog");
        }
        return Addressables.LoadAssetAsync<GameObject>(locs[0]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DisposeQuietly(object? old)
    {
        if (old == null)
        {
            return;
        }
        try
        {
            ((RepackedAssets)old).Dispose();
        }
        catch (Exception)
        {
            // 旧包未完成初始化时释放失败可忽略。
        }
    }

    /// <summary>
    /// 带着转场特效的载体打包失败：不带它重新打包（另起包名，失败的那份没加载过任何包，不会重复加载）。
    /// 已经丢过、没有游戏目录就返回 false（调用方按失败处理）。
    /// </summary>
    private static bool DropHolder(string why)
    {
        if (holderDropped || GameDir == null)
        {
            return false;
        }
        holderDropped = true;
        GodhomePlugin.Log.LogWarning($"[Godhome] 前作连战转场特效的载体打包失败，不带它重新打包（前作神居照常用，转场用丝之歌的淡入淡出） / repacking without the hk1 battle transitions holder: {why}");
        try
        {
            RepairMarked(GameDir);
            Begin(GameDir, PackName + "-scenes", withHolder: false);
            return true;
        }
        catch (Exception e)
        {
            Fail("重新打包出错 / repack without the holder failed to start: " + e.GetBaseException().Message);
            return true;
        }
    }

    /// <summary>开始加载连战转场特效的载体（打包好以后）。用不了返回 null。句柄一直留着（放掉的话包会卸载，特效的图和声音跟着没了）。</summary>
    internal static AsyncOperationHandle<GameObject>? LoadTransitionsHolder() =>
        usingOfflineCache ? LoadCachedHolder(cachedTransitionsKey, "battle transitions") : LoadHolder(transitionsAsset, "battle transitions");

    internal static AsyncOperationHandle<GameObject>? LoadBindingsHolder() =>
        usingOfflineCache ? LoadCachedHolder(cachedBindingsKey, "binding effects") : LoadHolder(bindingsAsset, "binding effects");

    private static AsyncOperationHandle<GameObject>? LoadCachedHolder(string? key, string name)
    {
        if (Failed || cachedCatalogHandle == null || string.IsNullOrEmpty(key))
        {
            return null;
        }
        try
        {
            holderLoaded = true;
            return LoadAssetFromCatalog(cachedCatalogHandle, key);
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 前作缓存特效加载不了 / cached hk1 {name} failed to load: {e.GetBaseException().Message}");
            return null;
        }
    }

    private static AsyncOperationHandle<GameObject>? LoadHolder(object? asset, string name)
    {
        if (Failed || asset == null)
        {
            return null;
        }
        try
        {
            holderLoaded = true;
            return LoadAsset(asset);
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 前作特效加载不了 / hk1 {name} failed to load: {e.GetBaseException().Message}");
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle<UnityEngine.GameObject> LoadAsset(object ra) => ((RepackedAsset)ra).Load();

    private static readonly AccessTools.FieldRef<ActionData, List<Object>> UnityObjects = AccessTools.FieldRefAccess<ActionData, List<Object>>("unityObjectParams");
    private static readonly AccessTools.FieldRef<ActionData, List<FsmGameObject>> FsmGameObjects = AccessTools.FieldRefAccess<ActionData, List<FsmGameObject>>("fsmGameObjectParams");

    /// <summary>从载体的 FSM 序列化参数取预制体，无需实例化场景对象。</summary>
    internal static GameObject? FindPrefab(GameObject holder, string name, out string where)
    {
        where = "";
        foreach (PlayMakerFSM pm in holder.GetComponentsInChildren<PlayMakerFSM>(true))
        {
            Fsm? f = pm.FsmTemplate != null ? pm.FsmTemplate.fsm : pm.Fsm;
            if (f?.States == null)
            {
                continue;
            }
            foreach (FsmState st in f.States)
            {
                ActionData? ad = st?.ActionData;
                if (ad == null)
                {
                    continue;
                }
                GameObject? go = UnityObjects(ad)?.OfType<GameObject>().FirstOrDefault(o => o != null && o.name == name)
                    ?? FsmGameObjects(ad)?.Select(v => v?.Value).FirstOrDefault(o => o != null && o.name == name);
                if (go != null)
                {
                    where = $"{pm.name} / {f.Name} / {st!.Name}";
                    return go;
                }
            }
        }
        return null;
    }

    /// <summary>这个场景是不是前作的、在这份包里。</summary>
    internal static bool Has(string scene) => requested.ContainsKey(scene);

    /// <summary>
    /// 场景的位置（第一次要等打包完成：后台已经在打，这里会阻塞到打完）。用不了返回 null（之后都返回 null）。
    /// </summary>
    internal static IResourceLocation? Locate(string scene)
    {
        if (located.TryGetValue(scene, out IResourceLocation? loc))
        {
            return loc;
        }
        if (Failed || failedScenes.Contains(scene) || (assets == null && cachedCatalogHandle == null) || !requested.TryGetValue(scene, out object? rs))
        {
            return null;
        }
        try
        {
            loc = usingOfflineCache ? LocateFromCatalog(cachedCatalogHandle!, (string)rs) : LocateScene(rs);
            CheckBundles(loc);
            located[scene] = loc;
            TryWritePlatformSidecar();
            return loc;
        }
        catch (Exception e) when (usingOfflineCache && offlineLeft.Count > 0 && !Hk1Lobby.Active && !holderLoaded)
        {
            // 前作不在、没法重新打包，但还有别的缓存：大厅还没定下来，换一份试。
            GodhomePlugin.Log.LogWarning($"[Godhome] 这份前作缓存坏了，换一份 / this hk1 cache is damaged, trying another one: {e.GetBaseException().Message}");
            if (BeginNextOfflineCache())
            {
                return Locate(scene);
            }
            Fail($"前作缓存都用不了 / none of the hk1 caches work: {e.GetBaseException().Message}");
            return null;
        }
        catch (Exception e) when (!usingOfflineCache && repairs < 2 && !Hk1Lobby.Active && !holderLoaded && GameDir != null
            && (e is InvalidDataException || CatalogDamaged(GameDir)))
        {
            // 缓存坏了、前作还在，大厅也还没定下来（没加载过任何包）：让插件把我们这份重新打包，接着用。
            repairs++;
            GodhomePlugin.Log.LogWarning($"[Godhome] 前作缓存坏了，重新打包 / the hk1 cache is damaged, repacking: {e.GetBaseException().Message}");
            try
            {
                List<string> bad = DamagedBundles();
                DisposeQuietly(assets);
                assets = null;
                ForgetPack(GameDir, bad);
                Begin(GameDir, CurrentPack, withHolder: !holderDropped);
            }
            catch (Exception e2)
            {
                Fail("重新打包出错 / repacking the damaged cache failed to start: " + e2.GetBaseException().Message);
                return null;
            }
            return Locate(scene);
        }
        catch (Exception e)
        {
            string why = $"找不到 {scene} 的位置 / locating {scene} failed: {e.GetBaseException().Message}";
            if (!usingOfflineCache && transitionsAsset != null && located.Count == 0 && !holderLoaded && DropHolder(why))
            {
                // 不带载体的这份从头来一遍：它也可能是一份坏了的旧缓存，要照样检查、照样修（载体只丢一次，不会一直转）。
                return Locate(scene);
            }
            // 可选场景（温泉 GG_Spa / 蓝血房 GG_Blue_Room）在核心大厅已就位后定位失败：仅标记该场景失败，避免连累已正常使用的前作大厅与束缚台。
            if (located.Count > 0 && scene is Hk1Lobby.Spa or Hk1Lobby.BlueRoom)
            {
                failedScenes.Add(scene);
                if (e is InvalidDataException && !usingOfflineCache && GameDir != null)
                {
                    // 这次只关这一间，做个记号，下次启动时重新打包。请求记录先留着：
                    // 下次启动前把前作卸载了的话，这份缓存别的房间还能接着用（Codex 复审 0.27.3 #2）。
                    try
                    {
                        MarkForRepair(GameDir, DamagedBundles());
                    }
                    catch (Exception e3)
                    {
                        GodhomePlugin.Log.LogWarning($"[Godhome] 坏了的前作缓存删不掉记录 / could not mark the damaged hk1 cache for repacking: {e3.Message}");
                    }
                }
                GodhomePlugin.Log.LogWarning($"[Godhome] 前作可选场景 {scene} 不可用，仅对该场景降级 / optional hk1 scene {scene} failed; keeping hub active: {why}");
                return null;
            }
            Fail(why);
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IResourceLocation LocateScene(object rs) => ((RepackedScene)rs).Locate();

    private static readonly HashSet<string> checkedBundles = new(StringComparer.Ordinal);

    /// <summary>
    /// 这个场景要用的包（它自己的和依赖的）都在、都是完整的，不然抛 InvalidDataException。
    /// 少了或截断了的包要到转场途中才加载失败，那时游戏的转场流程已经走了一半，停在黑屏里。
    /// </summary>
    private static void CheckBundles(IResourceLocation scene)
    {
        foreach (string path in RepackedBundles(scene))
        {
            if (checkedBundles.Contains(path))
            {
                continue;
            }
            if (BundleProblem(path, out string? unreadable) is string problem)
            {
                throw new InvalidDataException(problem);
            }
            if (unreadable != null)
            {
                if (usingOfflineCache && offlineLeft.Count > 0 && !Hk1Lobby.Active && !holderLoaded)
                {
                    // 还有别的缓存可以换：换一份，不碰这一份。
                    throw new IOException(unreadable);
                }
                GodhomePlugin.Log.LogWarning($"[Godhome] {unreadable}，没有检查 / not checked");
            }
            checkedBundles.Add(path);
        }
    }

    /// <summary>这个场景要用的、重新打包出来的包的路径。丝之歌自己的包不算，那些归游戏管。</summary>
    private static List<string> RepackedBundles(IResourceLocation scene)
    {
        var list = new List<string>();
        string? cacheRoot = GetRepackerCacheDir();
        if (string.IsNullOrEmpty(cacheRoot))
        {
            return list;
        }
        string root = Path.GetFullPath(cacheRoot) + Path.DirectorySeparatorChar;
        var seen = new HashSet<IResourceLocation>();
        var todo = new Stack<IResourceLocation>();
        todo.Push(scene);
        while (todo.Count > 0)
        {
            IResourceLocation loc = todo.Pop();
            if (loc == null || !seen.Add(loc))
            {
                continue;
            }
            foreach (IResourceLocation dep in loc.Dependencies ?? Array.Empty<IResourceLocation>())
            {
                todo.Push(dep);
            }
            string id = loc.InternalId ?? "";
            if (!id.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase) || id.Contains("://", StringComparison.Ordinal))
            {
                continue;
            }
            string path = Path.GetFullPath(id);
            if (path.StartsWith(root, Hk1Probe.IsCaseInsensitiveFileSystem ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                list.Add(path);
            }
        }
        return list;
    }

    /// <summary>
    /// 这个包哪里坏了，好的返回 null。包的文件头里写着整个文件多长（UnityFS：标识、格式号、两段版本字串，然后是 8 字节的大小），
    /// 和实际长度对一下就知道，不用整个读。
    /// 读不了（被别的程序占着、没有权限）不等于坏了：等一小会儿再试，还读不了就先当它是好的，真加载不了时转场那边会退回来（Codex 审查 0.27.3 #6）。
    /// </summary>
    private static string? BundleProblem(string path, out string? unreadable)
    {
        unreadable = null;
        string name = Path.GetFileName(path);
        while (true)
        {
            if (!File.Exists(path))
            {
                return $"缺少 {name} / {name} is missing";
            }
            try
            {
                long declared = ReadDeclaredSize(path, out long actual);
                return declared == actual ? null : $"{name} 不完整 / {name} is incomplete: {actual} / {declared}";
            }
            catch (EndOfStreamException)
            {
                return $"{name} 不完整 / {name} is incomplete";
            }
            catch (Exception e)
            {
                if (busyWaits < 5)
                {
                    busyWaits++;
                    Thread.Sleep(100);
                    continue;
                }
                unreadable = $"{name} 现在读不了 / {name} cannot be read right now: {e.Message}";
                return null;
            }
        }
    }

    /// <summary>为读不了的包一共等过几次（每次 0.1 秒，这次游戏里最多 5 次，不让标题画面卡太久）。</summary>
    private static int busyWaits;

    /// <summary>文件头里写的长度；不是 UnityFS 的包返回 -1。</summary>
    private static long ReadDeclaredSize(string path, out long actual)
    {
        using FileStream fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        actual = fs.Length;
        using var reader = new BinaryReader(fs);
        foreach (char c in "UnityFS\0")
        {
            if (reader.ReadByte() != c)
            {
                return -1;
            }
        }
        reader.ReadUInt32();
        for (int i = 0; i < 2; i++)
        {
            while (reader.ReadByte() != 0)
            {
            }
        }
        long declared = 0;
        for (int i = 0; i < 8; i++)
        {
            declared = (declared << 8) | reader.ReadByte();
        }
        return declared;
    }

    /// <summary>我们的五个场景要用的包里，还在、但是不完整的（少了的插件自己会补）。</summary>
    private static List<string> DamagedBundles()
    {
        var bad = new HashSet<string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, object> kv in requested)
        {
            try
            {
                foreach (string path in RepackedBundles(LocateScene(kv.Value)))
                {
                    if (File.Exists(path) && BundleProblem(path, out _) != null)
                    {
                        bad.Add(path);
                    }
                }
            }
            catch (Exception)
            {
                // 目录坏了、这个场景找不到：没有清单可查，插件重新打包时会补上。
            }
        }
        return bad.ToList();
    }

    private static string CurrentPack => holderDropped ? PackName + "-scenes" : PackName;

    /// <summary>这个前作的缓存目录（按指纹里记的来源目录认）。没有返回 null。</summary>
    private static string? OurPackDir(string gameDir)
    {
        string? cacheRoot = GetRepackerCacheDir();
        if (string.IsNullOrEmpty(cacheRoot) || !Directory.Exists(cacheRoot))
        {
            return null;
        }
        string expected = Path.GetFullPath(gameDir);
        StringComparison cmp = Hk1Probe.IsCaseInsensitiveFileSystem ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (string subDir in Directory.GetDirectories(cacheRoot))
        {
            try
            {
                string fp = Path.Combine(subDir, "fingerprint");
                if (File.Exists(fp) && File.ReadLines(fp).Skip(1).FirstOrDefault() is string src && string.Equals(src.Trim(), expected, cmp))
                {
                    return subDir;
                }
            }
            catch (Exception)
            {
                // 别的目录读不了，不影响找自己的。
            }
        }
        return null;
    }

    /// <summary>
    /// 让插件把我们这份重新打包：删掉坏的包和我们自己的请求记录。插件没看到请求记录就重打这一份，缺的依赖包一起补。
    /// 这个目录是所有用 UnitySceneRepacker 的模组共用的：不能删 fingerprint，那样插件会清空整个目录，别的模组的包也没了（Codex 审查 0.27.3 #3）。
    /// </summary>
    private static void ForgetPack(string gameDir, List<string> damaged)
    {
        checkedBundles.Clear();
        foreach (string path in damaged)
        {
            File.Delete(path);
        }
        if (OurPackDir(gameDir) is string dir)
        {
            File.Delete(Path.Combine(dir, CurrentPack + ".requests.json"));
            File.Delete(Path.Combine(dir, CurrentPack + RepairMarkSuffix));
        }
    }

    /// <summary>
    /// 插件说打包好了、目录却用不了：是目录文件坏了。打包本身失败的不算（那时没有请求记录，去掉载体再试），
    /// 目录文件只是现在读不了（被别的程序占着）的也不算，重新打包会写不进去，反而丢了好的缓存（Codex 复审 0.27.3 #3）。
    /// </summary>
    private static bool CatalogDamaged(string gameDir)
    {
        if (OurPackDir(gameDir) is not string dir || !File.Exists(Path.Combine(dir, CurrentPack + ".requests.json")))
        {
            return false;
        }
        string catalog = Path.Combine(dir, CurrentPack + ".catalog.bin");
        if (!File.Exists(catalog))
        {
            return true;
        }
        try
        {
            using FileStream fs = File.Open(catalog, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>可选房间坏了：删掉坏的包、做个记号，这份缓存先接着用。</summary>
    private static void MarkForRepair(string gameDir, List<string> damaged)
    {
        if (OurPackDir(gameDir) is string dir)
        {
            File.WriteAllText(Path.Combine(dir, CurrentPack + RepairMarkSuffix), "");
        }
        foreach (string path in damaged)
        {
            File.Delete(path);
        }
    }

    /// <summary>上次做过记号的：让插件这次重新打包。</summary>
    private static void RepairMarked(string gameDir)
    {
        try
        {
            if (OurPackDir(gameDir) is string dir && File.Exists(Path.Combine(dir, CurrentPack + RepairMarkSuffix)))
            {
                GodhomePlugin.Log.LogInfo("[Godhome] 上次发现前作缓存里有房间坏了，重新打包 / a damaged hk1 room was found last time, repacking");
                ForgetPack(gameDir, new List<string>());
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 坏了的前作缓存没能重新打包 / could not repack the damaged hk1 cache: {e.Message}");
        }
    }

    /// <summary>试验（Hk1Probe）共用这份包里的场景（同一批依赖包不能加载两次）。不在这份包里返回 null。</summary>
    internal static object? SharedScene(string scene) => !usingOfflineCache && requested.TryGetValue(scene, out object? rs) ? rs : null;

    /// <summary>运行中发现用不了（场景进不去）：之后都当成失败。</summary>
    internal static void MarkFailed(string why) => Fail(why);

    /// <summary>运行中发现某个可选场景（温泉）进不去：只把这一个当成失败，Locate 之后都返回 null，大厅照常用。</summary>
    internal static void MarkSceneFailed(string scene, string why)
    {
        located.Remove(scene);
        if (failedScenes.Add(scene))
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 前作可选场景 {scene} 进不去，之后不再用它 / optional hk1 scene {scene} could not be entered; not using it again: {why}");
        }
    }

    private static void Fail(string why)
    {
        Failed = true;
        Failure = why;
        ReleaseCatalogQuietly(cachedCatalogHandle);
        cachedCatalogHandle = null;
        usingOfflineCache = false;
        requested.Clear();
        transitionsAsset = null;
        bindingsAsset = null;
        cachedTransitionsKey = null;
        cachedBindingsKey = null;
        GodhomePlugin.Log.LogWarning($"[Godhome] 前作神居用不了，用织忆圣所 / hk1 godhome unavailable, using the Loom sanctum: {why}");
    }
}
