# 织忆圣所 · The Loom of Recollection

**简体中文** | [English](README.en.md)

《空洞骑士：丝之歌》的 Boss 重温 / 万神殿连战模组（BepInEx 5 插件）。非官方粉丝作品，与 Team Cherry 无关。

## 能做什么

- **单独的神居存档**：主菜单选一个空存档槽 →「模式选择」里选「织忆圣所」。一开始就有全部能力、工具和纹章。普通存档不受影响：模组的改动只在神居存档里生效。
- **重温 Boss**：56 场 Boss 战（含“悲恸之海”的 6 场），从梦境入口进场，打完回到雕像前；三档难度（素织、重织、断丝）。
- **万神殿**：五个万神殿，四种束缚（织针、面具、丝，还有工具或纹章，在游戏“游戏”设置里选），中途有休息点，打完有结算。第五个万神殿要先通关前四个。
- **神居战斗音乐**：像前作神居那样，针姬、沙克拉、加蒙德与扎扎、失心加蒙德在神居里放神居战斗曲。游戏“声音”设置里还可以选“全部”（没有专属战斗曲的 Boss 都放神居战斗曲），或者换回原版。
- **前作神居（可选）**：同一台电脑装了《空洞骑士》时，神居存档的大厅、手办屋、万神殿的门、休息点的温泉、连战的转场特效和音效，直接用前作神居的场景。这些场景在运行时从你本机的前作游戏文件里读取，仓库和安装包里不含任何游戏文件。没装前作，就用丝之歌素材搭的圣所。

## 安装

**一键安装**：下载 [Releases](https://github.com/passionsugar/silksong-godhome/releases) 里的压缩包，整个解压出来，关掉游戏：

- **Windows**：双击 `install.bat`（卸载双击 `uninstall.bat`；游戏装在别处用 `install.ps1 -GameDir "<游戏文件夹>"`，强制装 UnitySceneRepacker 加 `-WithRepacker`）。
- **macOS / Linux（含 SteamOS，Linux 为实验性支持，尚未实机测试）**：在终端进入解压目录运行 `bash install.sh`（卸载用 `bash install.sh --uninstall`；游戏装在别处用 `bash install.sh --game-dir "<游戏文件夹>"`）。安装后在 Steam 启动选项填：
  - Intel Mac / Linux 原生版：`./run_bepinex.sh %command%`
  - Apple Silicon（M 系列）：`arch -x86_64 ./run_bepinex.sh %command%`（当前 `BepInExPack_Silksong` 的 `libdoorstop.dylib` 仅支持 `x86_64`，必须加 `arch -x86_64` 经 Rosetta 2 启动）。
  - 使用 r2modman / Gale 等模组管理器时，不要运行一键安装脚本：在管理器里装好前置后，把压缩包里的 `BepInEx/plugins/Godhome` 复制进对应配置的 `BepInEx/plugins`（见 `README.txt` 手动安装说明）。

安装脚本会自动找到 Steam 里的游戏，缺 BepInEx 和前置插件的从 Thunderstore 下载装好（本机有前作时连 UnitySceneRepacker 一起装），再把模组复制进 `BepInEx/plugins/Godhome`。不碰存档和游戏原文件。详细说明和手动安装见压缩包里的 `README.txt`。

需要（一键安装会自动装）：

- 正版《空洞骑士：丝之歌》1.1.33339（“悲恸之海”更新）或更新的版本；旧版 1.0.30000 请用 0.14.0
- BepInEx 5（`silksong_modding-BepInExPack_Silksong` 1.0.3）
- 前置插件（Thunderstore 上有）：`silksong_modding-DataManager` 1.2.2、`silksong_modding-I18N` 1.1.1
- 想用前作神居的，再装：`jakobhellermann-UnitySceneRepacker` 0.3.0，以及《空洞骑士》本体。Steam 版会自动找到；装在别处的，在 `BepInEx\config\local.silksong.godhome.cfg` 的 `Experimental.Hk1GameDir` 里填游戏目录。

## 从源码构建

- 需要 .NET SDK（开发和测试用的是 10.0；项目用最新的 C# 语言版本，旧的 SDK 可能编不过）。
- 游戏的引用程序集：游戏 1.1.33339（Sea of Sorrow）还没有对应的 `Silksong.GameLibs`，先从装了 BepInEx 的游戏生成一份：
  `powershell -File scripts/make-reflibs.ps1 -Game <游戏目录> -Out <输出目录>`（macOS / Linux 用 `pwsh`），
  再在 `src/Godhome/SilksongPath.props`（不进 git）里设 `<SilksongRefDir>输出目录</SilksongRefDir>`，或者构建时加 `-p:SilksongRefDir=<输出目录>`。
- `dotnet build src/Godhome/Godhome.csproj -c Release`
- 想构建完直接装进游戏：构建时加 `-p:SilksongPluginsFolder=<游戏目录>\BepInEx\plugins`，或者在 `src/Godhome/` 放一个 `SilksongPath.props`（不进 git）。
- 打安装包：`powershell -File scripts/package.ps1`（macOS / Linux 用 PowerShell 7：`pwsh -File scripts/package.ps1`）。脚本的路径在 `scripts/env.ps1`，和默认值不一样的，写进 `scripts/env.local.ps1`（不进 git）。

## 文档

- `PROGRESS.md`：开发日志（每一步做了什么、怎么实测、代码审查和修复）
- `docs/design.md`、`docs/v2-design.md`、`docs/pantheon-design.md`：设计
- `docs/hk1-port.md`、`docs/hk1-godhome-research.md`：前作神居的移植
- `docs/boss-inventory.md`、`data/bosses.json`：Boss 清单和场地数据

## 许可

MIT，见 [`LICENSE`](LICENSE)。《空洞骑士》《空洞骑士：丝之歌》和它们的素材归 Team Cherry 所有；本仓库和安装包不含任何游戏文件。
