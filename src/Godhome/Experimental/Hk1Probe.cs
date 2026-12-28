using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Bootstrap;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using UnitySceneRepacker;
using Object = UnityEngine.Object;

namespace Godhome;

/// <summary>
/// [Godhome] 试验（配置 Debug.Hk1Probe）：前作（空洞骑士，装在本机）的神居场景能不能在丝之歌里直接加载。
/// 用 UnitySceneRepacker（jakobhellermann）把前作的场景文件重新打包成丝之歌能读的包（第一次要打包，结果缓存在
/// BepInEx\cache\unity-scene-repacker），叠加加载进来，然后：
/// 1. 记下场景里有什么：物体、组件（哪些脚本绑到了丝之歌的同名类、哪些丢了）、着色器、FSM、加载时的报错；
/// 2. 关掉前作的门（碰到会让游戏去读前作的场景名），把别的场景先藏起来，把大黄蜂放到前作场景里走几个点截图；
/// 3. 卸掉，再试下一个。
/// 只读前作的游戏文件，不改。结果写进 BepInEx\Godhome\hk1probe-*.md，截图在 shots\hk1-*。
/// </summary>
internal static class Hk1Probe
{
    internal const string RepackerId = "io.github.jakobhellermann.unityscenerepacker";

    internal static bool Running { get; private set; }

    /// <summary>UnitySceneRepacker 插件装了没有（没装就不碰它的类型）。</summary>
    internal static bool Available => Chainloader.PluginInfos.ContainsKey(RepackerId);

    /// <summary>当前文件系统默认是否大小写不敏感（Windows 与 macOS APFS 默认均不区分大小写）。</summary>
    internal static bool IsCaseInsensitiveFileSystem =>
        Path.DirectorySeparatorChar == '\\' || Application.platform is RuntimePlatform.OSXPlayer or RuntimePlatform.OSXEditor;

    /// <summary>找前作的安装目录：配置 → 和丝之歌同一个 steamapps/common → 本机 Steam 库（Windows 注册表与各盘 / macOS / Linux Flatpak &amp; Snap）。返回归一化后的安装根目录。</summary>
    internal static string? FindGame() => FindGame(out _);

    /// <summary>找前作的安装目录；若所有候选目录都因版本/平台不兼容被跳过，通过 lastRejectReason 返回第一条有意义的拒绝原因。</summary>
    internal static string? FindGame(out string? lastRejectReason)
    {
        lastRejectReason = null;
        var cands = new List<string>();
        string cfg = GodhomeConfig.Hk1GameDir.Value?.Trim().Trim('"') ?? "";
        if (cfg.Length > 0)
        {
            cands.Add(cfg);
        }
        try
        {
            // Windows/Linux 的 Application.dataPath 是 .../<Game>/<Game>_Data，macOS 是 .../<Game>/<Game>.app/Contents。
            string? gameDir = Path.GetDirectoryName(Application.dataPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (gameDir != null && gameDir.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            {
                gameDir = Path.GetDirectoryName(gameDir);
            }
            string? common = gameDir != null ? Path.GetDirectoryName(gameDir) : null;
            if (common != null)
            {
                cands.Add(Path.Combine(common, "Hollow Knight"));
            }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home))
            {
                home = Environment.GetEnvironmentVariable("HOME") ?? "";
            }
            if (home.Length > 0)
            {
                AddSteamApps(cands, Path.Combine(home, "Library", "Application Support", "Steam", "steamapps"));
                AddSteamApps(cands, Path.Combine(home, ".local", "share", "Steam", "steamapps"));
                AddSteamApps(cands, Path.Combine(home, ".steam", "steam", "steamapps"));
                AddSteamApps(cands, Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam", "steamapps"));
                AddSteamApps(cands, Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam", "steamapps"));
                string userApps = Path.Combine(home, "Applications");
                if (Directory.Exists(userApps))
                {
                    cands.Add(Path.Combine(userApps, "Hollow Knight"));
                    cands.Add(Path.Combine(userApps, "hollow_knight.app"));
                    cands.Add(Path.Combine(userApps, "Hollow Knight.app"));
                }
            }
            if (Directory.Exists("/Applications"))
            {
                cands.Add("/Applications/Hollow Knight");
                cands.Add("/Applications/hollow_knight.app");
                cands.Add("/Applications/Hollow Knight.app");
            }
            AddWindowsSteamFromRegistry(cands);
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if ((d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) || !d.IsReady)
                    {
                        continue;
                    }
                    string root = d.RootDirectory.FullName;
                    foreach (string lib in new[]
                    {
                        "SteamLibrary",
                        "Steam",
                        Path.Combine("Games", "Steam"),
                        Path.Combine("Program Files (x86)", "Steam"),
                        Path.Combine("Program Files", "Steam"),
                    })
                    {
                        AddSteamApps(cands, Path.Combine(root, lib, "steamapps"));
                    }
                    cands.Add(Path.Combine(root, "XboxGames", "Hollow Knight", "Content"));
                }
                catch (Exception)
                {
                    // 单个盘不可读时跳过，不影响其他盘。
                }
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 找前作目录出错 / looking for Hollow Knight failed: {e.Message}");
        }
        var seen = new HashSet<string>(IsCaseInsensitiveFileSystem ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string c in cands)
        {
            string key = c;
            try
            {
                if (!string.IsNullOrWhiteSpace(c))
                {
                    key = Path.GetFullPath(c.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
            }
            catch (Exception)
            {
                // 路径非法时留给后续校验忽略。
            }
            if (!seen.Add(key))
            {
                continue;
            }
            if (TryResolveHk1GameDir(c, out string normalized, out string? rejectReason))
            {
                return normalized;
            }
            if (rejectReason != null)
            {
                lastRejectReason ??= rejectReason;
                GodhomePlugin.Log.LogWarning($"[Godhome] 跳过不兼容的前作目录 {c} / skipping incompatible Hollow Knight install {c}: {rejectReason}");
            }
        }
        return null;
    }

    private static void AddWindowsSteamFromRegistry(List<string> cands)
    {
        if (Path.DirectorySeparatorChar != '\\')
        {
            return;
        }
        try
        {
            Type? reg = Type.GetType("Microsoft.Win32.Registry, mscorlib") ?? Type.GetType("Microsoft.Win32.Registry");
            MethodInfo? getVal = reg?.GetMethod("GetValue", new[] { typeof(string), typeof(string), typeof(object) });
            if (getVal == null)
            {
                return;
            }
            foreach ((string key, string val) in new[]
            {
                (@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
                (@"HKEY_CURRENT_USER\Software\Valve\Steam", "InstallPath"),
                (@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                (@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath"),
            })
            {
                if (getVal.Invoke(null, new object?[] { key, val, null }) is string p && !string.IsNullOrWhiteSpace(p))
                {
                    AddSteamApps(cands, Path.Combine(p.Replace('/', '\\'), "steamapps"));
                }
            }
        }
        catch (Exception)
        {
            // 非 Windows 或受限环境读取注册表失败时静默跳过。
        }
    }

    private static void AddSteamApps(List<string> cands, string apps)
    {
        string actualApps = apps;
        if (!Directory.Exists(actualApps))
        {
            string? parent = Path.GetDirectoryName(apps);
            string alt = parent != null ? Path.Combine(parent, "SteamApps") : "";
            if (!string.IsNullOrEmpty(alt) && Directory.Exists(alt))
            {
                actualApps = alt;
            }
        }
        cands.Add(Path.Combine(actualApps, "common", "Hollow Knight"));
        string vdf = Path.Combine(actualApps, "libraryfolders.vdf");
        if (!File.Exists(vdf))
        {
            return;
        }
        try
        {
            string text = File.ReadAllText(vdf);
            foreach (Match m in Regex.Matches(text, "\"(?:path|[0-9]+)\"\\s+\"((?:[^\"\\\\]|\\\\.)+)\""))
            {
                string raw = m.Groups[1].Value.Replace("\\\\", "\\").Replace("\\\"", "\"");
                if (raw.Length >= 2 && (raw.Contains('/') || raw.Contains('\\')))
                {
                    // 两种拼法只加真的在的。macOS 上去重不分大小写，两种都加的话后一种会被当成重复的丢掉，
                    // 而磁盘可以格式化成区分大小写的（Codex 审查 0.27.3 #8）。
                    bool lower = Directory.Exists(Path.Combine(raw, "steamapps"));
                    if (lower)
                    {
                        cands.Add(Path.Combine(raw, "steamapps", "common", "Hollow Knight"));
                    }
                    if ((!lower || !IsCaseInsensitiveFileSystem) && Directory.Exists(Path.Combine(raw, "SteamApps")))
                    {
                        cands.Add(Path.Combine(raw, "SteamApps", "common", "Hollow Knight"));
                    }
                }
            }
        }
        catch (Exception)
        {
            // 某个库清单读不了就跳过，继续查别的路径。
        }
    }

    private static bool IsHk1AppName(string? name) =>
        string.Equals(name, "hollow_knight.app", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "Hollow Knight.app", StringComparison.OrdinalIgnoreCase);

    private static bool IsHk1DataDirName(string? name) =>
        string.Equals(name, "hollow_knight_Data", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "Hollow Knight_Data", StringComparison.OrdinalIgnoreCase);

    private static string? FindChildDirIgnoreCase(string parent, Func<string, bool> predicate)
    {
        try
        {
            foreach (string d in Directory.EnumerateDirectories(parent))
            {
                if (predicate(Path.GetFileName(d)))
                {
                    return d;
                }
            }
        }
        catch (Exception)
        {
            // 忽略无权限目录。
        }
        return null;
    }

    private static string? FindUnityDataHeaderFile(string dataDir)
    {
        string ggm = Path.Combine(dataDir, "globalgamemanagers");
        if (File.Exists(ggm))
        {
            return ggm;
        }
        string u3d = Path.Combine(dataDir, "data.unity3d");
        if (File.Exists(u3d))
        {
            return u3d;
        }
        return null;
    }

    /// <summary>
    /// 校验目录是不是 Unity 6 版本的前作（空洞骑士）安装目录，并将 .app / *_Data / Contents/Resources/Data 子路径归一化到根目录，
    /// 防止同一安装产生多份百兆级重打包缓存；同时拒绝 Unity 2020/2017 旧版前作（1.5.78 / 1.4.3.2），避免首次进入前作大厅黑屏卡死。
    /// </summary>
    private static bool TryResolveHk1GameDir(string dir, out string normalizedRoot, out string? rejectReason)
    {
        normalizedRoot = "";
        rejectReason = null;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return false;
        }
        string clean = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? dataDir = null;
        string root = clean;

        if (FindChildDirIgnoreCase(clean, IsHk1DataDirName) is string winData && FindUnityDataHeaderFile(winData) != null)
        {
            dataDir = winData;
            root = clean;
        }
        else if (FindChildDirIgnoreCase(clean, IsHk1AppName) is string macApp)
        {
            string d = Path.Combine(macApp, "Contents", "Resources", "Data");
            if (FindUnityDataHeaderFile(d) != null)
            {
                dataDir = d;
                root = clean;
            }
        }
        else if (IsHk1AppName(Path.GetFileName(clean)))
        {
            string d = Path.Combine(clean, "Contents", "Resources", "Data");
            if (FindUnityDataHeaderFile(d) != null)
            {
                dataDir = d;
                string? parent = Path.GetDirectoryName(clean);
                root = parent != null && !string.Equals(parent, "/Applications", StringComparison.OrdinalIgnoreCase) ? parent : clean;
            }
        }
        else if (FindUnityDataHeaderFile(clean) != null && (IsHk1DataDirName(Path.GetFileName(clean)) || IsHk1AppDataDir(clean, out root)))
        {
            dataDir = clean;
            if (IsHk1DataDirName(Path.GetFileName(clean)))
            {
                root = Path.GetDirectoryName(clean) ?? clean;
            }
        }

        if (dataDir == null)
        {
            return false;
        }
        ReadUnityBuildInfo(dataDir, out string? unityVer, out int? targetPlatform);
        if (!string.IsNullOrEmpty(unityVer) && !unityVer!.StartsWith("6000.", StringComparison.Ordinal))
        {
            rejectReason = $"前作引擎版本为 Unity {unityVer}（需要 Unity 6000.x 更新后的空洞骑士，旧版 1.5.78 / 1.4.3.2 无法在丝之歌里加载）/ Hollow Knight Unity version is {unityVer} (requires Unity 6000.x; legacy 1.5.78 / 1.4.3.2 cannot load in Silksong)";
            return false;
        }
        if (!IsPlatformCompatible(root, dataDir, targetPlatform, out rejectReason))
        {
            return false;
        }
        normalizedRoot = Path.GetFullPath(root);
        return true;
    }

    // UnityEditor.BuildTarget 常用桌面平台枚举值（写入在 globalgamemanagers 的 unityVersion 之后）。
    private const int BuildTargetOsx = 2;
    private const int BuildTargetWindows = 5;
    private const int BuildTargetLinux = 17;
    private const int BuildTargetWindows64 = 19;
    private const int BuildTargetLinux64 = 24;
    private const int BuildTargetLinuxUniversal = 25;

    /// <summary>
    /// 校验前作（空洞骑士）的构建平台是否与当前丝之歌运行时一致。
    /// 跨平台混用（例如 Linux 原生版丝之歌加载 Proton/Windows 版空洞骑士）时，前作资产包缺少当前图形后端对应的着色器字节码
    /// （如 OpenGL Core platform 15 / Metal），会导致整个前作神居及转场遮罩渲染成一整屏洋红。
    /// </summary>
    private static bool IsPlatformCompatible(string root, string dataDir, int? targetPlatform, out string? rejectReason)
    {
        rejectReason = null;
        RuntimePlatform current = Application.platform;
        if (current is not (RuntimePlatform.WindowsPlayer or RuntimePlatform.LinuxPlayer or RuntimePlatform.OSXPlayer))
        {
            return true;
        }

        string currentLabel = current switch
        {
            RuntimePlatform.WindowsPlayer => "Windows",
            RuntimePlatform.LinuxPlayer => "Linux",
            RuntimePlatform.OSXPlayer => "macOS",
            _ => current.ToString(),
        };

        if (targetPlatform.HasValue)
        {
            int tp = targetPlatform.Value;
            // 不认识的平台值（例如商店版可能用的 WSAPlayer）说明不了着色器合不合用：不拒绝，照以前那样试。
            if (tp is not (BuildTargetOsx or BuildTargetWindows or BuildTargetWindows64 or BuildTargetLinux or BuildTargetLinux64 or BuildTargetLinuxUniversal))
            {
                return true;
            }
            bool ok = current switch
            {
                RuntimePlatform.WindowsPlayer => tp is BuildTargetWindows or BuildTargetWindows64,
                RuntimePlatform.LinuxPlayer => tp is BuildTargetLinux or BuildTargetLinux64 or BuildTargetLinuxUniversal,
                RuntimePlatform.OSXPlayer => tp == BuildTargetOsx,
                _ => true,
            };
            if (!ok)
            {
                string hk1Label = tp switch
                {
                    BuildTargetOsx => "macOS",
                    BuildTargetWindows or BuildTargetWindows64 => "Windows",
                    BuildTargetLinux or BuildTargetLinux64 or BuildTargetLinuxUniversal => "Linux",
                    _ => $"targetPlatform={tp}",
                };
                rejectReason = $"平台不匹配：当前丝之歌为 {currentLabel} 版，但前作是 {hk1Label} 版（targetPlatform={tp}），着色器不兼容（会导致画面洋红）；请将《空洞骑士》切为 {currentLabel} 原生版或保持使用织忆圣所 / platform mismatch: Silksong is {currentLabel}, but Hollow Knight is {hk1Label} (targetPlatform={tp}) whose shaders are incompatible (causes magenta rendering); switch Hollow Knight to the {currentLabel} build or use the Loom sanctum";
                return false;
            }
            return true;
        }

        // data.unity3d 等未能直接读到 targetPlatform 时，按目录结构与二进制特征兜底。
        bool isApp = IsHk1AppDataDir(dataDir, out _);
        bool hasWinBin = File.Exists(Path.Combine(root, "hollow_knight.exe")) || File.Exists(Path.Combine(root, "UnityPlayer.dll"));
        bool hasLinuxBin = File.Exists(Path.Combine(root, "hollow_knight.x86_64")) || File.Exists(Path.Combine(root, "UnityPlayer.so"));
        string? detected = current switch
        {
            RuntimePlatform.OSXPlayer when !isApp => hasWinBin ? "Windows" : hasLinuxBin ? "Linux" : "non-macOS",
            RuntimePlatform.LinuxPlayer when isApp => "macOS",
            RuntimePlatform.LinuxPlayer when hasWinBin && !hasLinuxBin => "Windows",
            RuntimePlatform.WindowsPlayer when isApp => "macOS",
            RuntimePlatform.WindowsPlayer when hasLinuxBin && !hasWinBin => "Linux",
            _ => null,
        };
        if (detected != null)
        {
            rejectReason = $"平台不匹配：当前丝之歌为 {currentLabel} 版，但前作目录像是 {detected} 版，着色器不兼容；请将《空洞骑士》切为 {currentLabel} 原生版或保持使用织忆圣所 / platform mismatch: Silksong is {currentLabel}, but Hollow Knight appears to be {detected} whose shaders are incompatible; switch Hollow Knight to the {currentLabel} build or use the Loom sanctum";
            return false;
        }
        return true;
    }

    private static bool IsHk1AppDataDir(string dir, out string normalizedRoot)
    {
        normalizedRoot = dir;
        if (!string.Equals(Path.GetFileName(dir), "Data", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string? res = Path.GetDirectoryName(dir);
        if (res == null || !string.Equals(Path.GetFileName(res), "Resources", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string? contents = Path.GetDirectoryName(res);
        if (contents == null || !string.Equals(Path.GetFileName(contents), "Contents", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string? app = Path.GetDirectoryName(contents);
        if (app == null || !IsHk1AppName(Path.GetFileName(app)))
        {
            return false;
        }
        string? parent = Path.GetDirectoryName(app);
        normalizedRoot = parent != null && !string.Equals(parent, "/Applications", StringComparison.OrdinalIgnoreCase) ? parent : app;
        return true;
    }

    /// <summary>从 globalgamemanagers 或 data.unity3d 文件头读取 Unity 版本字符串（例如 6000.0.61f1 或 2020.2.2f1）。读不到返回 null。</summary>
    internal static string? ReadUnityVersion(string dataDir)
    {
        ReadUnityBuildInfo(dataDir, out string? version, out _);
        return version;
    }

    /// <summary>从 globalgamemanagers 或 data.unity3d 文件头读取 Unity 版本字符串与目标平台（BuildTarget）。</summary>
    internal static void ReadUnityBuildInfo(string dataDir, out string? version, out int? targetPlatform)
    {
        version = null;
        targetPlatform = null;
        try
        {
            string ggm = Path.Combine(dataDir, "globalgamemanagers");
            if (File.Exists(ggm))
            {
                using FileStream fs = File.OpenRead(ggm);
                byte[] buf = new byte[128];
                int n = fs.Read(buf, 0, buf.Length);
                if (n >= 24)
                {
                    uint fmt = ((uint)buf[8] << 24) | ((uint)buf[9] << 16) | ((uint)buf[10] << 8) | buf[11];
                    bool bigEndian = buf[16] != 0;
                    int offset = fmt >= 22 ? 48 : 20;
                    if (offset < n)
                    {
                        int end = Array.IndexOf(buf, (byte)0, offset, n - offset);
                        if (end > offset)
                        {
                            string ver = Encoding.ASCII.GetString(buf, offset, end - offset);
                            if (ver.Length >= 4 && char.IsDigit(ver[0]))
                            {
                                version = ver;
                                if (fmt >= 8 && end + 5 <= n)
                                {
                                    int tpOffset = end + 1;
                                    targetPlatform = bigEndian
                                        ? (buf[tpOffset] << 24) | (buf[tpOffset + 1] << 16) | (buf[tpOffset + 2] << 8) | buf[tpOffset + 3]
                                        : buf[tpOffset] | (buf[tpOffset + 1] << 8) | (buf[tpOffset + 2] << 16) | (buf[tpOffset + 3] << 24);
                                }
                                return;
                            }
                        }
                    }
                }
            }
            string u3d = Path.Combine(dataDir, "data.unity3d");
            if (File.Exists(u3d))
            {
                using FileStream fs = File.OpenRead(u3d);
                byte[] buf = new byte[128];
                int n = fs.Read(buf, 0, buf.Length);
                if (n > 20 && Encoding.ASCII.GetString(buf, 0, 7) == "UnityFS")
                {
                    int p = Array.IndexOf(buf, (byte)0, 0, n);
                    if (p > 0 && p + 5 < n)
                    {
                        int p2 = Array.IndexOf(buf, (byte)0, p + 5, n - (p + 5));
                        if (p2 > 0 && p2 + 1 < n)
                        {
                            int p3 = Array.IndexOf(buf, (byte)0, p2 + 1, n - (p2 + 1));
                            if (p3 > p2 + 1)
                            {
                                string ver = Encoding.ASCII.GetString(buf, p2 + 1, p3 - (p2 + 1));
                                if (ver.Length >= 4 && char.IsDigit(ver[0]))
                                {
                                    version = ver;
                                    return;
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception)
        {
            // 文件头不可读时交给后续打包器兜底。
        }
    }

    internal static IEnumerator Run(DebugTools host)
    {
        Running = true;
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string dir = Path.Combine(Paths.BepInExRootPath, "Godhome", "shots", "hk1-" + stamp);
        Directory.CreateDirectory(dir);
        var lines = new List<string> { $"# 前作场景试验 / HK1 scene probe {stamp}", "", $"- 版本 / version: {GodhomePlugin.Version}" };
        void Log(string s)
        {
            lines.Add("- " + s);
            GodhomePlugin.Log.LogInfo("[Godhome] 前作试验 / hk1 probe: " + s);
        }
        var logs = new List<(LogType Type, string Msg, string Stack)>();
        void OnLog(string msg, string st, LogType type)
        {
            if (type != LogType.Log)
            {
                lock (logs)
                {
                    logs.Add((type, msg, st));
                }
            }
        }
        Application.logMessageReceivedThreaded += OnLog;
        var hidden = new List<Component>();
        // 迭代器里的变量会变成编译器生成类的字段：这里只能放 object，UnitySceneRepacker 的类型只在下面的 NoInlining 方法里出现（见 OpenAssets）。
        object? assets = null;
        int k = 0;
        try
        {
            HeroController hero = HeroController.instance;
            // 坐在长椅上先起身。
            float until = Time.unscaledTime + 15f;
            while (Time.unscaledTime < until && (PlayerData.instance.atBench || !hero.acceptingInput))
            {
                if (PlayerData.instance.atBench)
                {
                    PlayMakerFSM? bench = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None).FirstOrDefault(f => f != null && f.FsmName == "Bench Control");
                    bench?.SendEvent("GET UP");
                }
                yield return new WaitForSecondsRealtime(0.5f);
            }
            Log($"起身 / standing: atBench={PlayerData.instance.atBench} acceptingInput={hero.acceptingInput}");

            string? game = FindGame();
            Log($"前作目录 / HK1 dir: {game ?? "没找到 / not found"}");
            if (game == null)
            {
                yield break;
            }
            // 场景名后可以写 @入口门（原生转场用），如 GG_Workshop@left1。
            var entries = GodhomeConfig.DebugHk1Probe.Value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.Split('@')).Select(p => (Name: p[0], Gate: p.Length > 1 ? p[1] : "left1")).ToList();
            string mode = GodhomeConfig.DebugHk1ProbeMode.Value?.Trim().ToLowerInvariant() ?? "additive";
            bool additive = mode is "additive" or "both" or "";
            bool native = mode is "native" or "both";
            if (native && !Hk1Gate.Remapped)
            {
                Log("警告：SceneManager 未改绑，跳过原生转场 / warning: SceneManager not remapped, disabling native mode");
                native = false;
            }
            Log($"方式 / mode: {mode}（叠加 / additive={additive}，原生转场 / native={native}）");
            // 优先复用 Hk1Assets 已准备好的场景句柄（避免同一批 deps/*.bundle 被两份 RepackedAssets 重复加载碰撞）。
            var reqs = new List<(string Name, string Gate, object Scene)>();
            var needOwn = new List<(string Name, string Gate)>();
            foreach ((string Name, string Gate) e in entries)
            {
                object? shared = !Hk1Assets.Failed ? Hk1Assets.SharedScene(e.Name) : null;
                if (shared != null)
                {
                    reqs.Add((e.Name, e.Gate, shared));
                }
                else
                {
                    needOwn.Add(e);
                }
            }
            var sw = Stopwatch.StartNew();
            if (needOwn.Count > 0)
            {
                assets = OpenAssets(game, Hk1Assets.PackName + "-probe");
                foreach ((string Name, string Gate) e in needOwn)
                {
                    reqs.Add((e.Name, e.Gate, RequestScene(assets, e.Name)));
                }
                PrepareAssets(assets);
            }
            foreach ((string name, string _, object rs) in reqs)
            {
                if (!additive)
                {
                    break;
                }
                int logStart;
                lock (logs)
                {
                    logStart = logs.Count;
                }
                double t0 = sw.Elapsed.TotalSeconds;
                AsyncOperationHandle<SceneInstance> h;
                try
                {
                    h = LoadScene(rs, LoadSceneMode.Additive);
                }
                catch (Exception e)
                {
                    Log($"{name}: 开始加载就出错 / load threw: {e}");
                    continue;
                }
                until = Time.unscaledTime + 600f;
                while (!h.IsDone && Time.unscaledTime < until)
                {
                    yield return null;
                }
                if (!h.IsDone || h.Status != AsyncOperationStatus.Succeeded)
                {
                    Log($"{name}: 加载失败 / load failed: done={h.IsDone} status={h.Status} {h.OperationException}");
                    continue;
                }
                Scene sc = h.Result.Scene;
                Log($"{name}: 加载好 / loaded in {sw.Elapsed.TotalSeconds - t0:0.0}s（从开始算 / since start {sw.Elapsed.TotalSeconds:0.0}s）scene={sc.name} valid={sc.IsValid()} roots={sc.rootCount}");
                // 先关掉前作的门：碰到会让游戏去读前作的场景名。
                int tps = 0;
                foreach (TransitionPoint tp in Roots(sc).SelectMany(r => r.GetComponentsInChildren<TransitionPoint>(true)))
                {
                    tp.enabled = false;
                    foreach (Collider2D c in tp.GetComponents<Collider2D>())
                    {
                        c.enabled = false;
                    }
                    tps++;
                }
                Log($"{name}: 关掉的门 / doors disabled: {tps}");
                yield return null;
                yield return null;
                Inventory(sc, name, dir, Log);
                yield return new WaitForSecondsRealtime(1f);
                List<(LogType Type, string Msg, string Stack)> mine;
                lock (logs)
                {
                    mine = logs.Skip(logStart).ToList();
                }
                Log($"{name}: 加载后的日志 / log after load: " + string.Join(", ", mine.GroupBy(l => l.Type).Select(g => $"{g.Key} {g.Count()}")));
                foreach (var g in mine.GroupBy(l => Shorten(l.Msg)).OrderByDescending(g => g.Count()).Take(30))
                {
                    lines.Add($"  - ×{g.Count()} [{g.First().Type}] {g.Key}");
                }
                // 异常的调用栈（每种前 6 行，最多 8 种）。
                foreach (var g in mine.Where(l => l.Type == LogType.Exception).GroupBy(l => Shorten(l.Msg) + " @ " + FirstLines(l.Stack, 6)).Take(8))
                {
                    lines.Add($"  - 异常 / exception ×{g.Count()}: {g.Key}");
                }

                // 只看这个场景：别的场景的渲染器、碰撞体先关掉（物体本身不关，管理器照常跑），大黄蜂放进来走几个点截图。
                hidden = HideOthers(sc);
                Log($"{name}: 关掉别的场景的渲染器和碰撞体 / disabled other scenes' renderers and colliders: {hidden.Count}");
                yield return Tour(sc, name, dir, hero, Log, () => ++k);
                Unhide(hidden);
                AsyncOperationHandle<SceneInstance> u = Addressables.UnloadSceneAsync(h);
                until = Time.unscaledTime + 60f;
                // 卸完以后这个句柄会被自动释放，不能再读它的状态。
                while (u.IsValid() && !u.IsDone && Time.unscaledTime < until)
                {
                    yield return null;
                }
                Log($"{name}: 卸掉 / unloaded: loaded={sc.isLoaded}");
            }
            foreach ((string name, string gate, object rs) in reqs)
            {
                if (!native)
                {
                    break;
                }
                // 入口写成 @- 的只叠加看，不原生进（不知道入口门叫什么）。
                if (gate == "-")
                {
                    continue;
                }
                yield return Native(name, gate, rs, dir, hero, Log, () => ++k);
                hero = HeroController.instance;
            }
        }
        finally
        {
            Hk1Gate.NativeScene = null;
            Application.logMessageReceivedThreaded -= OnLog;
            Unhide(hidden);
            if (assets != null)
            {
                try
                {
                    DisposeAssets(assets);
                }
                catch (Exception e)
                {
                    GodhomePlugin.Log.LogWarning($"[Godhome] 前作试验释放资源包出错 / hk1 probe dispose failed: {e.Message}");
                }
            }
            Running = false;
            try
            {
                string report = Path.Combine(Paths.BepInExRootPath, "Godhome", $"hk1probe-{stamp}.md");
                File.WriteAllText(report, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
                GodhomePlugin.Log.LogInfo($"[Godhome] 前作试验结束 / hk1 probe finished: {report}");
            }
            catch (Exception e)
            {
                GodhomePlugin.Log.LogWarning($"[Godhome] 前作试验写报告出错 / hk1 probe report write failed: {e.Message}");
            }
        }
        if (GodhomeConfig.DebugQuitAfterSelfTest.Value)
        {
            yield return new WaitForSecondsRealtime(5f);
            GodhomePlugin.Log.LogInfo("[Godhome] 前作试验后退出游戏 / quitting after the hk1 probe");
            Application.Quit();
        }
    }

    /// <summary>
    /// 原生转场：把重新打包的场景位置（IResourceLocation）交给游戏自己的转场（SceneLoadInfo.SceneResourceLocation），
    /// 从 gate 门进去，看游戏能不能像进自己的场景一样进前作的场景（镜头、地块图、入口门、场景管理器）；走几个点截图；再回大厅。
    /// </summary>
    private static IEnumerator Native(string name, string gate, object rs, string dir, HeroController hero, Action<string> log, Func<int> next)
    {
        GameManager gm = GameManager.instance;
        ModeController? mc = ModeController.Instance;
        UnityEngine.ResourceManagement.ResourceLocations.IResourceLocation? loc = null;
        try
        {
            loc = LocateScene(rs);
        }
        catch (Exception e)
        {
            log($"{name}: 找不到位置 / locate failed: {e.Message}");
        }
        if (loc == null || mc == null)
        {
            yield break;
        }
        log($"{name}: 原生转场 / native transition → {name}@{gate}（位置 / location {loc.InternalId} provider {loc.ProviderId}）");
        Hk1Gate.NativeScene = name;
        var sw = Stopwatch.StartNew();
        gm.BeginSceneTransition(new GameManager.SceneLoadInfo
        {
            SceneName = name,
            EntryGateName = gate,
            SceneResourceLocation = loc,
            PreventCameraFadeOut = false,
            WaitForSceneTransitionCameraFade = true,
            Visualization = GameManager.SceneLoadVisualizations.Default,
            AlwaysUnloadUnusedAssets = true,
        });
        float until = Time.unscaledTime + 90f;
        while (Time.unscaledTime < until && !(gm.GetSceneNameString() == name && gm.GameState == GlobalEnums.GameState.PLAYING && HeroController.instance != null && HeroController.instance.acceptingInput))
        {
            yield return null;
        }
        if (HeroController.instance != null)
        {
            hero = HeroController.instance;
        }
        Scene sc = SceneManager.GetSceneByName(name);
        CameraController? cc = GameCameras.SilentInstance != null ? GameCameras.SilentInstance.cameraController : null;
        CustomSceneManager? sm = gm.sm;
        log($"{name}: 到了没有 / arrived: scene={gm.GetSceneNameString()} state={gm.GameState} 用时 / took {sw.Elapsed.TotalSeconds:0.0}s；" +
            $"大黄蜂 / hero ({hero.transform.position.x:0.0}, {hero.transform.position.y:0.0}) 能操作 / input={hero.acceptingInput} 入口 / entry={hero.GetEntryGateName()}；" +
            $"场景大小 / scene size {gm.sceneWidth}×{gm.sceneHeight}；镜头边界 / cam limits {(cc != null ? $"x {cc.xLimit.Start:0.0}~{cc.xLimit.End:0.0} y {cc.yLimit.Start:0.0}~{cc.yLimit.End:0.0}" : "-")}；" +
            $"场景管理器 / scene manager {(sm != null ? $"{sm.name} in {sm.gameObject.scene.name}" : "没有 / none")}");
        if (gm.GetSceneNameString() != name || !sc.IsValid())
        {
            log($"{name}: 没进去，停止 / did not get in");
            Hk1Gate.NativeScene = null;
            yield break;
        }
        yield return new WaitForSecondsRealtime(1.5f);
        yield return Shots.CaptureWorld(Path.Combine(dir, $"{next():00}-native-{name}-arrive.jpg"));
        Inventory(sc, "native-" + name, dir, log);
        // 走几个点：先关掉门（碰到会切去前作的另一个场景，神居模式会改回大厅）。
        foreach (TransitionPoint tp in Roots(sc).SelectMany(r => r.GetComponentsInChildren<TransitionPoint>(true)))
        {
            tp.enabled = false;
            foreach (Collider2D c in tp.GetComponents<Collider2D>())
            {
                c.enabled = false;
            }
        }
        yield return Tour(sc, "native-" + name, dir, hero, log, next);
        // 回大厅：照常发一次转场，神居模式会改道到大厅的长椅。
        Hk1Gate.NativeScene = null;
        log($"{name}: 回大厅 / back to the lobby");
        gm.BeginSceneTransition(new GameManager.SceneLoadInfo
        {
            SceneName = Lobby.SanctumScene,
            EntryGateName = Lobby.SanctumMarker,
            PreventCameraFadeOut = false,
            WaitForSceneTransitionCameraFade = true,
            Visualization = GameManager.SceneLoadVisualizations.Default,
            AlwaysUnloadUnusedAssets = true,
        });
        until = Time.unscaledTime + 90f;
        while (Time.unscaledTime < until && !(mc.State == LoomState.Lobby && gm.GetSceneNameString() == Lobby.SanctumScene && Sanctum.Built
            && HeroController.instance != null && HeroController.instance.acceptingInput))
        {
            yield return null;
        }
        log($"{name}: 回到大厅 / back: state={mc.State} scene={gm.GetSceneNameString()} 圣所 / sanctum built={Sanctum.Built} 前作场景还在 / hk1 scene still loaded={SceneManager.GetSceneByName(name).isLoaded}");
        yield return new WaitForSecondsRealtime(1f);
    }

    // 这个类里只有下面几个方法用 UnitySceneRepacker 的类型：都不内联，签名里只用 object，只在插件装了时才调用。
    // 迭代器、lambda、元组表里不能出现它的类型：编译器会把它们变成类的字段，没装插件时这些类加载不了，
    // 游戏自己扫描全部类型（菜单样式、Json 转换器）跟着出错，标题菜单整个出不来（0.11.0 修好；以前探针的 lambda 里有 RepackedAssets）。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object OpenAssets(string game, string name) => UnitySceneRepackerPlugin.RepackedAssets(game, name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object RequestScene(object assets, string scene) => ((RepackedAssets)assets).RequestScene(scene);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PrepareAssets(object assets) => ((RepackedAssets)assets).Prepare();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DisposeAssets(object assets) => ((RepackedAssets)assets).Dispose();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static AsyncOperationHandle<SceneInstance> LoadScene(object scene, LoadSceneMode mode) => ((RepackedScene)scene).Load(mode);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static UnityEngine.ResourceManagement.ResourceLocations.IResourceLocation LocateScene(object scene) => ((RepackedScene)scene).Locate();

    private static IEnumerable<GameObject> Roots(Scene sc) => sc.IsValid() && sc.isLoaded ? sc.GetRootGameObjects() : Enumerable.Empty<GameObject>();

    private static string Shorten(string msg)
    {
        string s = msg.Replace("\r", " ").Replace("\n", " ");
        // 物体名不同的同一种报错合在一起。
        s = Regex.Replace(s, "'[^']*'", "'…'");
        s = Regex.Replace(s, "\\(Clone\\)|\\d+", "#");
        return s.Length > 220 ? s.Substring(0, 220) + "…" : s;
    }

    /// <summary>记下场景里有什么：组件按类型数、丢失的脚本、着色器、精灵、FSM。另存一份物体树。</summary>
    private static void Inventory(Scene sc, string name, string dir, Action<string> log)
    {
        List<GameObject> all = Roots(sc).SelectMany(r => r.GetComponentsInChildren<Transform>(true)).Select(t => t.gameObject).ToList();
        int missing = 0;
        var missingOn = new List<string>();
        var types = new Dictionary<string, int>();
        foreach (GameObject go in all)
        {
            foreach (Component c in go.GetComponents<Component>())
            {
                if (c == null)
                {
                    missing++;
                    if (missingOn.Count < 40)
                    {
                        missingOn.Add(PathOf(go.transform));
                    }
                    continue;
                }
                Type t = c.GetType();
                string key = $"{t.FullName} [{t.Assembly.GetName().Name}]";
                types[key] = types.TryGetValue(key, out int n) ? n + 1 : 1;
            }
        }
        log($"{name}: 物体 / objects {all.Count}（激活 / active {all.Count(g => g.activeInHierarchy)}），组件类型 / component types {types.Count}，丢失的脚本 / missing scripts {missing}");
        // 标签：游戏按标签找场景管理器（SceneManager）、地块图（TileMap）。前作的标签编号到了丝之歌是不是同一个名字？
        string TagOf(GameObject g)
        {
            try
            {
                return g.tag;
            }
            catch (Exception e)
            {
                return "出错 / error: " + e.GetType().Name;
            }
        }
        GameObject? smGo = all.FirstOrDefault(g => g.name == "_SceneManager");
        GameObject? tmGo = all.FirstOrDefault(g => g.GetComponent<tk2dTileMap>() != null);
        log($"{name}: 标签 / tags: _SceneManager={(smGo != null ? TagOf(smGo) + " (" + string.Join(",", smGo.GetComponents<Component>().Select(c => c == null ? "丢失 / missing" : c.GetType().Name)) + ")" : "-")}，" +
            $"地块图 / tilemap {(tmGo != null ? tmGo.name + "=" + TagOf(tmGo) : "-")}；按标签数 / by tag: " +
            string.Join(", ", all.GroupBy(TagOf).OrderByDescending(g => g.Count()).Take(12).Select(g => $"{g.Key} {g.Count()}")));
        var sb = new StringBuilder();
        sb.AppendLine($"# {name} 组件 / components");
        foreach (var kv in types.OrderByDescending(kv => kv.Value))
        {
            sb.AppendLine($"{kv.Value,6}  {kv.Key}");
        }
        sb.AppendLine();
        sb.AppendLine("# 丢失脚本的物体（前 40 个）/ objects with missing scripts (first 40)");
        missingOn.ForEach(p => sb.AppendLine(p));

        // 渲染：材质、着色器（不支持的、报错着色器）、精灵。
        List<Renderer> rends = all.SelectMany(g => g.GetComponents<Renderer>()).Where(r => r != null).ToList();
        var shaders = new Dictionary<string, int>();
        int nullMat = 0, badShader = 0;
        foreach (Renderer r in rends)
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null)
                {
                    nullMat++;
                    continue;
                }
                Shader? s = m.shader;
                string key = s == null ? "(null)" : s.name + (s.isSupported ? "" : " (不支持 / unsupported)");
                if (s == null || !s.isSupported || s.name == "Hidden/InternalErrorShader")
                {
                    badShader++;
                }
                shaders[key] = shaders.TryGetValue(key, out int n) ? n + 1 : 1;
            }
        }
        List<SpriteRenderer> srs = rends.OfType<SpriteRenderer>().ToList();
        List<tk2dBaseSprite> tk = all.SelectMany(g => g.GetComponents<tk2dBaseSprite>()).Where(x => x != null).ToList();
        log($"{name}: 渲染器 / renderers {rends.Count}（精灵 / sprite {srs.Count}，没有图的 / no sprite {srs.Count(s => s.sprite == null)}；tk2d {tk.Count}，没有图集的 / no collection {tk.Count(t => t.Collection == null)}），" +
            $"空材质 / null materials {nullMat}，坏着色器 / bad shaders {badShader}，着色器种类 / shader kinds {shaders.Count}");
        sb.AppendLine();
        sb.AppendLine("# 着色器 / shaders");
        foreach (var kv in shaders.OrderByDescending(kv => kv.Value))
        {
            sb.AppendLine($"{kv.Value,6}  {kv.Key}");
        }

        // 碰撞（地形层 8）、镜头锁定区、FSM。
        List<Collider2D> cols = all.SelectMany(g => g.GetComponents<Collider2D>()).Where(c => c != null).ToList();
        log($"{name}: 碰撞体 / colliders {cols.Count}（地形层 / terrain layer {cols.Count(c => c.gameObject.layer == 8)}），镜头锁定区 / camera locks {all.Sum(g => g.GetComponents<CameraLockArea>().Length)}");
        List<PlayMakerFSM> fsms = all.SelectMany(g => g.GetComponents<PlayMakerFSM>()).Where(f => f != null).ToList();
        log($"{name}: FSM {fsms.Count}（激活 / active {fsms.Count(f => f.isActiveAndEnabled)}）");
        sb.AppendLine();
        sb.AppendLine("# FSM（物体 / FSM 名 / 当前状态）");
        foreach (PlayMakerFSM f in fsms.Take(200))
        {
            string state;
            try
            {
                state = f.ActiveStateName;
            }
            catch (Exception e)
            {
                state = "出错 / error: " + e.GetType().Name;
            }
            sb.AppendLine($"{PathOf(f.transform)} | {f.FsmName} | {state} | active={f.isActiveAndEnabled}");
        }

        // 物体树（前三层）。
        sb.AppendLine();
        sb.AppendLine("# 物体树（前三层）/ tree (3 levels)");
        foreach (GameObject r in Roots(sc))
        {
            Tree(r.transform, 0, sb);
        }
        File.WriteAllText(Path.Combine(dir, name + "-inventory.txt"), sb.ToString(), new UTF8Encoding(false));

        // 路径匹配的物体：FSM 整个写出来（Debug.Hk1ProbeFsm）。
        string pattern = GodhomeConfig.DebugHk1ProbeFsm.Value?.Trim() ?? "";
        if (pattern.Length > 0)
        {
            var fb = new StringBuilder();
            int dumped = 0;
            try
            {
                var re = new Regex(pattern);
                foreach (PlayMakerFSM f in fsms.Where(f => re.IsMatch(PathOf(f.transform))))
                {
                    try
                    {
                        FsmDump.Write(f, fb);
                    }
                    catch (Exception e)
                    {
                        fb.AppendLine($"## {PathOf(f.transform)} | {f.FsmName}: 出错 / error {e}");
                    }
                    fb.AppendLine();
                    dumped++;
                }
            }
            catch (Exception e)
            {
                fb.AppendLine("出错 / error: " + e);
            }
            File.WriteAllText(Path.Combine(dir, name + "-fsm.txt"), fb.ToString(), new UTF8Encoding(false));
            log($"{name}: 写出的 FSM / FSMs dumped: {dumped}");
        }
    }

    private static void Tree(Transform t, int depth, StringBuilder sb)
    {
        string comps = string.Join(", ", t.GetComponents<Component>().Select(c => c == null ? "(丢失 / missing)" : c.GetType().Name).Where(n => n != "Transform"));
        Vector3 p = t.position;
        sb.AppendLine($"{new string(' ', depth * 2)}{t.name}{(t.gameObject.activeSelf ? "" : " [关 / off]")} ({p.x:0.0}, {p.y:0.0}, {p.z:0.0}) {comps}");
        if (depth >= 2)
        {
            if (t.childCount > 0)
            {
                sb.AppendLine($"{new string(' ', depth * 2 + 2)}…{t.childCount} 个子物体 / children");
            }
            return;
        }
        foreach (Transform c in t)
        {
            Tree(c, depth + 1, sb);
        }
    }

    private static string PathOf(Transform t)
    {
        var parts = new List<string>();
        for (Transform? x = t; x != null; x = x.parent)
        {
            parts.Add(x.name);
        }
        parts.Reverse();
        return string.Join("/", parts);
    }

    private static string Safe(string s) => Regex.Replace(s, "[^A-Za-z0-9_\\-]", "_");

    private static string FirstLines(string s, int n) => string.Join(" | ", (s ?? "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(n).Select(l => l.Trim()));

    /// <summary>
    /// 别的已加载场景（不含 DontDestroyOnLoad）里开着的渲染器、2D 碰撞体先关掉，返回关掉的，看完再开。
    /// 物体本身不关：场景管理器、镜头、暗角这些照常工作（上一次把根物体整个关掉，截图全黑）。
    /// </summary>
    private static List<Component> HideOthers(Scene keep)
    {
        var list = new List<Component>();
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene s = SceneManager.GetSceneAt(i);
            if (s == keep || !s.isLoaded)
            {
                continue;
            }
            foreach (GameObject r in s.GetRootGameObjects())
            {
                foreach (Renderer x in r.GetComponentsInChildren<Renderer>(true))
                {
                    if (x.enabled)
                    {
                        x.enabled = false;
                        list.Add(x);
                    }
                }
                foreach (Collider2D x in r.GetComponentsInChildren<Collider2D>(true))
                {
                    if (x.enabled)
                    {
                        x.enabled = false;
                        list.Add(x);
                    }
                }
            }
        }
        return list;
    }

    private static void Unhide(List<Component> list)
    {
        foreach (Component c in list)
        {
            if (c is Renderer r && r != null)
            {
                r.enabled = true;
            }
            else if (c is Collider2D col && col != null)
            {
                col.enabled = true;
            }
        }
        list.Clear();
    }

    /// <summary>
    /// 把大黄蜂放到前作场景里截图：先站在门口，再站到雕像（BossStatue）旁边（按横坐标均匀挑几尊）；没有雕像就按地块图均匀取点。
    /// 地面从这个点往下打射线找（只认这个场景里的地形层 8）。镜头边界按前作地块图放宽。
    /// </summary>
    private static IEnumerator Tour(Scene sc, string name, string dir, HeroController hero, Action<string> log, Func<int> next)
    {
        float w = 0f, h = 0f;
        tk2dTileMap? map = Roots(sc).SelectMany(r => r.GetComponentsInChildren<tk2dTileMap>(true)).FirstOrDefault();
        if (map != null)
        {
            w = map.width;
            h = map.height;
        }
        log($"{name}: 地块图 / tilemap {(map != null ? $"{map.name} {w}×{h}" : "没有 / none")}");
        if (w <= 0f)
        {
            w = 300f;
            h = 100f;
        }
        CameraController? cc = GameCameras.SilentInstance != null ? GameCameras.SilentInstance.cameraController : null;
        if (cc != null)
        {
            cc.xLimit.End = Mathf.Max(cc.xLimit.End, w - 14.6f);
            cc.yLimit.End = Mathf.Max(cc.yLimit.End, h - 8.3f);
        }
        float? Ground(float x, float fromY, float depth)
        {
            foreach (RaycastHit2D hit in Physics2D.RaycastAll(new Vector2(x, fromY), Vector2.down, depth, 1 << 8))
            {
                if (hit.collider != null && hit.collider.gameObject.scene == sc && !hit.collider.isTrigger)
                {
                    return hit.point.y;
                }
            }
            return null;
        }
        var spots = new List<(string Label, float X, float Y)>();
        foreach (TransitionPoint tp in Roots(sc).SelectMany(r => r.GetComponentsInChildren<TransitionPoint>(true)).Take(2))
        {
            Vector3 p = tp.transform.position;
            spots.Add(($"door-{tp.name}", p.x + (p.x < w / 2f ? 3f : -3f), p.y + 1f));
        }
        List<BossStatue> statues = Roots(sc).SelectMany(r => r.GetComponentsInChildren<BossStatue>(true)).OrderBy(s => s.transform.position.x).ToList();
        log($"{name}: 雕像 / statues {statues.Count}: " + string.Join(", ", statues.Select(s => $"{s.name}({s.transform.position.x:0},{s.transform.position.y:0})")));
        const int pick = 8;
        for (int i = 0; i < Math.Min(pick, statues.Count); i++)
        {
            BossStatue s = statues[statues.Count <= pick ? i : (int)Math.Round(i * (statues.Count - 1) / (double)(pick - 1))];
            Vector3 p = s.transform.position;
            spots.Add(($"statue-{s.name}", p.x - 2.5f, p.y + 2f));
        }
        if (statues.Count == 0)
        {
            for (int i = 0; i < 5; i++)
            {
                spots.Add(($"x{i}", Mathf.Lerp(12f, w - 12f, i / 4f), 20f));
            }
        }
        int shots = 0;
        foreach ((string label, float x, float y) in spots)
        {
            float? g = Ground(x, y + 1f, 25f) ?? Ground(x, y + 6f, 40f);
            if (g == null)
            {
                log($"{name}: {label} ({x:0.0}, {y:0.0}) 下面没有地面 / no ground");
                continue;
            }
            Sanctum.StandAt(hero, x, g.Value);
            yield return new WaitForSecondsRealtime(1.5f);
            Vector3 hp = hero.transform.position;
            string locks = cc == null || cc.lockZoneList == null ? "-" : string.Join(",", cc.lockZoneList.Where(z => z != null).Select(z => z.name));
            log($"{name}: {label} 地面 / ground {g.Value:0.0} → 大黄蜂 / hero ({hp.x:0.0}, {hp.y:0.0}) 镜头 / cam ({(cc != null ? cc.transform.position.x : 0f):0.0}, {(cc != null ? cc.transform.position.y : 0f):0.0}) mode={(cc != null ? cc.mode.ToString() : "-")} locks=[{locks}]");
            yield return Shots.CaptureWorld(Path.Combine(dir, $"{next():00}-{name}-{Safe(label)}.jpg"));
            shots++;
        }
        // 再拉远拍一张全景（镜头视野放大，拍完还原）。
        Camera? cam = GameCameras.SilentInstance != null ? GameCameras.SilentInstance.mainCamera : null;
        if (cam != null)
        {
            float mx = statues.Count > 0 ? statues[statues.Count / 2].transform.position.x - 2.5f : w / 2f;
            float my = statues.Count > 0 ? statues[statues.Count / 2].transform.position.y + 3f : 20f;
            float? g = Ground(mx, my, 25f);
            if (g != null)
            {
                Sanctum.StandAt(hero, mx, g.Value);
                yield return new WaitForSecondsRealtime(1.5f);
            }
            float fov = cam.fieldOfView, size = cam.orthographicSize;
            try
            {
                if (cam.orthographic)
                {
                    cam.orthographicSize = size * 2.5f;
                }
                else
                {
                    cam.fieldOfView = Mathf.Min(150f, fov * 2.5f);
                }
                yield return Shots.CaptureWorld(Path.Combine(dir, $"{next():00}-{name}-wide.jpg"));
                shots++;
            }
            finally
            {
                cam.fieldOfView = fov;
                cam.orthographicSize = size;
            }
        }
        log($"{name}: 截图 / shots {shots}");
    }
}
