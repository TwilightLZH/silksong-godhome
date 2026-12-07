# 织忆圣所 The Loom of Recollection {VERSION} — 一键安装 / one-click installer
#
# 双击同一个文件夹里的 install.bat 就行（它用 PowerShell 跑这个脚本）。卸载双击 uninstall.bat。
# 做的事（只做这些）：
#   1. 找到《空洞骑士：丝之歌》的游戏文件夹（Steam 自动找；找不到会让你粘贴路径；也可以用 -GameDir 指定）。
#   2. 没装 BepInEx 5 的，从 Thunderstore 下载 BepInExPack_Silksong 装进游戏文件夹（只加 BepInEx 自己的文件，不改游戏原文件）。
#   3. 缺前置插件 DataManager、I18N 的，从 Thunderstore 下载，放进 BepInEx\plugins。
#      本机装了《空洞骑士》（前作）的，再装 UnitySceneRepacker（前作神居要用；不想要加 -NoRepacker，强制安装加 -WithRepacker）。
#   4. 把这个压缩包里的 BepInEx\plugins\Godhome 复制进游戏（旧版本整个换掉）。
# 不碰存档，不改游戏原文件，不改配置文件。游戏开着时不装。
#
# 参数：
#   -GameDir <路径>   游戏文件夹（有 Hollow Knight Silksong.exe 的那个）
#   -Uninstall        卸载：删已知的织忆圣所目录（Godhome / local-Godhome / passionsugar-Godhome）及缓存；其他位置的副本单独询问（绝不删 plugins 根目录）
#   -NoRepacker       不装 UnitySceneRepacker
#   -WithRepacker     即使未自动检测到前作也安装 UnitySceneRepacker（适合后续手动填写 Hk1GameDir）
#   -NoDownload       不联网：缺什么就停下来告诉你
#   -PackageDir <路径> 前置插件的 zip 已经下好放在这里（文件名 作者-名字-版本.zip，和 Thunderstore 下载的一样）
#   -Yes              不问，直接装（删除非标准目录或散落的旧版 Godhome.dll 仍需手动确认）
param(
    [string]$GameDir,
    [switch]$Uninstall,
    [switch]$NoRepacker,
    [switch]$WithRepacker,
    [switch]$NoDownload,
    [string]$PackageDir,
    [switch]$Yes
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$ModVersion = '{VERSION}'
if ($ModVersion -eq '{' + 'VERSION}') {
    $propsPath = Join-Path $PSScriptRoot '..\src\Godhome\Directory.Build.props'
    if (Test-Path -LiteralPath $propsPath) {
        $pm = [regex]::Match([IO.File]::ReadAllText($propsPath, [Text.Encoding]::UTF8), '<Version>([^<]+)</Version>')
        if ($pm.Success) { $ModVersion = $pm.Groups[1].Value.Trim() }
    }
}
$ExeName = 'Hollow Knight Silksong.exe'
$ProcName = 'Hollow Knight Silksong'
$SteamFolder = 'Hollow Knight Silksong'

# 要装的前置（Thunderstore 上的作者、名字、版本、官方包 SHA-256；Dll 用来认出已经装了的）。
$BepInExPack = @{
    Ns = 'silksong_modding'; Name = 'BepInExPack_Silksong'; Version = '1.0.3'
    Sha256 = 'a343275c6953ff12233e059d6d406fbdb9faf795fa695f12d5e7ad5c70fb6da7'
}
$Deps = @(
    @{
        Ns = 'silksong_modding'; Name = 'DataManager'; Version = '1.2.2'; Dll = 'Silksong.DataManager.dll'
        Sha256 = 'd196a270b08a9ac2a63d9f07a8d48fcd72adc87a7d348833e234c31cc0eae47c'
    },
    @{
        Ns = 'silksong_modding'; Name = 'I18N'; Version = '1.1.1'; Dll = 'Silksong.I18N.dll'
        Sha256 = 'b189681dda159edd8d8cabd5a71bc39ef165efea6f120f8b150a7f5898ce9e20'
    }
)
$Repacker = @{
    Ns = 'jakobhellermann'; Name = 'UnitySceneRepacker'; Version = '0.3.0'; Dll = 'UnitySceneRepacker.Plugin.dll'
    Sha256 = '30eed716c21434fdc5aae273483305d41bdc0bcae4e4c8a2d2522bc6c784aee8'
}

function Say([string]$zh, [string]$en) { Write-Host $zh; if ($en) { Write-Host "  $en" -ForegroundColor DarkGray } }
function Step([string]$text) { Write-Host ''; Write-Host "== $text" -ForegroundColor Cyan }
function Ok([string]$text) { Write-Host "  [OK] $text" -ForegroundColor Green }
function Warn([string]$text) { Write-Host "  [!] $text" -ForegroundColor Yellow }
function Fail([string]$zh, [string]$en) { throw "$zh`n  $en" }

function Ask([string]$question) {
    if ($Yes) { return $true }
    $a = Read-Host "$question [Y/n]"
    return -not ($a -match '^\s*[nN]')
}

# 删别人的文件这种事要玩家亲口说“是”：-Yes 时也不删，默认是“否”。
function AskToDelete([string]$question) {
    if ($Yes) { return $false }
    $a = Read-Host "$question [y/N]"
    return $a -match '^\s*[yY]'
}

# ───────────────────────────── 找游戏 ─────────────────────────────

function Test-GameDir([string]$dir) {
    return $dir -and (Test-Path -LiteralPath (Join-Path $dir $ExeName))
}

function Get-SteamLibraries {
    $roots = @()
    foreach ($key in 'HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam') {
        try {
            $p = Get-ItemProperty -Path $key -ErrorAction Stop
            foreach ($v in $p.SteamPath, $p.InstallPath) { if ($v) { $roots += ($v -replace '/', '\') } }
        } catch { }
    }
    foreach ($d in [IO.DriveInfo]::GetDrives()) {
        if ($d.DriveType -ne 'Fixed' -or -not $d.IsReady) { continue }
        foreach ($sub in 'SteamLibrary', 'Steam', 'Program Files (x86)\Steam', 'Program Files\Steam', 'Games\Steam') {
            $roots += Join-Path $d.RootDirectory.FullName $sub
        }
    }
    $libs = @()
    foreach ($r in $roots | Select-Object -Unique) {
        if (-not (Test-Path -LiteralPath (Join-Path $r 'steamapps'))) { continue }
        $libs += $r
        $vdf = Join-Path $r 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            $vdfText = [IO.File]::ReadAllText($vdf)
            foreach ($m in [regex]::Matches($vdfText, '"(?:path|\d+)"\s+"([^"]+)"')) {
                $val = $m.Groups[1].Value.Replace('\\', '\')
                if ($val -match '^[A-Za-z]:\\') { $libs += $val }
            }
        }
    }
    return $libs | Select-Object -Unique
}

function Find-Game {
    if ($GameDir) {
        $g = $GameDir.Trim().Trim('"')
        if ((Test-Path -LiteralPath $g -PathType Leaf) -and (Split-Path $g -Leaf) -eq $ExeName) { $g = Split-Path $g }
        if (Test-GameDir $g) { return (Resolve-Path -LiteralPath $g).Path }
        Fail "-GameDir 指的文件夹里没有 $ExeName：$g" "-GameDir does not contain $ExeName"
    }
    # 压缩包直接解压在游戏文件夹里的情况。
    if (Test-GameDir $PSScriptRoot) { return $PSScriptRoot }
    foreach ($lib in Get-SteamLibraries) {
        $g = Join-Path $lib "steamapps\common\$SteamFolder"
        if (Test-GameDir $g) { return $g }
    }
    if ($Yes) { Fail '没找到游戏文件夹，用 -GameDir 指定' 'game folder not found, pass -GameDir' }
    Say '没自动找到游戏。请把游戏文件夹的路径粘贴到下面（Steam 里右键游戏 → 管理 → 浏览本地文件，复制地址栏）：' `
        'Could not find the game. Paste the game folder path (Steam: right click the game → Manage → Browse local files):'
    for ($i = 0; $i -lt 3; $i++) {
        $g = (Read-Host '游戏文件夹 / game folder').Trim().Trim('"')
        if ((Test-Path -LiteralPath $g -PathType Leaf) -and (Split-Path $g -Leaf) -eq $ExeName) { $g = Split-Path $g }
        if (Test-GameDir $g) { return (Resolve-Path -LiteralPath $g).Path }
        Warn "这里没有 $ExeName，再试一次 / $ExeName not found there"
    }
    Fail '没有可用的游戏文件夹，什么都没改。' 'No game folder, nothing changed.'
}

function Test-Hk1Dir([string]$dir) {
    if (-not $dir -or -not (Test-Path -LiteralPath $dir -PathType Container)) { return $false }
    foreach ($sub in 'hollow_knight_Data', 'Hollow Knight_Data', '') {
        $base = if ($sub) { Join-Path $dir $sub } else { $dir }
        if ((Test-Path -LiteralPath (Join-Path $base 'globalgamemanagers')) -or
            (Test-Path -LiteralPath (Join-Path $base 'data.unity3d'))) {
            return $true
        }
    }
    return $false
}

function Find-Hk1([string]$game) {
    if ($game) {
        $cfg = Join-Path $game 'BepInEx\config\local.silksong.godhome.cfg'
        if (Test-Path -LiteralPath $cfg) {
            foreach ($line in [IO.File]::ReadAllLines($cfg, [Text.Encoding]::UTF8)) {
                if ($line -match '^\s*Hk1GameDir\s*=\s*(.+?)\s*$') {
                    $p = $Matches[1].Trim().Trim('"')
                    if (Test-Hk1Dir $p) { return $p }
                }
            }
        }
        $sibling = Join-Path (Split-Path $game -Parent) 'Hollow Knight'
        if (Test-Hk1Dir $sibling) { return $sibling }
    }
    foreach ($lib in Get-SteamLibraries) {
        $g = Join-Path $lib 'steamapps\common\Hollow Knight'
        if (Test-Hk1Dir $g) { return $g }
    }
    foreach ($d in [IO.DriveInfo]::GetDrives()) {
        if ($d.DriveType -ne 'Fixed' -or -not $d.IsReady) { continue }
        foreach ($sub in 'XboxGames\Hollow Knight\Content', 'Program Files (x86)\GOG Galaxy\Games\Hollow Knight', 'Program Files\GOG Galaxy\Games\Hollow Knight') {
            $g = Join-Path $d.RootDirectory.FullName $sub
            if (Test-Hk1Dir $g) { return $g }
        }
    }
    return $null
}

# ───────────────────────────── 下载和解包 ─────────────────────────────

$Work = Join-Path ([IO.Path]::GetTempPath()) ('godhome-install-' + [guid]::NewGuid().ToString('N'))

function Assert-PackageHash($pkg, [string]$zip) {
    if (-not $pkg.Sha256) { return }
    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $expected = $pkg.Sha256.ToLowerInvariant()
    if ($actual -ne $expected) {
        Fail "$($pkg.Name) $($pkg.Version) 校验失败（SHA-256 不匹配）：期望 $expected，实际 $actual。文件可能损坏或被篡改。" `
             "SHA-256 mismatch for $($pkg.Name) $($pkg.Version): expected $expected, got $actual"
    }
}

function Get-PackageZip($pkg) {
    $file = "$($pkg.Ns)-$($pkg.Name)-$($pkg.Version).zip"
    if ($PackageDir) {
        $p = Join-Path $PackageDir $file
        if (Test-Path -LiteralPath $p) {
            Assert-PackageHash $pkg $p
            Ok "用本地的 / using local $file (SHA-256 OK)"
            return $p
        }
    }
    $url = "https://thunderstore.io/package/download/$($pkg.Ns)/$($pkg.Name)/$($pkg.Version)/"
    if ($NoDownload) { Fail "缺 $file（加了 -NoDownload，不联网）。去 $url 下载，放进 -PackageDir 指的文件夹。" "missing $file (-NoDownload)" }
    New-Item -ItemType Directory -Force $Work | Out-Null
    $out = Join-Path $Work $file
    $part = "$out.part"
    Write-Host "  下载 / downloading $url"
    try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { }
    $last = $null
    for ($try = 1; $try -le 3; $try++) {
        try {
            if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue }
            Invoke-WebRequest -Uri $url -OutFile $part -UseBasicParsing -TimeoutSec 600
            Assert-PackageHash $pkg $part
            Move-Item -LiteralPath $part -Destination $out -Force
            $last = $null
            break
        } catch {
            $last = $_.Exception.Message
            if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue }
            Warn "第 $try 次下载或校验失败 / download/verify attempt $try failed: $last"
            Start-Sleep -Seconds (2 * $try)
        }
    }
    if ($last) { Fail "下载失败：$url（$last）。可以手动下载后用 -PackageDir 指定文件夹。" "download failed" }
    return $out
}

# 解包到临时文件夹，并核对 Thunderstore 的 manifest.json 是不是要的那个包、那个版本。
function Expand-Package($pkg, [string]$zip) {
    $dir = Join-Path $Work ("$($pkg.Name)-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Force $dir | Out-Null
    $za = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $root = [IO.Path]::GetFullPath($dir + '\')
        foreach ($e in $za.Entries) {
            $dst = [IO.Path]::GetFullPath((Join-Path $dir ($e.FullName -replace '/', '\')))
            if (-not $dst.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { Fail "压缩包里有不安全的路径：$($e.FullName)" "unsafe path in zip" }
            if ($e.FullName.EndsWith('/') -or $e.FullName.EndsWith('\')) { New-Item -ItemType Directory -Force $dst | Out-Null; continue }
            New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $dst, $true)
        }
    } finally { $za.Dispose() }
    $mf = Join-Path $dir 'manifest.json'
    if (Test-Path -LiteralPath $mf) {
        $m = [IO.File]::ReadAllText($mf, [Text.Encoding]::UTF8) | ConvertFrom-Json
        if ($m.name -ne $pkg.Name -or $m.version_number -ne $pkg.Version) {
            Fail "下载到的包不对：要 $($pkg.Name) $($pkg.Version)，拿到 $($m.name) $($m.version_number)" "unexpected package"
        }
    } else {
        Fail "$zip 里没有 manifest.json，不像 Thunderstore 的包" "no manifest.json in the package"
    }
    return $dir
}

# 把 from 里的文件复制到 to（保持子文件夹）。-NoOverwrite 时已经有的文件不动，返回跳过的列表。
function Copy-Tree([string]$from, [string]$to, [switch]$NoOverwrite) {
    $skipped = @()
    $base = (Resolve-Path -LiteralPath $from).Path.TrimEnd('\')
    foreach ($f in Get-ChildItem -LiteralPath $from -Recurse -File -Force) {
        $rel = $f.FullName.Substring($base.Length + 1)
        $dst = Join-Path $to $rel
        if ($NoOverwrite -and (Test-Path -LiteralPath $dst)) { $skipped += $rel; continue }
        New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null
        Copy-Item -LiteralPath $f.FullName -Destination $dst -Force
    }
    return , $skipped
}

# ───────────────────────────── 已经装了什么 ─────────────────────────────

function Get-DllVersion([IO.FileInfo]$dll) {
    # 同一个文件夹里有 Thunderstore 的 manifest.json（模组管理器、这个脚本装的）就信它；没有就看文件版本。
    $mf = Join-Path $dll.DirectoryName 'manifest.json'
    if (Test-Path -LiteralPath $mf) {
        try { return [version]((Get-Content -LiteralPath $mf -Raw -Encoding UTF8 | ConvertFrom-Json).version_number) } catch { }
    }
    foreach ($v in $dll.VersionInfo.ProductVersion, $dll.VersionInfo.FileVersion) {
        if ($v -match '^(\d+\.\d+\.\d+)') { try { return [version]$Matches[1] } catch { } }
    }
    return $null
}

function Find-Installed([string]$plugins, $pkg) {
    if (-not (Test-Path -LiteralPath $plugins)) { return @() }
    return @(Get-ChildItem -LiteralPath $plugins -Recurse -File -Filter $pkg.Dll -ErrorAction SilentlyContinue)
}

# ───────────────────────────── 安装 / 卸载 ─────────────────────────────

function Test-DoorstopConfig([string]$game) {
    $cfg = Join-Path $game 'doorstop_config.ini'
    if (-not (Test-Path -LiteralPath $cfg)) {
        Warn '缺少 doorstop_config.ini，BepInEx 可能无法随游戏启动 / doorstop_config.ini is missing; BepInEx may not load'
        return
    }
    $text = [IO.File]::ReadAllText($cfg, [Text.Encoding]::UTF8)
    if ($text -match '(?im)^\s*enabled\s*=\s*false\b') {
        Warn 'doorstop_config.ini 中 enabled = false，BepInEx 已被禁用；请改成 enabled = true / doorstop_config.ini has enabled=false'
    }
    if ($text -notmatch '(?i)BepInEx\.Preloader\.dll') {
        Warn 'doorstop_config.ini 的 target_assembly 未指向 BepInEx.Preloader.dll，请检查是否有其他加载器冲突 / doorstop_config.ini target_assembly does not point to BepInEx.Preloader.dll'
    }
}

function Install-BepInEx([string]$game) {
    Step 'BepInEx 5'
    $core = Join-Path $game 'BepInEx\core\BepInEx.dll'
    $core6 = Join-Path $game 'BepInEx\core\BepInEx.Core.dll'
    $loader = Join-Path $game 'winhttp.dll'
    if (Test-Path -LiteralPath $core6) {
        Fail '检测到 BepInEx 6（BepInEx\core\BepInEx.Core.dll），这个模组需要纯净的 BepInEx 5。请先清理 BepInEx 6 文件后再运行安装。' `
             'BepInEx 6 detected (BepInEx\core\BepInEx.Core.dll); this mod requires clean BepInEx 5.'
    }
    if ((Test-Path -LiteralPath $core) -and (Test-Path -LiteralPath $loader)) {
        $v = (Get-Item -LiteralPath $core).VersionInfo.FileVersion
        if ($v -and -not $v.StartsWith('5.')) { Fail "游戏里装的是 BepInEx $v，这个模组要 BepInEx 5。" "BepInEx $v found, this mod needs BepInEx 5." }
        Ok "已经装了 / already installed (BepInEx $v)"
        Test-DoorstopConfig $game
        return
    }
    $zip = Get-PackageZip $BepInExPack
    $dir = Expand-Package $BepInExPack $zip
    # 包里放游戏文件夹内容的那一层：有 winhttp.dll 和 BepInEx 文件夹的那个。
    $src = Get-ChildItem -LiteralPath $dir -Recurse -Filter 'winhttp.dll' -File | Select-Object -First 1 | ForEach-Object { $_.DirectoryName }
    if (-not $src -or -not (Test-Path -LiteralPath (Join-Path $src 'BepInEx'))) { Fail 'BepInExPack 的结构和预想的不一样，没装。' 'unexpected BepInExPack layout, nothing installed' }
    # 只加文件：已经有的不覆盖（例如别的工具留下的 winhttp.dll），并列出来。
    $skipped = Copy-Tree $src $game -NoOverwrite
    foreach ($s in $skipped) { Warn "已经有了，没覆盖 / kept existing: $s" }
    if (-not (Test-Path -LiteralPath $core)) { Fail 'BepInEx 没装上（BepInEx\core\BepInEx.dll 不在）。' 'BepInEx install failed' }
    Test-DoorstopConfig $game
    Ok "装好了 / installed BepInExPack_Silksong $($BepInExPack.Version)（第一次启动游戏会慢一点 / the first launch takes longer）"
}

function Install-Plugin([string]$game, $pkg) {
    Step "$($pkg.Name) $($pkg.Version)"
    $plugins = Join-Path $game 'BepInEx\plugins'
    $mine = Join-Path $plugins "$($pkg.Ns)-$($pkg.Name)"
    $found = Find-Installed $plugins $pkg
    $need = [version]$pkg.Version
    foreach ($f in $found) {
        $v = Get-DllVersion $f
        $rel = $f.FullName.Substring($game.Length).TrimStart('\')
        if ($v -and $v -ge $need) { Ok "已经装了 / already installed: $rel ($v)"; return }
        if (-not $f.DirectoryName.Equals($mine, [StringComparison]::OrdinalIgnoreCase)) {
            if ($v) {
                Fail "$rel 是旧版本（$v），要 $need。请先删掉它所在的文件夹（或用模组管理器更新），再运行安装。" "$rel is too old ($v), need $need; remove it first"
            } else {
                Fail "$rel 缺少版本信息（需要 $need）。请先删掉它所在的文件夹，再运行安装。" "$rel has no version info (need $need); remove it first"
            }
        }
    }
    $zip = Get-PackageZip $pkg
    $dir = Expand-Package $pkg $zip
    if (Test-Path -LiteralPath $mine) { Remove-Item -LiteralPath $mine -Recurse -Force }
    New-Item -ItemType Directory -Force $mine | Out-Null
    # Thunderstore 包的常见结构：plugins\ 里是插件文件，patchers\ 是预加载补丁，BepInEx\ 是整个合并；根目录里的 dll 也是插件。
    # 模组管理器把根目录的 dll 和 plugins\ 里的东西装进同一个文件夹，这里照做。
    $copied = $false
    if (Test-Path -LiteralPath (Join-Path $dir 'BepInEx')) {
        $sub = Join-Path $dir 'BepInEx\plugins'
        if (Test-Path -LiteralPath $sub) { [void](Copy-Tree $sub $mine); $copied = $true }
        $sub = Join-Path $dir 'BepInEx\patchers'
        if (Test-Path -LiteralPath $sub) { [void](Copy-Tree $sub (Join-Path $game "BepInEx\patchers\$($pkg.Ns)-$($pkg.Name)")); $copied = $true }
    }
    if (Test-Path -LiteralPath (Join-Path $dir 'plugins')) { [void](Copy-Tree (Join-Path $dir 'plugins') $mine); $copied = $true }
    if (Test-Path -LiteralPath (Join-Path $dir 'patchers')) { [void](Copy-Tree (Join-Path $dir 'patchers') (Join-Path $game "BepInEx\patchers\$($pkg.Ns)-$($pkg.Name)")); $copied = $true }
    # 根目录的 dll 不管有没有 plugins\ 都要复制：DataManager 1.2.2 的 dll 就在根目录，plugins\ 里只有 languages 语言文件。
    # 0.10.4–0.10.8 只在没有 plugins\ 时才复制根目录的 dll，全新安装时 DataManager 装不上（0.10.9 修好）。
    foreach ($f in Get-ChildItem -LiteralPath $dir -File -Filter *.dll) { Copy-Item -LiteralPath $f.FullName -Destination $mine -Force; $copied = $true }
    if (-not $copied) { Fail "$($pkg.Name) 的包里没找到插件文件。" "no plugin files in the package" }
    # 留一份 manifest.json，下次运行认得出版本（和模组管理器的做法一样）。
    Copy-Item -LiteralPath (Join-Path $dir 'manifest.json') -Destination $mine -Force
    if (-not (Find-Installed $plugins $pkg)) { Fail "$($pkg.Name) 没装上（找不到 $($pkg.Dll)）。" "install failed" }
    Ok "装好了 / installed: BepInEx\plugins\$($pkg.Ns)-$($pkg.Name)"
}

function Install-Godhome([string]$game) {
    Step "织忆圣所 / The Loom of Recollection $ModVersion"
    $src = Join-Path $PSScriptRoot 'BepInEx\plugins\Godhome'
    $plugins = Join-Path $game 'BepInEx\plugins'
    $dst = Join-Path $plugins 'Godhome'
    # 别的地方还有一份 Godhome.dll（以前手动装在别的文件夹、模组管理器装的）会和这份冲突。
    $pluginsFull = [IO.Path]::GetFullPath($plugins).TrimEnd('\')
    $dstFull = [IO.Path]::GetFullPath($dst).TrimEnd('\')
    $others = @(Get-ChildItem -LiteralPath $plugins -Recurse -File -Filter 'Godhome.dll' -ErrorAction SilentlyContinue |
        Where-Object { -not ([IO.Path]::GetFullPath($_.DirectoryName).TrimEnd('\') -ieq $dstFull) })
    foreach ($o in $others) {
        $oDirFull = [IO.Path]::GetFullPath($o.DirectoryName).TrimEnd('\')
        if ($oDirFull -ieq $pluginsFull) {
            $relFile = $o.FullName.Substring($game.Length).TrimStart('\')
            Warn "BepInEx\plugins 根目录直接放了一份 Godhome.dll（不会删除 plugins 目录）/ loose Godhome.dll in BepInEx\plugins: $relFile"
            if (AskToDelete "  仅删掉这一个文件（$relFile）？两份同时在会冲突 / delete only this file?") {
                Remove-Item -LiteralPath $o.FullName -Force
                Ok "删掉了 / removed $relFile"
                Warn '若 BepInEx\plugins 根目录还有散落的 data / languages / music，请按需自行清理 / check for any loose data/languages/music files in BepInEx\plugins'
            } else {
                Warn '留着了；两份同时在会冲突，请自己删掉旧的那份 / kept; please remove the old copy yourself'
            }
            continue
        }
        $rel = $o.DirectoryName.Substring($game.Length).TrimStart('\')
        Warn "别处还有一份织忆圣所 / another copy: $rel"
        if (AskToDelete "  删掉这份旧的（$rel）？两份同时在会冲突 / delete it?") {
            Remove-Item -LiteralPath $o.DirectoryName -Recurse -Force
            Ok "删掉了 / removed $rel"
        } else {
            Warn '留着了；两份同时在会冲突，请自己删掉旧的那份 / kept; please remove the old copy yourself'
        }
    }
    if ([IO.Path]::GetFullPath($src).TrimEnd('\') -ieq [IO.Path]::GetFullPath($dst).TrimEnd('\')) {
        # 压缩包直接解压在游戏文件夹里：文件已经在位置上了。
        Ok "已经在游戏文件夹里了 / already in place: BepInEx\plugins\Godhome"
        return
    }
    if (Test-Path -LiteralPath $dst) { Remove-Item -LiteralPath $dst -Recurse -Force }
    [void](Copy-Tree $src $dst)
    $a = (Get-FileHash -LiteralPath (Join-Path $src 'Godhome.dll') -Algorithm SHA256).Hash
    $b = (Get-FileHash -LiteralPath (Join-Path $dst 'Godhome.dll') -Algorithm SHA256).Hash
    if ($a -ne $b) { Fail 'Godhome.dll 复制以后不一样，安装失败。' 'copy verification failed' }
    Ok "装好了 / installed: BepInEx\plugins\Godhome"
}

# ───────────────────────────── 主流程 ─────────────────────────────

$code = 0
try {
    Write-Host "织忆圣所 The Loom of Recollection $ModVersion — $(if ($Uninstall) { '卸载 / uninstall' } else { '一键安装 / installer' })" -ForegroundColor Cyan
    if (-not $Uninstall -and -not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'BepInEx\plugins\Godhome\Godhome.dll'))) {
        Fail '这个文件夹里没有 BepInEx\plugins\Godhome\Godhome.dll。请先把整个压缩包解压出来，再运行 install.bat。' `
            'BepInEx\plugins\Godhome\Godhome.dll is missing next to this script. Extract the whole zip first.'
    }
    $game = Find-Game
    Say "游戏文件夹 / game folder: $game"
    if (Get-Process -Name $ProcName -ErrorAction SilentlyContinue) {
        Fail '游戏正开着，先关掉游戏再运行。' 'The game is running. Close it first.'
    }

    if ($NoRepacker -and $WithRepacker) {
        Fail '-NoRepacker 和 -WithRepacker 不能同时使用。' '-NoRepacker and -WithRepacker cannot be used together.'
    }

    if ($Uninstall) {
        $plugins = Join-Path $game 'BepInEx\plugins'
        $knownNames = @('Godhome', 'local-Godhome', 'passionsugar-Godhome')
        $autoDirs = @()
        $autoFull = @()
        foreach ($kn in $knownNames) {
            $kd = Join-Path $plugins $kn
            if (Test-Path -LiteralPath $kd) {
                $autoDirs += $kd
                $autoFull += [IO.Path]::GetFullPath($kd).TrimEnd('\')
            }
        }
        $looseFiles = @()
        $otherDirs = @()
        if (Test-Path -LiteralPath $plugins) {
            $pluginsFull = [IO.Path]::GetFullPath($plugins).TrimEnd('\')
            foreach ($f in Get-ChildItem -LiteralPath $plugins -Recurse -File -Filter 'Godhome.dll' -ErrorAction SilentlyContinue) {
                $d = $f.DirectoryName
                $dFull = [IO.Path]::GetFullPath($d).TrimEnd('\')
                $inAuto = $false
                foreach ($af in $autoFull) {
                    if ($dFull -ieq $af -or $dFull.StartsWith($af + '\', [StringComparison]::OrdinalIgnoreCase)) {
                        $inAuto = $true
                        break
                    }
                }
                if ($inAuto) { continue }
                if ($dFull -ieq $pluginsFull) {
                    $looseFiles += $f.FullName
                } elseif (-not ($otherDirs | Where-Object { ([IO.Path]::GetFullPath($_).TrimEnd('\')) -ieq $dFull })) {
                    $otherDirs += $d
                }
            }
        }
        $cacheDir = Join-Path $game 'BepInEx\cache\Godhome'
        $hasCache = Test-Path -LiteralPath $cacheDir
        if ($autoDirs.Count -eq 0 -and -not $hasCache -and $looseFiles.Count -eq 0 -and $otherDirs.Count -eq 0) {
            Say '没装织忆圣所，不用卸载。' 'Not installed.'
        } else {
            $cancelled = $false
            $removedAny = $false
            if ($autoDirs.Count -gt 0 -or $hasCache) {
                Say '将删除以下目录（存档不受影响）/ will remove (saves are not touched):' ''
                foreach ($t in $autoDirs) { Write-Host "  - $t" }
                if ($hasCache) { Write-Host "  - $cacheDir（缓存 / cache）" }
                if (Ask '确认卸载？/ uninstall now?') {
                    foreach ($t in $autoDirs) {
                        if (Test-Path -LiteralPath $t) { Remove-Item -LiteralPath $t -Recurse -Force }
                    }
                    if ($hasCache) {
                        Remove-Item -LiteralPath $cacheDir -Recurse -Force
                    }
                    $removedAny = $true
                } else {
                    $cancelled = $true
                    Say '取消了，什么都没改。' 'Cancelled, nothing changed.'
                }
            }
            if (-not $cancelled) {
                foreach ($lf in $looseFiles) {
                    $relFile = $lf.Substring($game.Length).TrimStart('\')
                    Warn "在 BepInEx\plugins 根目录发现散落的 $relFile（不会删除 plugins 目录）/ loose $relFile in BepInEx\plugins (will never delete plugins folder)"
                    if (AskToDelete "  仅删掉这一个文件（$relFile）？/ delete only this file?") {
                        Remove-Item -LiteralPath $lf -Force
                        Ok "删掉了 / removed $relFile"
                        $removedAny = $true
                        Warn '若 BepInEx\plugins 根目录还有散落的 data / languages / music，请按需自行清理 / check for any loose data/languages/music files in BepInEx\plugins'
                    } else {
                        Warn "留着了：$relFile；不用请自己删掉 / kept: $relFile"
                    }
                }
                foreach ($od in $otherDirs) {
                    $relDir = $od.Substring($game.Length).TrimStart('\')
                    Warn "在非标准目录发现另一份 Godhome.dll：$relDir（可能混有其他文件，未自动删除）/ found Godhome.dll in non-standard folder: $relDir"
                    if (AskToDelete "  删掉这个目录（$relDir）？/ delete this folder?") {
                        Remove-Item -LiteralPath $od -Recurse -Force
                        Ok "删掉了 / removed $relDir"
                        $removedAny = $true
                    } else {
                        Warn "留着了：$relDir；确认无其他模组后再自行删掉 / kept: $relDir"
                    }
                }
                if ($removedAny) {
                    Ok '卸载了 / uninstalled'
                    Say '前置插件（DataManager、I18N、UnitySceneRepacker）和 BepInEx 留着了，别的模组可能也在用；不要了可以删 BepInEx\plugins 里对应的文件夹。神居存档还在原来的槽里，不要了在游戏里删。' `
                        'Dependencies and BepInEx were kept. The Godhome save stays in its slot; delete it in game if you like.'
                }
            }
        }
    } else {
        $hk1 = $null
        if (-not $NoRepacker) { $hk1 = Find-Hk1 $game }
        $needRepacker = (-not $NoRepacker) -and ($WithRepacker -or [bool]$hk1)
        $plan = @('BepInEx 5（没装的话 / if missing）', 'DataManager 1.2.2、I18N 1.1.1（缺的话 / if missing）')
        if ($hk1) {
            $plan += "UnitySceneRepacker 0.3.0（找到前作 / Hollow Knight found: $hk1）"
        } elseif ($needRepacker) {
            $plan += 'UnitySceneRepacker 0.3.0（按 -WithRepacker 强制安装 / forced by -WithRepacker）'
        }
        $plan += "织忆圣所 / The Loom of Recollection $ModVersion"
        Say '要装 / will install:' ''
        foreach ($p in $plan) { Write-Host "  - $p" }
        if (-not $NoRepacker -and -not $needRepacker) {
            Say '  （没找到前作《空洞骑士》，不装 UnitySceneRepacker；圣所用丝之歌的素材。若前作装在别处，可加 -WithRepacker 并在 cfg 填写 Hk1GameDir。）' `
                '  (Hollow Knight not found: the sanctum uses Silksong assets. Pass -WithRepacker if HK1 is in a custom folder.)'
        }
        if (-not (Ask '开始安装？/ install now?')) { Say '取消了，什么都没改。' 'Cancelled, nothing changed.'; return }

        Install-BepInEx $game
        foreach ($d in $Deps) { Install-Plugin $game $d }
        if ($needRepacker) { Install-Plugin $game $Repacker }
        Install-Godhome $game

        Write-Host ''
        Write-Host '全部装好了。/ All done.' -ForegroundColor Green
        Say '启动游戏 → 主菜单选一个空的存档槽 → “模式选择”里选「织忆圣所」。' 'Start the game → pick an empty save slot → choose "The Loom of Recollection".'
    }
}
catch {
    Write-Host ''
    Write-Host "出错了 / failed: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host '已经装好的部分不会造成问题；解决后重新运行就行。/ Fix the problem and run it again.' -ForegroundColor Red
    $code = 1
}
finally {
    if (Test-Path -LiteralPath $Work) { Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue }
}
exit $code
