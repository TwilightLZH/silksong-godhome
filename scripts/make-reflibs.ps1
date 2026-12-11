<#
.SYNOPSIS
  从本机游戏的 Managed 目录生成编译用的引用程序集（和 Silksong.GameLibs 同一套文件、同样的公开化）。
  Builds reference assemblies from the game's Managed folder (same file set and publicizing as Silksong.GameLibs).

.DESCRIPTION
  游戏更新后 Silksong.GameLibs 往往要过一阵才出对应版本（现在发在 silksong-modding 的 Forgejo 源上）。这期间在
  src\Godhome\SilksongPath.props 里设 <SilksongRefDir>输出目录</SilksongRefDir>（或构建时加 -p:SilksongRefDir=输出目录），
  Godhome.csproj 就用这里生成的程序集编译。
  公开化规则照 GameLibs 用的 BepInEx.AssemblyPublicizer：只处理 Assembly-CSharp、PlayMaker 和 TeamCherry.*；
  类型、方法、字段改成 public；编译器生成的类型和字段、事件同名的字段、显式接口实现不动；自动属性的访问器照样公开。
  其余程序集原样复制。需要 BepInEx 自带的 Mono.Cecil.dll（游戏装了 BepInEx 就有）。Windows 和 macOS 的游戏目录都认。

  When the game updates, Silksong.GameLibs usually lags (it is now published on the silksong-modding Forgejo feed).
  Meanwhile set <SilksongRefDir> in src\Godhome\SilksongPath.props (or pass -p:SilksongRefDir=...) to this script's output.
#>
param(
  # 游戏目录（Windows：含 Hollow Knight Silksong_Data；macOS：含 Hollow Knight Silksong.app），要装了 BepInEx / game folder with BepInEx
  [Parameter(Mandatory = $true)][string]$Game,
  # 输出目录 / output folder
  [Parameter(Mandatory = $true)][string]$Out
)
$ErrorActionPreference = 'Stop'
# Cecil 和 .NET 按进程的当前目录解析相对路径，PowerShell 按自己的当前位置：先都转成绝对路径（审查）。
$Game = (Resolve-Path -LiteralPath $Game).ProviderPath
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
$managed = @(
  (Join-Path $Game 'Hollow Knight Silksong_Data/Managed'),
  (Join-Path $Game 'Hollow Knight Silksong.app/Contents/Resources/Data/Managed')
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $managed) { throw "没有 Managed 目录 / no Managed folder under $Game" }
$cecil = Join-Path $Game 'BepInEx/core/Mono.Cecil.dll'
if (-not (Test-Path -LiteralPath $cecil)) { throw "没有 BepInEx 的 Mono.Cecil / BepInEx Mono.Cecil not found: $cecil" }
[void][Reflection.Assembly]::LoadFrom($cecil)

# Silksong.GameLibs 1.2.0 的文件清单（ref\netstandard2.1）
$files = @(
  'Accessibility', 'Assembly-CSharp-firstpass', 'Assembly-CSharp', 'Coffee.SoftMaskForUGUI', 'com.rlabrecque.steamworks.net',
  'ConditionalExpression', 'GalaxyCSharp', 'Mono.Posix', 'Mono.Security', 'Mono.WebBrowser', 'Newtonsoft.Json',
  'Newtonsoft.Json.UnityConverters.Addressables', 'Newtonsoft.Json.UnityConverters', 'Newtonsoft.Json.UnityConverters.Mathematics',
  'PlayMaker', 'SharpDX.DirectInput', 'SharpDX', 'TeamCherry.BuildBot', 'TeamCherry.Cinematics', 'TeamCherry.Localization',
  'TeamCherry.NestedFadeGroup', 'TeamCherry.SharedUtils', 'TeamCherry.Splines', 'TeamCherry.TK2D', 'Unity.Addressables',
  'Unity.Burst', 'Unity.Burst.Unsafe', 'Unity.Collections', 'Unity.Collections.LowLevel.ILSupport', 'Unity.InputSystem',
  'Unity.InputSystem.ForUI', 'Unity.Mathematics', 'Unity.MemoryProfiler', 'Unity.Profiling.Core', 'Unity.Recorder.Base',
  'Unity.Recorder', 'Unity.ResourceManager', 'Unity.ScriptableBuildPipeline', 'Unity.TextMeshPro', 'Unity.Timeline',
  'UnityEngine.AMDModule', 'UnityEngine.ARModule', 'UnityEngine.NVIDIAModule', 'UnityEngine.UI', 'XblPCSandbox',
  'XGamingRuntime', 'zlib.net'
)
function Test-Publicize([string]$name) { $name -eq 'Assembly-CSharp' -or $name -eq 'PlayMaker' -or $name.StartsWith('TeamCherry.') }

function Test-CompilerGenerated($member) {
  foreach ($a in $member.CustomAttributes) { if ($a.AttributeType.FullName -eq 'System.Runtime.CompilerServices.CompilerGeneratedAttribute') { return $true } }
  return $false
}

# 先生成到旁边的临时目录，全部成功再换掉输出目录里的 dll：上次生成、这次游戏里已经没有的程序集不会留下来（审查）。
$tmp = "$Out.new"
if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
New-Item -ItemType Directory -Force $tmp | Out-Null
$resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
foreach ($d in @($resolver.GetSearchDirectories())) { $resolver.RemoveSearchDirectory($d) }
$resolver.AddSearchDirectory($managed)

$missing = @()
foreach ($n in $files) {
  $src = Join-Path $managed "$n.dll"
  $dst = Join-Path $tmp "$n.dll"
  if (-not (Test-Path -LiteralPath $src)) { $missing += $n; continue }
  if (-not (Test-Publicize $n)) { Copy-Item -LiteralPath $src -Destination $dst -Force; continue }
  $p = New-Object Mono.Cecil.ReaderParameters
  $p.AssemblyResolver = $resolver
  $p.InMemory = $true
  $mod = [Mono.Cecil.ModuleDefinition]::ReadModule($src, $p)
  $nt = 0; $nm = 0; $nf = 0
  foreach ($t in $mod.GetTypes()) {
    if ($t.Name -eq '<Module>') { continue }
    # 编译器生成的类型（迭代器、闭包）连同里面的成员都不动。
    $cg = $false
    for ($o = $t; $null -ne $o; $o = $o.DeclaringType) { if (Test-CompilerGenerated $o) { $cg = $true; break } }
    if ($cg) { continue }
    if ($t.IsNested) { if (-not $t.IsNestedPublic) { $t.IsNestedPublic = $true; $nt++ } }
    elseif (-not $t.IsPublic) { $t.IsPublic = $true; $nt++ }
    foreach ($m in $t.Methods) {
      if ($m.IsPublic) { continue }
      # 显式接口实现（名字带点、有 Overrides）不动；编译器生成的方法只放过自动属性的访问器。
      if ($m.HasOverrides -and $m.Name.Contains('.')) { continue }
      if ((Test-CompilerGenerated $m) -and -not ($m.IsGetter -or $m.IsSetter)) { continue }
      $m.IsPublic = $true; $nm++
    }
    $events = @{}
    foreach ($e in $t.Events) { $events[$e.Name] = $true }
    foreach ($f in $t.Fields) {
      if (-not $f.IsPublic -and -not $events.ContainsKey($f.Name) -and -not (Test-CompilerGenerated $f)) { $f.IsPublic = $true; $nf++ }
    }
  }
  $mod.Write($dst)
  $mod.Dispose()
  "公开化 / publicized {0}: 类型 / types {1}，方法 / methods {2}，字段 / fields {3}" -f $n, $nt, $nm, $nf
}
if ($missing.Count) { "游戏里没有 / not in the game: $($missing -join ', ')" }

New-Item -ItemType Directory -Force $Out | Out-Null
Get-ChildItem -LiteralPath $Out -Filter *.dll | Remove-Item -Force
Get-ChildItem -LiteralPath $tmp -Filter *.dll | Move-Item -Destination $Out
Remove-Item -LiteralPath $tmp -Recurse -Force

$ver = ''
$p = New-Object Mono.Cecil.ReaderParameters; $p.InMemory = $true
$mod = [Mono.Cecil.ModuleDefinition]::ReadModule((Join-Path $managed 'Assembly-CSharp.dll'), $p)
$c = $mod.GetType('Constants')
if ($c) { $f = $c.Fields | Where-Object Name -eq 'GAME_VERSION' | Select-Object -First 1; if ($f -and $f.HasConstant) { $ver = [string]$f.Constant } }
$mod.Dispose()
"游戏版本 / game version: $ver；输出 / output: $Out（$((Get-ChildItem -LiteralPath $Out -Filter *.dll).Count) 个 dll）"
