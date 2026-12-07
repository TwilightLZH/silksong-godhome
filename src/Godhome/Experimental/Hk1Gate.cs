using System;
using System.Runtime.CompilerServices;
using UnitySceneRepacker;

namespace Godhome;

/// <summary>
/// [Godhome] 试验：前作场景的开关。这个类本身不用 UnitySceneRepacker 的类型（没装插件也能加载），
/// 用到它的只在 <see cref="Remap"/> 里，而且只在插件装了、开了“原生转场”试验时才调用。
/// </summary>
internal static class Hk1Gate
{
    /// <summary>正在试验原生转场的前作场景：神居模式的改道放行这一个（其余照常改回大厅）。</summary>
    internal static string? NativeScene;

    /// <summary>原生转场要把前作的场景管理器（类名 SceneManager）改绑到丝之歌的 CustomSceneManager，游戏进场时要找它。</summary>
    internal static bool WantsNative
    {
        get
        {
            string mode = GodhomeConfig.DebugHk1ProbeMode.Value?.Trim().ToLowerInvariant() ?? "";
            return !string.IsNullOrWhiteSpace(GodhomeConfig.DebugHk1Probe.Value) && (mode == "native" || mode == "both");
        }
    }

    /// <summary>
    /// 插件加载时（第一次打包之前）：只要装了 UnitySceneRepacker，就登记前作场景管理器的脚本改绑。
    /// 即使当前关着 Experimental.Hk1Godhome，也保持 rewriteRules 指纹一致，避免 Hk1Probe 叠加模式触发缓存指纹变化而删光整个重打包缓存。
    /// </summary>
    internal static void EarlyInit()
    {
        try
        {
            if (Hk1Probe.Available)
            {
                Remap();
            }
        }
        catch (Exception e)
        {
            GodhomePlugin.Log.LogWarning($"[Godhome] 前作脚本改绑失败 / hk1 script remap failed: {e.Message}");
        }
    }

    /// <summary>前作的场景管理器改绑成功了（前作神居要它，见 Hk1Assets.StartPrepare）。</summary>
    internal static bool Remapped { get; private set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Remap()
    {
        UnitySceneRepackerPlugin.RemapScript("Assembly-CSharp", "SceneManager", "Assembly-CSharp", "CustomSceneManager");
        Remapped = true;
        GodhomePlugin.Log.LogInfo("[Godhome] 前作场景：SceneManager 改绑到 CustomSceneManager / hk1 scenes: remapped SceneManager → CustomSceneManager");
    }
}
