# [Godhome] 安装 BepInExPack_Silksong 到游戏目录（只新增文件，不覆盖任何游戏原文件）。
# 用法: .\install-bepinex.ps1 -Zip <silksong_modding-BepInExPack_Silksong-x.y.z.zip>
param([Parameter(Mandatory)][string]$Zip)
. (Join-Path $PSScriptRoot 'env.ps1')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$game = $Godhome.Game
if (Get-Process -Name 'Hollow Knight Silksong' -ErrorAction SilentlyContinue) { throw '[Godhome] 游戏正在运行，先关掉游戏' }

$isMac = (Get-Variable -Name IsMacOS -ValueOnly -ErrorAction SilentlyContinue) -eq $true
$isLinux = (Get-Variable -Name IsLinux -ValueOnly -ErrorAction SilentlyContinue) -eq $true
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('bepinex_' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $tmp | Out-Null
try {
  [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Zip).Path, $tmp)
  $pack = Join-Path $tmp 'BepInExPack'
  if (-not (Test-Path -LiteralPath $pack)) { throw '[Godhome] 压缩包里没有 BepInExPack 目录' }

  # 按当前平台跳过无关启动器文件
  $skip = if ($isMac) {
    @('winhttp.dll', 'libdoorstop.so')
  } elseif ($isLinux) {
    @('winhttp.dll', 'libdoorstop.dylib')
  } else {
    @('libdoorstop.so', 'libdoorstop.dylib', 'run_bepinex.sh')
  }
  $files = Get-ChildItem -LiteralPath $pack -Recurse -File -Force | Where-Object { $skip -notcontains $_.Name }

  # 先检查冲突：游戏目录里已有同名文件就停下（规则：不改游戏原文件）
  $conflicts = foreach ($f in $files) {
    $rel = $f.FullName.Substring($pack.Length + 1)
    $dst = Join-Path $game $rel
    if (Test-Path -LiteralPath $dst) { $rel }
  }
  if ($conflicts) { throw "[Godhome] 这些文件已存在，不覆盖: $($conflicts -join ', ')" }

  $manifest = @("# [Godhome] BepInEx 安装清单（卸载时按这个列表删除）", "zip: $Zip", "sha256: $((Get-FileHash -LiteralPath $Zip).Hash)", "installed: $(Get-Date -Format o)", "game: $game", "")
  foreach ($f in $files) {
    $rel = $f.FullName.Substring($pack.Length + 1)
    $dst = Join-Path $game $rel
    New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null
    Copy-Item -LiteralPath $f.FullName -Destination $dst
    $manifest += $rel
  }
  New-Item -ItemType Directory -Force (Join-Path $game 'BepInEx/plugins') | Out-Null
  [IO.File]::WriteAllLines((Join-Path $Godhome.Root 'docs/bepinex-install-manifest.txt'), $manifest, (New-Object Text.UTF8Encoding $false))
  "[Godhome] 安装了 $($files.Count) 个文件"
  Get-ChildItem -LiteralPath $game -Force | Select-Object Mode, Name | Format-Table -AutoSize | Out-String
}
finally {
  if (Test-Path -LiteralPath $tmp) { Remove-Item -Recurse -Force -LiteralPath $tmp -ErrorAction SilentlyContinue }
}
