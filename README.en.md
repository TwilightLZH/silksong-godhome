# The Loom of Recollection · 织忆圣所

[简体中文](README.md) | **English**

A boss-revisit and pantheon boss-rush mod for *Hollow Knight: Silksong* (BepInEx 5 plugin). Unofficial fan work, not affiliated with Team Cherry.

## Features

- **A separate save**: on the main menu, pick an empty save slot, then choose "The Loom of Recollection" in the play mode menu. You start with every ability, tool and crest. Your normal saves are not touched: the mod only changes things inside this save.
- **Boss revisits**: 56 boss fights, including six from Sea of Sorrow. You enter through a dream gate and come back to the statue afterwards. Three difficulty tiers (Plain Weave, Double Weave, Severed Thread).
- **Pantheons**: five pantheons, four bindings (needle, masks, silk, and tools or crest, picked in the game's Game settings), rest stops along the way and a results screen at the end. The fifth pantheon unlocks after you clear the first four.
- **Godhome battle music**: as in Hollow Knight's Godhome, Pinstress, Shakra, Garmond & Zaza and Lost Garmond fight to a Godhome battle track in this mod's Godhome. In the game's Sound settings you can also pick All (every boss without a theme of its own gets the Godhome track) or go back to the original.
- **Hollow Knight's Godhome (optional)**: if *Hollow Knight* is installed on the same PC, the lobby, the workshop, the pantheon doors, the rest-stop spa and the pantheon transition effects and sounds come from the original Godhome scenes. They are read at runtime from your own copy of the game; nothing from either game is included in this repository or the release archives. Without *Hollow Knight*, the mod builds its own sanctum from Silksong's assets.

## Install

**One-click install**: download the archive from [Releases](https://github.com/passionsugar/silksong-godhome/releases), extract all of it and close the game:

- **Windows**: double-click `install.bat` (`uninstall.bat` removes the mod; for a game installed elsewhere, run `install.ps1 -GameDir "<game folder>"`; add `-WithRepacker` to force installing UnitySceneRepacker).
- **macOS / Linux (including SteamOS; Linux support is experimental and untested)**: open Terminal in the extracted folder and run `bash install.sh` (uninstall with `bash install.sh --uninstall`; pass `--game-dir "<game folder>"` if installed elsewhere). Then set Steam Launch Options to:
  - Intel Mac / Linux native: `./run_bepinex.sh %command%`
  - Apple Silicon (M-series): `arch -x86_64 ./run_bepinex.sh %command%` (`BepInExPack_Silksong`'s `libdoorstop.dylib` is `x86_64`-only, so running with `arch -x86_64` via Rosetta 2 is required).
  - If you use r2modman / Gale or another mod manager, do not run the one-click installer: install the dependencies in your manager, then copy `BepInEx/plugins/Godhome` from the archive into that profile's `BepInEx/plugins` (see Manual install in `README.txt`).

The installer finds the game in your Steam libraries, installs BepInEx and the dependency plugins from Thunderstore if they are missing (plus UnitySceneRepacker when Hollow Knight is installed), then copies the mod to `BepInEx/plugins/Godhome`. It never touches your saves or the game's own files. Details and manual install steps are in the `README.txt` inside the archive.

You need (the installer sets these up):

- *Hollow Knight: Silksong* 1.1.33339 (the Sea of Sorrow update) or later; for the old game version 1.0.30000, use 0.14.0
- BepInEx 5 (`silksong_modding-BepInExPack_Silksong` 1.0.3)
- Dependency plugins (on Thunderstore): `silksong_modding-DataManager` 1.2.2 and `silksong_modding-I18N` 1.1.1
- For the optional Hollow Knight Godhome: `jakobhellermann-UnitySceneRepacker` 0.3.0 and *Hollow Knight* itself. Steam installs are found automatically; otherwise set `Experimental.Hk1GameDir` in `BepInEx\config\local.silksong.godhome.cfg` to the game folder.

## Build from source

- You need the .NET SDK (developed and tested with 10.0; the project uses the latest C# language version, so older SDKs may fail).
- Game references: there is no `Silksong.GameLibs` for game 1.1.33339 (Sea of Sorrow) yet, so generate them from a game with BepInEx installed:
  `powershell -File scripts/make-reflibs.ps1 -Game <game folder> -Out <output folder>` (`pwsh` on macOS/Linux),
  then set `<SilksongRefDir>output folder</SilksongRefDir>` in `src/Godhome/SilksongPath.props` (not tracked by git), or pass `-p:SilksongRefDir=<output folder>`.
- `dotnet build src/Godhome/Godhome.csproj -c Release`
- To install into the game right after building, add `-p:SilksongPluginsFolder=<game folder>\BepInEx\plugins`, or put a `SilksongPath.props` (not tracked by git) in `src/Godhome/`.
- To build the release archive: `powershell -File scripts/package.ps1` (or `pwsh -File scripts/package.ps1` on macOS/Linux). The script's paths are in `scripts/env.ps1`; put anything that differs on your machine in `scripts/env.local.ps1` (not tracked by git).

## Documentation

The documentation is in Chinese.

- `PROGRESS.md`: development log (what was done at each step, how it was tested, code reviews and fixes)
- `docs/design.md`, `docs/v2-design.md`, `docs/pantheon-design.md`: design
- `docs/hk1-port.md`, `docs/hk1-godhome-research.md`: the Hollow Knight Godhome port
- `docs/boss-inventory.md`, `data/bosses.json`: boss list and arena data

## License

MIT, see [`LICENSE`](LICENSE). *Hollow Knight*, *Hollow Knight: Silksong* and their assets belong to Team Cherry; this repository and the release archives contain no game files.
