#!/usr/bin/env bash
# 织忆圣所 The Loom of Recollection {VERSION} — macOS / Linux（实验性）一键安装 / macOS & Linux (experimental) installer
#
# 在终端里运行：bash install.sh。卸载：bash install.sh --uninstall
# 说明：macOS 已实机验证；Linux / SteamOS 支持目前为实验性实现，尚未在真机测试。
# 做的事（只做这些）：
#   1. 找到《空洞骑士：丝之歌》的游戏文件夹（Steam 自动找；找不到会让你粘贴路径；也可以用 --game-dir 指定）。
#   2. 没装 BepInEx 5 的，从 Thunderstore 下载 BepInExPack_Silksong 装进游戏文件夹（校验 SHA-256，只加当前系统所需文件，不改游戏原文件）。
#   3. 缺前置插件 DataManager、I18N 的，从 Thunderstore 下载（校验 SHA-256），放进 BepInEx/plugins。
#      本机装了《空洞骑士》（前作）或指定 --with-repacker 的，再装 UnitySceneRepacker（含当前系统原生库；不想要加 --no-repacker）。
#   4. 把这个压缩包里的 BepInEx/plugins/Godhome 复制进游戏（旧版本整个换掉）；macOS 上同时清除新装文件的隔离标记。
# 不碰存档，不改游戏原文件，不改配置文件。游戏开着时不装。
#
# 参数 / Options:
#   --game-dir <path>     游戏文件夹（macOS 含 Hollow Knight Silksong.app；Linux 含 Hollow Knight Silksong）
#   --uninstall           卸载：删已知织忆圣所目录（Godhome / local-Godhome / passionsugar-Godhome）及缓存；其他副本单独询问（绝不删 plugins 根目录）
#   --no-repacker         不装 UnitySceneRepacker
#   --with-repacker       即使未自动检测到前作也安装 UnitySceneRepacker（适合后续手动填写 Hk1GameDir）
#   --no-download         不联网：缺什么就停下来告诉你
#   --package-dir <path>  前置插件的 zip 已经下好放在这里（文件名 作者-名字-版本.zip）
#   --yes, -y             不问，直接装（删除非标准目录或散落的旧版 Godhome.dll 仍需手动确认）
#   --help, -h            显示帮助 / show help

set -euo pipefail

MOD_VERSION='{VERSION}'
PROC_NAME='Hollow Knight Silksong'
STEAM_FOLDER='Hollow Knight Silksong'

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
if [ "$MOD_VERSION" = '{''VERSION}' ] && [ -f "$SCRIPT_DIR/../src/Godhome/Directory.Build.props" ]; then
    _props_ver="$(sed -nE 's/.*<Version>([^<]+)<\/Version>.*/\1/p' "$SCRIPT_DIR/../src/Godhome/Directory.Build.props" | sed -n '1p')"
    if [ -n "$_props_ver" ]; then
        MOD_VERSION="$_props_ver"
    fi
fi

# 检测操作系统（支持 macOS 与 Linux / SteamOS）
OS_NAME="$(uname -s)"
case "$OS_NAME" in
    Darwin)
        OS_TYPE='macos'
        PLATFORM_LABEL='macOS'
        APP_NAME='Hollow Knight Silksong.app'
        LOADER_NAME='libdoorstop.dylib'
        BEPINEX_SKIP='|winhttp.dll|libdoorstop.so|'
        REPACKER_NATIVE='libunityscenerepacker.dylib'
        NATIVE_EXT='dylib'
        ;;
    Linux)
        OS_TYPE='linux'
        PLATFORM_LABEL='Linux'
        APP_NAME='Hollow Knight Silksong'
        LOADER_NAME='libdoorstop.so'
        BEPINEX_SKIP='|winhttp.dll|libdoorstop.dylib|'
        REPACKER_NATIVE='libunityscenerepacker.so'
        NATIVE_EXT='so'
        ;;
    *)
        printf '不支持的操作系统 / Unsupported OS: %s（本脚本仅支持 macOS 与 Linux）\n' "$OS_NAME" >&2
        exit 1
        ;;
esac

# 要装的前置（Thunderstore 作者|名字|版本|主 DLL|原生库|官方包 SHA-256）。
BEPINEX_NS='silksong_modding'
BEPINEX_NAME='BepInExPack_Silksong'
BEPINEX_VER='1.0.3'
BEPINEX_SHA256='a343275c6953ff12233e059d6d406fbdb9faf795fa695f12d5e7ad5c70fb6da7'

DEP_NAMES=(
    'silksong_modding|DataManager|1.2.2|Silksong.DataManager.dll||d196a270b08a9ac2a63d9f07a8d48fcd72adc87a7d348833e234c31cc0eae47c'
    'silksong_modding|I18N|1.1.1|Silksong.I18N.dll||b189681dda159edd8d8cabd5a71bc39ef165efea6f120f8b150a7f5898ce9e20'
)
REPACKER_SPEC="jakobhellermann|UnitySceneRepacker|0.3.0|UnitySceneRepacker.Plugin.dll|${REPACKER_NATIVE}|30eed716c21434fdc5aae273483305d41bdc0bcae4e4c8a2d2522bc6c784aee8"

GAME_DIR_ARG=''
UNINSTALL=0
NO_REPACKER=0
WITH_REPACKER=0
NO_DOWNLOAD=0
PACKAGE_DIR=''
YES=0

WORK_DIR=''

cleanup() {
    if [ -n "$WORK_DIR" ] && [ -d "$WORK_DIR" ]; then
        rm -rf "$WORK_DIR"
    fi
}
trap cleanup EXIT

# 颜色（非终端时自动关闭）
if [ -t 1 ]; then
    C_RESET=$'\033[0m'
    C_CYAN=$'\033[36m'
    C_GREEN=$'\033[32m'
    C_YELLOW=$'\033[33m'
    C_RED=$'\033[31m'
    C_GRAY=$'\033[90m'
else
    C_RESET='' C_CYAN='' C_GREEN='' C_YELLOW='' C_RED='' C_GRAY=''
fi

say() {
    printf '%s\n' "$1"
    if [ "${2:-}" != "" ]; then
        printf '%s  %s%s\n' "$C_GRAY" "$2" "$C_RESET"
    fi
}
step() { printf '\n%s== %s%s\n' "$C_CYAN" "$1" "$C_RESET"; }
ok()   { printf '%s  [OK] %s%s\n' "$C_GREEN" "$1" "$C_RESET"; }
warn() { printf '%s  [!] %s%s\n' "$C_YELLOW" "$1" "$C_RESET"; }
fail() {
    printf '\n%s出错了 / failed: %s%s\n' "$C_RED" "$1" "$C_RESET" >&2
    if [ "${2:-}" != "" ]; then
        printf '%s  %s%s\n' "$C_RED" "$2" "$C_RESET" >&2
    fi
    printf '%s已经装好的部分不会造成问题；解决后重新运行就行。/ Fix the problem and run it again.%s\n' "$C_RED" "$C_RESET" >&2
    exit 1
}

ask() {
    if [ "$YES" -eq 1 ]; then
        return 0
    fi
    local ans=''
    if ! read -r -p "$1 [Y/n]: " ans; then
        printf '\n' >&2
        return 1
    fi
    ans="$(printf '%s' "$ans" | sed -e 's/^[[:space:]]*//' -e 's/[[:space:]]*$//')"
    case "$ans" in
        [nN]*) return 1 ;;
        *) return 0 ;;
    esac
}

# 删别人的文件这种事要玩家亲口说“是”：--yes 时也不删，默认是“否”。
ask_to_delete() {
    if [ "$YES" -eq 1 ]; then
        return 1
    fi
    local ans=''
    if ! read -r -p "$1 [y/N]: " ans; then
        printf '\n' >&2
        return 1
    fi
    ans="$(printf '%s' "$ans" | sed -e 's/^[[:space:]]*//' -e 's/[[:space:]]*$//')"
    case "$ans" in
        [yY]*) return 0 ;;
        *) return 1 ;;
    esac
}

usage() {
    cat <<EOF
织忆圣所 The Loom of Recollection ${MOD_VERSION} — ${PLATFORM_LABEL} 安装脚本 / ${PLATFORM_LABEL} installer

用法 / Usage:
  bash install.sh [选项 / options]

选项 / Options:
  --game-dir <path>     指定游戏目录（包含 ${APP_NAME}）/ game folder
  --uninstall           卸载模组（删已知织忆圣所目录及缓存；其他副本单独询问）/ uninstall mod only
  --no-repacker         不装 UnitySceneRepacker / skip UnitySceneRepacker
  --with-repacker       强制安装 UnitySceneRepacker / force install UnitySceneRepacker
  --no-download         离线模式，不联网下载 / do not download from Thunderstore
  --package-dir <path>  使用本地下载好的前置 zip 目录 / local package zip folder
  --yes, -y             自动确认安装 / non-interactive yes
  --help, -h            显示此帮助 / show this help
EOF
}

while [ $# -gt 0 ]; do
    case "$1" in
        --game-dir)
            [ $# -ge 2 ] || fail "--game-dir 需要提供路径" "--game-dir requires a path"
            GAME_DIR_ARG="$2"
            shift 2
            ;;
        --uninstall)
            UNINSTALL=1
            shift
            ;;
        --no-repacker)
            NO_REPACKER=1
            shift
            ;;
        --with-repacker)
            WITH_REPACKER=1
            shift
            ;;
        --no-download)
            NO_DOWNLOAD=1
            shift
            ;;
        --package-dir)
            [ $# -ge 2 ] || fail "--package-dir 需要提供路径" "--package-dir requires a path"
            PACKAGE_DIR="$2"
            shift 2
            ;;
        --yes|-y)
            YES=1
            shift
            ;;
        --help|-h)
            usage
            exit 0
            ;;
        *)
            fail "不认识的参数：$1（用 --help 查看用法）" "unknown option: $1 (use --help)"
            ;;
    esac
done

if [ "$NO_REPACKER" -eq 1 ] && [ "$WITH_REPACKER" -eq 1 ]; then
    fail "--no-repacker 和 --with-repacker 不能同时使用。" "--no-repacker and --with-repacker cannot be used together."
fi

# ───────────────────────────── 工具函数 ─────────────────────────────

trim_path() {
    local p="$1"
    # 去掉首尾空白、单双引号以及尾斜杠（保留根目录 /），并展开开头 ~/
    p="$(printf '%s' "$p" | sed -e 's/^[[:space:]]*//' -e 's/[[:space:]]*$//')"
    p="${p#\"}"
    p="${p%\"}"
    p="${p#\'}"
    p="${p%\'}"
    if [ -n "${HOME:-}" ]; then
        case "$p" in
            '~') p="$HOME" ;;
            '~/'*) p="$HOME/${p#\~/}" ;;
        esac
    fi
    while [ "$p" != "/" ] && [ "${p%/}" != "$p" ]; do
        p="${p%/}"
    done
    printf '%s' "$p"
}

if [ -n "$PACKAGE_DIR" ]; then
    PACKAGE_DIR="$(trim_path "$PACKAGE_DIR")"
fi

abs_dir() {
    (cd "$1" 2>/dev/null && pwd -P)
}

sha256_file() {
    local f="$1"
    if command -v shasum >/dev/null 2>&1; then
        shasum -a 256 "$f" | awk '{print tolower($1)}'
    elif command -v sha256sum >/dev/null 2>&1; then
        sha256sum "$f" | awk '{print tolower($1)}'
    else
        fail "缺少 shasum 或 sha256sum，无法校验文件完整性。" "neither shasum nor sha256sum is available"
    fi
}

check_required_tools() {
    local cmd
    for cmd in awk sed find; do
        command -v "$cmd" >/dev/null 2>&1 || fail "缺少系统命令：${cmd}" "missing required tool: ${cmd}"
    done
    if [ "$UNINSTALL" -eq 0 ]; then
        command -v unzip >/dev/null 2>&1 || fail "缺少 unzip，请先安装 unzip 后重试。" "missing required tool: unzip"
        if ! command -v shasum >/dev/null 2>&1 && ! command -v sha256sum >/dev/null 2>&1; then
            fail "缺少 shasum 或 sha256sum，无法校验文件完整性。" "missing shasum/sha256sum"
        fi
        if [ "$NO_DOWNLOAD" -eq 0 ] && ! command -v curl >/dev/null 2>&1; then
            fail "缺少 curl，无法下载前置插件（或用 --package-dir + --no-download 离线安装）。" "missing required tool: curl"
        fi
    fi
}

# 从 Thunderstore 的 manifest.json 提取字符串字段（去掉 UTF-8 BOM；兼容单行紧凑 JSON，无 SIGPIPE）。
json_field() {
    local file="$1"
    local key="$2"
    sed $'1s/^\xEF\xBB\xBF//' "$file" | awk -v k="$key" '
        BEGIN { found = 0 }
        !found {
            pat = "\"" k "\"[[:space:]]*:[[:space:]]*\"([^\"]*)\""
            if (match($0, pat)) {
                s = substr($0, RSTART, RLENGTH)
                sub(/^"[^"]*"[[:space:]]*:[[:space:]]*"/, "", s)
                sub(/"$/, "", s)
                print s
                found = 1
            }
        }
    '
}

# 比较语义版本 $1 >= $2（Major.Minor.Patch）
ver_ge() {
    local a="$1" b="$2"
    local a1 a2 a3 b1 b2 b3
    IFS='.' read -r a1 a2 a3 <<< "${a%%[-+]*}"
    IFS='.' read -r b1 b2 b3 <<< "${b%%[-+]*}"
    a1="${a1:-0}"; a2="${a2:-0}"; a3="${a3:-0}"
    b1="${b1:-0}"; b2="${b2:-0}"; b3="${b3:-0}"
    case "$a1$a2$a3$b1$b2$b3" in
        *[!0-9]*) return 1 ;;
    esac
    if [ "$a1" -ne "$b1" ]; then [ "$a1" -gt "$b1" ]; return $?; fi
    if [ "$a2" -ne "$b2" ]; then [ "$a2" -gt "$b2" ]; return $?; fi
    [ "$a3" -ge "$b3" ]
}

clear_quarantine() {
    local target="$1"
    if [ "$OS_TYPE" = "macos" ] && command -v xattr >/dev/null 2>&1 && [ -e "$target" ]; then
        xattr -dr com.apple.quarantine "$target" 2>/dev/null || true
    fi
}

# ───────────────────────────── 找游戏 ─────────────────────────────

is_game_dir() {
    local d="$1"
    [ -n "$d" ] && [ -d "$d" ] || return 1
    if [ "$OS_TYPE" = "macos" ]; then
        [ -d "$d/$APP_NAME" ]
    else
        [ -f "$d/$APP_NAME" ] || [ -d "$d/${APP_NAME}_Data" ]
    fi
}

normalize_game_dir() {
    local p
    p="$(trim_path "$1")"
    if [ "$OS_TYPE" = "macos" ]; then
        if [ -d "$p" ] && [ "$(basename "$p")" = "$APP_NAME" ]; then
            p="$(dirname "$p")"
        fi
    else
        if [ -f "$p" ] && [ "$(basename "$p")" = "$APP_NAME" ]; then
            p="$(dirname "$p")"
        fi
    fi
    if is_game_dir "$p"; then
        abs_dir "$p"
        return 0
    fi
    return 1
}

get_steam_libraries() {
    local roots=()
    if [ -n "${HOME:-}" ]; then
        if [ "$OS_TYPE" = "macos" ]; then
            roots+=("$HOME/Library/Application Support/Steam")
        else
            roots+=(
                "$HOME/.local/share/Steam"
                "$HOME/.steam/steam"
                "$HOME/.steam/root"
                "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"
                "$HOME/snap/steam/common/.local/share/Steam"
            )
        fi
    fi
    local seen='|'
    local r sub vdf vdf_libs lib r_abs lib_abs
    if [ "${#roots[@]}" -eq 0 ]; then
        return 0
    fi
    for r in "${roots[@]}"; do
        [ -d "$r" ] || continue
        r_abs="$(abs_dir "$r" || printf '%s' "$r")"
        for sub in steamapps SteamApps; do
            if [ -d "$r_abs/$sub" ]; then
                if [[ "$seen" != *"|$r_abs|"* ]]; then
                    seen="${seen}${r_abs}|"
                    printf '%s\n' "$r_abs"
                fi
                vdf="$r_abs/$sub/libraryfolders.vdf"
                if [ -f "$vdf" ]; then
                    vdf_libs="$(sed -nE 's/.*"(path|[0-9]+)"[[:space:]]+"(\/[^"]+)".*/\2/p' "$vdf" | sed 's/\\\\/\\/g' || true)"
                    if [ -n "$vdf_libs" ]; then
                        while IFS= read -r lib; do
                            [ -n "$lib" ] || continue
                            [ -d "$lib" ] || continue
                            lib_abs="$(abs_dir "$lib" || printf '%s' "$lib")"
                            if { [ -d "$lib_abs/steamapps" ] || [ -d "$lib_abs/SteamApps" ]; } && [[ "$seen" != *"|$lib_abs|"* ]]; then
                                seen="${seen}${lib_abs}|"
                                printf '%s\n' "$lib_abs"
                            fi
                        done <<< "$vdf_libs"
                    fi
                fi
                break
            fi
        done
    done
}

find_game() {
    local g=''
    if [ -n "$GAME_DIR_ARG" ]; then
        if g="$(normalize_game_dir "$GAME_DIR_ARG")"; then
            printf '%s' "$g"
            return 0
        fi
        fail "--game-dir 指的文件夹里没有 ${APP_NAME}：$GAME_DIR_ARG" "--game-dir does not contain ${APP_NAME}"
    fi
    # 压缩包直接解压在游戏文件夹里的情况。
    if g="$(normalize_game_dir "$SCRIPT_DIR")"; then
        printf '%s' "$g"
        return 0
    fi
    local libs lib sub cand
    libs="$(get_steam_libraries || true)"
    if [ -n "$libs" ]; then
        while IFS= read -r lib; do
            [ -n "$lib" ] || continue
            for sub in steamapps SteamApps; do
                if g="$(normalize_game_dir "$lib/$sub/common/$STEAM_FOLDER")"; then
                    printf '%s' "$g"
                    return 0
                fi
            done
        done <<< "$libs"
    fi
    if [ "$OS_TYPE" = "macos" ]; then
        for cand in "/Applications/$STEAM_FOLDER" "${HOME:-}/Applications/$STEAM_FOLDER"; do
            if [ -n "$cand" ] && g="$(normalize_game_dir "$cand")"; then
                printf '%s' "$g"
                return 0
            fi
        done
    else
        for cand in "${HOME:-}/Games/$STEAM_FOLDER" "${HOME:-}/GOG Games/$STEAM_FOLDER" "${HOME:-}/GOG Games/$STEAM_FOLDER/game"; do
            if [ -n "$cand" ] && g="$(normalize_game_dir "$cand")"; then
                printf '%s' "$g"
                return 0
            fi
        done
    fi
    if [ "$YES" -eq 1 ]; then
        fail "没找到游戏文件夹，请用 --game-dir 指定" "game folder not found; pass --game-dir"
    fi
    say "没自动找到游戏。请把游戏文件夹拖进终端或粘贴路径（Steam 里右键游戏 → 管理 → 浏览本地文件）：" \
        "Could not find the game. Drag the game folder here or paste its path (Steam: right click → Manage → Browse local files):" >&2
    local i input
    for i in 1 2 3; do
        # 不加 -r：终端拖入路径时空格会转义成 \ ，让 bash 自动还原转义。
        if ! read -p "游戏文件夹 / game folder: " input; then
            printf '\n' >&2
            break
        fi
        if g="$(normalize_game_dir "$input")"; then
            printf '%s' "$g"
            return 0
        fi
        warn "这里没有 ${APP_NAME}，再试一次 / ${APP_NAME} not found there" >&2
    done
    fail "没有可用的游戏文件夹，什么都没改。" "No game folder, nothing changed."
}

has_hk1_data() {
    local d="$1"
    [ -n "$d" ] && [ -d "$d" ] || return 1
    local cand
    for cand in \
        "$d/hollow_knight.app/Contents/Resources/Data" \
        "$d/Hollow Knight.app/Contents/Resources/Data" \
        "$d/hollow_knight_Data" \
        "$d/Hollow Knight_Data" \
        "$d/Contents/Resources/Data" \
        "$d"; do
        if [ -f "$cand/globalgamemanagers" ] || [ -f "$cand/data.unity3d" ]; then
            return 0
        fi
    done
    return 1
}

find_hk1() {
    local game="$1"
    # 1. 已有配置中显式指定的 Hk1GameDir
    local cfg="$game/BepInEx/config/local.silksong.godhome.cfg"
    if [ -f "$cfg" ]; then
        local cfg_dir
        cfg_dir="$(sed -nE 's/^[[:space:]]*Hk1GameDir[[:space:]]*=[[:space:]]*(.+)[[:space:]]*$/\1/p' "$cfg" | sed -n '1p' || true)"
        if [ -n "$cfg_dir" ]; then
            cfg_dir="$(trim_path "$cfg_dir")"
            if has_hk1_data "$cfg_dir"; then
                printf '%s' "$cfg_dir"
                return 0
            fi
        fi
    fi
    # 2. 同级目录
    local common
    common="$(dirname "$game")"
    if has_hk1_data "$common/Hollow Knight"; then
        printf '%s' "$common/Hollow Knight"
        return 0
    fi
    # 3. Steam 库
    local libs lib sub cand
    libs="$(get_steam_libraries || true)"
    if [ -n "$libs" ]; then
        while IFS= read -r lib; do
            [ -n "$lib" ] || continue
            for sub in steamapps SteamApps; do
                if has_hk1_data "$lib/$sub/common/Hollow Knight"; then
                    printf '%s' "$lib/$sub/common/Hollow Knight"
                    return 0
                fi
            done
        done <<< "$libs"
    fi
    # 4. 常见非 Steam 路径
    local cand
    if [ "$OS_TYPE" = "macos" ]; then
        for cand in \
            "/Applications/Hollow Knight" \
            "/Applications/hollow_knight.app" \
            "/Applications/Hollow Knight.app" \
            "${HOME:-}/Applications/Hollow Knight" \
            "${HOME:-}/Applications/hollow_knight.app" \
            "${HOME:-}/Applications/Hollow Knight.app"; do
            if [ -n "$cand" ] && has_hk1_data "$cand"; then
                printf '%s' "$cand"
                return 0
            fi
        done
    else
        for cand in \
            "${HOME:-}/Games/Hollow Knight" \
            "${HOME:-}/GOG Games/Hollow Knight" \
            "${HOME:-}/GOG Games/Hollow Knight/game"; do
            if [ -n "$cand" ] && has_hk1_data "$cand"; then
                printf '%s' "$cand"
                return 0
            fi
        done
    fi
    return 1
}

# ───────────────────────────── 下载和解包 ─────────────────────────────

ensure_work_dir() {
    if [ -z "$WORK_DIR" ]; then
        WORK_DIR="$(mktemp -d "${TMPDIR:-/tmp}/godhome-install.XXXXXX")"
    fi
}

verify_package_sha256() {
    local name="$1" ver="$2" zip="$3" expected="$4"
    [ -n "$expected" ] || return 0
    local actual
    actual="$(sha256_file "$zip")"
    if [ "$actual" != "$expected" ]; then
        fail "${name} ${ver} 校验失败（SHA-256 不匹配）：期望 ${expected}，实际 ${actual}。文件可能损坏或被篡改。" \
             "SHA-256 mismatch for ${name} ${ver}: expected ${expected}, got ${actual}"
    fi
}

get_package_zip() {
    local ns="$1" name="$2" ver="$3" expected_sha="$4"
    local file="${ns}-${name}-${ver}.zip"
    if [ -n "$PACKAGE_DIR" ]; then
        local local_zip="${PACKAGE_DIR%/}/${file}"
        if [ -f "$local_zip" ]; then
            verify_package_sha256 "$name" "$ver" "$local_zip" "$expected_sha"
            ok "用本地的 / using local ${file} (SHA-256 OK)" >&2
            printf '%s' "$local_zip"
            return 0
        fi
    fi
    local url="https://thunderstore.io/package/download/${ns}/${name}/${ver}/"
    if [ "$NO_DOWNLOAD" -eq 1 ]; then
        fail "缺 ${file}（加了 --no-download，不联网）。去 ${url} 下载，放进 --package-dir 指的文件夹。" \
             "missing ${file} (--no-download)"
    fi
    ensure_work_dir
    local out="${WORK_DIR}/${file}"
    local part="${out}.part"
    printf '  下载 / downloading %s\n' "$url" >&2
    local attempt actual
    for attempt in 1 2 3; do
        rm -f "$part"
        if curl -fsSL --connect-timeout 30 --max-time 600 -o "$part" "$url"; then
            if [ -n "$expected_sha" ]; then
                actual="$(sha256_file "$part")"
                if [ "$actual" != "$expected_sha" ]; then
                    rm -f "$part"
                    warn "第 ${attempt} 次下载校验失败（SHA-256 不匹配）/ download attempt ${attempt} SHA-256 mismatch" >&2
                    sleep $((2 * attempt))
                    continue
                fi
            fi
            mv -f "$part" "$out"
            printf '%s' "$out"
            return 0
        fi
        rm -f "$part"
        warn "第 ${attempt} 次下载失败 / download attempt ${attempt} failed" >&2
        sleep $((2 * attempt))
    done
    fail "下载失败：${url}。可以手动下载后用 --package-dir 指定文件夹。" "download failed"
}

expand_package() {
    local name="$1" ver="$2" zip="$3"
    ensure_work_dir
    local dir
    dir="$(mktemp -d "${WORK_DIR}/${name}.XXXXXX")"
    # 解压前先查符号链接与路径穿越（Zip-Slip）。
    local detail_listing entries entry
    detail_listing="$(unzip -Z -l "$zip")" \
        || fail "无法读取压缩包：${zip}" "failed to inspect zip: ${zip}"
    if printf '%s\n' "$detail_listing" | grep -q '^l'; then
        fail "压缩包里包含符号链接，拒绝解压：${zip}" "zip contains symlink entries, refusing to extract"
    fi
    entries="$(unzip -Z1 "$zip")" \
        || fail "无法列出压缩包内容：${zip}" "failed to list zip entries: ${zip}"
    while IFS= read -r entry; do
        [ -n "$entry" ] || continue
        case "$entry" in
            /*|*\\*|..|../*|*/..|*/../*)
                fail "压缩包里有不安全的路径：${entry}" "unsafe path in zip: ${entry}"
                ;;
        esac
    done <<< "$entries"

    unzip -qo "$zip" -d "$dir"
    local symlinks
    symlinks="$(find "$dir" -type l 2>/dev/null || true)"
    if [ -n "$symlinks" ]; then
        fail "解压后发现符号链接，拒绝继续：${zip}" "symlink found after extracting zip"
    fi

    local mf="$dir/manifest.json"
    if [ ! -f "$mf" ]; then
        fail "${zip} 里没有 manifest.json，不像 Thunderstore 的包" "no manifest.json in the package"
    fi
    local got_name got_ver
    got_name="$(json_field "$mf" 'name')"
    got_ver="$(json_field "$mf" 'version_number')"
    if [ "$got_name" != "$name" ] || [ "$got_ver" != "$ver" ]; then
        fail "下载到的包不对：要 ${name} ${ver}，拿到 ${got_name} ${got_ver}" "unexpected package"
    fi
    printf '%s' "$dir"
}

# 把 $1 里的文件复制到 $2（保持子目录）。
# $3 = 1 时不覆盖已有文件，把跳过的相对路径写到 stdout。
# $4 = 以 | 分隔要跳过的顶层相对路径（如 |winhttp.dll|libdoorstop.so|）。
copy_tree() {
    local src="$1" dst="$2" no_overwrite="${3:-0}" skip_names="${4:-}"
    local base
    base="$(abs_dir "$src")"
    local f rel target
    while IFS= read -r -d '' f; do
        rel="${f#"$base"/}"
        if [ -n "$skip_names" ] && [[ "$skip_names" == *"|$rel|"* ]]; then
            continue
        fi
        target="$dst/$rel"
        if [ "$no_overwrite" -eq 1 ] && [ -e "$target" ]; then
            printf '%s\n' "$rel"
            continue
        fi
        mkdir -p "$(dirname "$target")"
        cp -f "$f" "$target"
    done < <(find "$base" -type f -print0)
}

# ───────────────────────────── 已经装了什么 ─────────────────────────────

find_installed() {
    local plugins="$1" dll="$2"
    [ -d "$plugins" ] || return 0
    find "$plugins" -type f -name "$dll" 2>/dev/null | sort
}

get_installed_version() {
    local dll_path="$1"
    local mf
    mf="$(dirname "$dll_path")/manifest.json"
    if [ -f "$mf" ]; then
        json_field "$mf" 'version_number'
    fi
}

check_doorstop_config() {
    local game="$1"
    local cfg="$game/doorstop_config.ini"
    if [ ! -f "$cfg" ]; then
        warn "缺少 doorstop_config.ini，BepInEx 可能无法随游戏启动 / doorstop_config.ini is missing; BepInEx may not load"
        return 0
    fi
    if grep -qiE '^[[:space:]]*enabled[[:space:]]*=[[:space:]]*false([[:space:]]|$|#)' "$cfg"; then
        warn "doorstop_config.ini 中 enabled = false，BepInEx 已被禁用；请改成 enabled = true / doorstop_config.ini has enabled=false"
    fi
    if ! grep -qi 'BepInEx\.Preloader\.dll' "$cfg"; then
        warn "doorstop_config.ini 的 target_assembly 未指向 BepInEx.Preloader.dll，请检查是否有其他加载器冲突 / doorstop_config.ini target_assembly does not point to BepInEx.Preloader.dll"
    fi
}

# ───────────────────────────── 安装 / 卸载 ─────────────────────────────

install_bepinex() {
    local game="$1"
    step 'BepInEx 5'
    local core="$game/BepInEx/core/BepInEx.dll"
    local core6="$game/BepInEx/core/BepInEx.Core.dll"
    local loader="$game/$LOADER_NAME"
    local runner="$game/run_bepinex.sh"

    # 无条件拦截 BepInEx 6（包括同时残留 BepInEx.dll 的混合损坏目录）。
    if [ -f "$core6" ]; then
        fail "检测到 BepInEx 6（BepInEx/core/BepInEx.Core.dll），这个模组需要纯净的 BepInEx 5。请先清理 BepInEx 6 文件后再运行安装。" \
             "BepInEx 6 detected (BepInEx/core/BepInEx.Core.dll); this mod requires clean BepInEx 5."
    fi
    if [ -f "$core" ] && [ -f "$loader" ] && [ -f "$runner" ]; then
        chmod +x "$runner" 2>/dev/null || true
        ok "已经装了 / already installed (BepInEx 5 + ${LOADER_NAME})"
        check_doorstop_config "$game"
        return 0
    fi

    local zip dir src
    zip="$(get_package_zip "$BEPINEX_NS" "$BEPINEX_NAME" "$BEPINEX_VER" "$BEPINEX_SHA256")"
    dir="$(expand_package "$BEPINEX_NAME" "$BEPINEX_VER" "$zip")"
    src="$(find "$dir" -type f -name 'run_bepinex.sh' | sed -n '1p')"
    if [ -n "$src" ]; then
        src="$(dirname "$src")"
    fi
    if [ -z "$src" ] || [ ! -d "$src/BepInEx" ] || [ ! -f "$src/$LOADER_NAME" ]; then
        fail "BepInExPack 的结构和预想的不一样，没装。" "unexpected BepInExPack layout, nothing installed"
    fi

    # 只装当前系统所需文件；跳过其他平台的启动器。不覆盖已有文件。
    local skipped_list skipped
    skipped_list="$(copy_tree "$src" "$game" 1 "$BEPINEX_SKIP")"
    if [ -n "$skipped_list" ]; then
        while IFS= read -r skipped; do
            [ -n "$skipped" ] || continue
            warn "已经有了，没覆盖 / kept existing: ${skipped}"
        done <<< "$skipped_list"
    fi

    [ -f "$core" ] && [ -f "$loader" ] && [ -f "$runner" ] \
        || fail "BepInEx 没装上（缺少 BepInEx/core/BepInEx.dll、${LOADER_NAME} 或 run_bepinex.sh）。" "BepInEx install failed"

    chmod +x "$runner"
    clear_quarantine "$loader"
    clear_quarantine "$runner"
    clear_quarantine "$game/BepInEx"
    check_doorstop_config "$game"
    ok "装好了 / installed ${BEPINEX_NAME} ${BEPINEX_VER}（第一次启动游戏会慢一点 / the first launch takes longer）"
}

install_plugin() {
    local game="$1" spec="$2"
    local ns name ver dll native_lib sha256
    IFS='|' read -r ns name ver dll native_lib sha256 <<< "$spec"
    step "${name} ${ver}"
    local plugins="$game/BepInEx/plugins"
    local mine="$plugins/${ns}-${name}"

    local installed_list f v rel
    installed_list="$(find_installed "$plugins" "$dll")"
    if [ -n "$installed_list" ]; then
        while IFS= read -r f; do
            [ -n "$f" ] || continue
            v="$(get_installed_version "$f")"
            rel="${f#"$game"/}"
            if [ -n "$v" ] && ver_ge "$v" "$ver"; then
                # 如果需要原生库（UnitySceneRepacker），同时确认它也在旁边。
                if [ -z "$native_lib" ] || [ -f "$(dirname "$f")/$native_lib" ]; then
                    ok "已经装了 / already installed: ${rel} (${v})"
                    return 0
                fi
                if [ "$(dirname "$f")" != "$mine" ]; then
                    fail "${rel}（${v}）旁边缺少 ${PLATFORM_LABEL} 原生库 ${native_lib}。请先删掉它所在的文件夹（或补放 ${native_lib}），再运行安装。" \
                         "${rel} (${v}) is missing the ${PLATFORM_LABEL} native library ${native_lib}; remove that folder or add ${native_lib} first"
                fi
            elif [ "$(dirname "$f")" != "$mine" ]; then
                if [ -n "$v" ]; then
                    fail "${rel} 是旧版本（${v}），要 ${ver}。请先删掉它所在的文件夹（或用模组管理器更新），再运行安装。" \
                         "${rel} is too old (${v}), need ${ver}; remove it first"
                else
                    fail "${rel} 已存在但缺少 manifest.json，无法核对版本（需要 ${ver}）。请先删掉它所在的文件夹，再运行安装。" \
                         "${rel} has no manifest.json to verify version ${ver}; remove it first"
                fi
            fi
        done <<< "$installed_list"
    fi

    local zip dir
    zip="$(get_package_zip "$ns" "$name" "$ver" "$sha256")"
    dir="$(expand_package "$name" "$ver" "$zip")"

    rm -rf "$mine"
    mkdir -p "$mine"

    local copied=0
    if [ -d "$dir/BepInEx/plugins" ]; then
        copy_tree "$dir/BepInEx/plugins" "$mine" 0 '' >/dev/null
        copied=1
    fi
    if [ -d "$dir/BepInEx/patchers" ]; then
        copy_tree "$dir/BepInEx/patchers" "$game/BepInEx/patchers/${ns}-${name}" 0 '' >/dev/null
        copied=1
    fi
    if [ -d "$dir/plugins" ]; then
        copy_tree "$dir/plugins" "$mine" 0 '' >/dev/null
        copied=1
    fi
    if [ -d "$dir/patchers" ]; then
        copy_tree "$dir/patchers" "$game/BepInEx/patchers/${ns}-${name}" 0 '' >/dev/null
        copied=1
    fi
    # 根目录的 *.dll 与当前平台原生库（*.dylib / *.so）都要复制。
    local root_f
    for root_f in "$dir"/*.dll "$dir"/*."$NATIVE_EXT"; do
        if [ -f "$root_f" ]; then
            cp -f "$root_f" "$mine/"
            copied=1
        fi
    done
    [ "$copied" -eq 1 ] || fail "${name} 的包里没找到插件文件。" "no plugin files in the package"

    cp -f "$dir/manifest.json" "$mine/manifest.json"
    clear_quarantine "$mine"

    [ -n "$(find_installed "$plugins" "$dll")" ] \
        || fail "${name} 没装上（找不到 ${dll}）。" "install failed (${dll} missing)"
    if [ -n "$native_lib" ] && [ ! -f "$mine/$native_lib" ]; then
        fail "${name} 缺少 ${PLATFORM_LABEL} 原生库 ${native_lib}。" "missing ${PLATFORM_LABEL} native library ${native_lib}"
    fi
    ok "装好了 / installed: BepInEx/plugins/${ns}-${name}"
}

install_godhome() {
    local game="$1"
    step "织忆圣所 / The Loom of Recollection ${MOD_VERSION}"
    local src="$SCRIPT_DIR/BepInEx/plugins/Godhome"
    local plugins="$game/BepInEx/plugins"
    local dst="$plugins/Godhome"
    mkdir -p "$plugins"

    # 别的地方还有一份 Godhome.dll（以前手动装在别的文件夹、模组管理器装的）会和这份冲突。
    local plugins_abs dst_abs_check existing_list o odir odir_abs rel rel_file
    local existing_files=()
    plugins_abs="$(abs_dir "$plugins")"
    dst_abs_check=''
    if [ -d "$dst" ]; then
        dst_abs_check="$(abs_dir "$dst")"
    fi
    existing_list="$(find_installed "$plugins" 'Godhome.dll')"
    if [ -n "$existing_list" ]; then
        while IFS= read -r o; do
            [ -n "$o" ] || continue
            existing_files+=("$o")
        done <<< "$existing_list"
    fi
    if [ "${#existing_files[@]}" -gt 0 ]; then
        for o in "${existing_files[@]}"; do
            odir="$(dirname "$o")"
            odir_abs="$(abs_dir "$odir")"
            if [ "$odir" = "$dst" ] || { [ -n "$dst_abs_check" ] && [ "$odir_abs" = "$dst_abs_check" ]; }; then
                continue
            fi
            if [ "$odir_abs" = "$plugins_abs" ]; then
                rel_file="${o#"$game"/}"
                warn "BepInEx/plugins 根目录直接放了一份 Godhome.dll（不会删除 plugins 目录）/ loose Godhome.dll in BepInEx/plugins: ${rel_file}"
                if ask_to_delete "  仅删掉这一个文件（${rel_file}）？两份同时在会冲突 / delete only this file?"; then
                    rm -f "$o"
                    ok "删掉了 / removed ${rel_file}"
                    warn "若 BepInEx/plugins 根目录还有散落的 data / languages / music，请按需自行清理 / check for any loose data/languages/music files in BepInEx/plugins"
                else
                    warn "留着了；两份同时在会冲突，请自己删掉旧的那份 / kept; please remove the old copy yourself"
                fi
                continue
            fi
            rel="${odir#"$game"/}"
            warn "别处还有一份织忆圣所 / another copy: ${rel}"
            if ask_to_delete "  删掉这份旧的（${rel}）？两份同时在会冲突 / delete it?"; then
                rm -rf "$odir"
                ok "删掉了 / removed ${rel}"
            else
                warn "留着了；两份同时在会冲突，请自己删掉旧的那份 / kept; please remove the old copy yourself"
            fi
        done
    fi

    local src_abs dst_abs=''
    src_abs="$(abs_dir "$src")"
    if [ -d "$dst" ]; then
        dst_abs="$(abs_dir "$dst")"
    fi
    if [ -n "$dst_abs" ] && [ "$src_abs" = "$dst_abs" ]; then
        clear_quarantine "$dst"
        ok "已经在游戏文件夹里了 / already in place: BepInEx/plugins/Godhome"
        return 0
    fi

    rm -rf "$dst"
    mkdir -p "$dst"
    copy_tree "$src" "$dst" 0 '' >/dev/null
    clear_quarantine "$dst"

    local hash_src hash_dst
    hash_src="$(sha256_file "$src/Godhome.dll")"
    hash_dst="$(sha256_file "$dst/Godhome.dll")"
    if [ "$hash_src" != "$hash_dst" ]; then
        fail "Godhome.dll 复制以后不一样，安装失败。" "copy verification failed"
    fi
    ok "装好了 / installed: BepInEx/plugins/Godhome"
}

is_game_running() {
    local game="$1"
    if ! command -v pgrep >/dev/null 2>&1; then
        return 1
    fi
    if [ "$OS_TYPE" = "macos" ]; then
        pgrep -x "$PROC_NAME" >/dev/null 2>&1 || pgrep -f -- "$game/$APP_NAME" >/dev/null 2>&1
    else
        # Linux /proc/pid/comm 限制 15 字符，pgrep -x 需匹配前缀或用 -f 匹配完整路径。
        pgrep -f -- "$game/$APP_NAME" >/dev/null 2>&1 || pgrep -x 'Hollow Knight S' >/dev/null 2>&1
    fi
}

print_launch_notes() {
    local game="$1"
    printf '\n'
    if [ "$OS_TYPE" = "macos" ]; then
        say "macOS 启动说明（非常重要）：" "macOS launch notes (important):"
        say "  1. 用 Steam 启动时，右键游戏 → 属性 → 通用 → 启动选项，填：" \
            "  1. In Steam: right click the game → Properties → General → Launch Options, set:"
        if [ "$(uname -m)" = "arm64" ] && ! file "$game/libdoorstop.dylib" 2>/dev/null | grep -q 'arm64'; then
            printf '     %sarch -x86_64 ./run_bepinex.sh %%command%%%s\n' "$C_CYAN" "$C_RESET"
            warn "检测到 Apple Silicon (arm64)，但当前 libdoorstop.dylib 仅支持 x86_64："
            say "     必须通过上面的 arch -x86_64 启动命令（Rosetta 2）运行，不能省略 arch -x86_64。" \
                "     Apple Silicon with x86_64-only libdoorstop.dylib requires 'arch -x86_64 ./run_bepinex.sh %command%' (Rosetta 2)."
            say "  2. 终端直接启动时请先 cd 到游戏目录再执行：" \
                "  2. To launch directly from Terminal, cd into the game folder first:"
            printf '     %scd "%s" && arch -x86_64 ./run_bepinex.sh%s\n' "$C_CYAN" "$game" "$C_RESET"
        else
            printf '     %s./run_bepinex.sh %%command%%%s\n' "$C_CYAN" "$C_RESET"
            say "  2. 终端直接启动时请先 cd 到游戏目录再执行：" \
                "  2. To launch directly from Terminal, cd into the game folder first:"
            printf '     %scd "%s" && ./run_bepinex.sh%s\n' "$C_CYAN" "$game" "$C_RESET"
        fi
    else
        say "Linux / SteamOS（实验性，尚未实机测试）启动说明：" "Linux / SteamOS (experimental, untested) launch notes:"
        say "  1. 用 Steam（Linux 原生版）启动时，右键游戏 → 属性 → 通用 → 启动选项，填：" \
            "  1. In Steam (Linux native build): right click the game → Properties → General → Launch Options, set:"
        printf '     %s./run_bepinex.sh %%command%%%s\n' "$C_CYAN" "$C_RESET"
        say "     （若强制改用 Proton 跑 Windows 版，请改用 Windows 安装包和 WINEDLLOVERRIDES=\"winhttp=n,b\" %command%。）" \
            "     (If running the Windows build via Proton instead of Linux native, use the Windows installer with WINEDLLOVERRIDES=\"winhttp=n,b\" %command%.)"
        say "  2. 终端直接启动时请先 cd 到游戏目录再执行：" \
            "  2. To launch directly from Terminal, cd into the game folder first:"
        printf '     %scd "%s" && ./run_bepinex.sh%s\n' "$C_CYAN" "$game" "$C_RESET"
    fi
}

# ───────────────────────────── 主流程 ─────────────────────────────

check_required_tools

if [ "$UNINSTALL" -eq 1 ]; then
    printf '%s织忆圣所 The Loom of Recollection %s — 卸载 / uninstall%s\n' "$C_CYAN" "$MOD_VERSION" "$C_RESET"
else
    printf '%s织忆圣所 The Loom of Recollection %s — %s 一键安装 / %s installer%s\n' \
        "$C_CYAN" "$MOD_VERSION" "$PLATFORM_LABEL" "$PLATFORM_LABEL" "$C_RESET"
fi

if [ "$UNINSTALL" -eq 0 ] && [ ! -f "$SCRIPT_DIR/BepInEx/plugins/Godhome/Godhome.dll" ]; then
    fail "这个文件夹里没有 BepInEx/plugins/Godhome/Godhome.dll。请先把整个压缩包解压出来，再运行 install.sh。" \
         "BepInEx/plugins/Godhome/Godhome.dll is missing next to this script. Extract the whole zip first."
fi

GAME_DIR="$(find_game)"
say "游戏文件夹 / game folder: ${GAME_DIR}"

if is_game_running "$GAME_DIR"; then
    fail "游戏正开着，先关掉游戏再运行。" "The game is running. Close it first."
fi

if [ "$UNINSTALL" -eq 1 ]; then
    PLUGINS_DIR="$GAME_DIR/BepInEx/plugins"
    CACHE_DIR="$GAME_DIR/BepInEx/cache/Godhome"
    AUTO_DIRS=()
    AUTO_ABS=()
    for kn in 'Godhome' 'local-Godhome' 'passionsugar-Godhome'; do
        kd="$PLUGINS_DIR/$kn"
        if [ -d "$kd" ]; then
            AUTO_DIRS+=("$kd")
            AUTO_ABS+=("$(abs_dir "$kd")")
        fi
    done
    LOOSE_FILES=()
    OTHER_DIRS=()
    SEEN_OTHER='|'
    if [ -d "$PLUGINS_DIR" ]; then
        PLUGINS_ABS="$(abs_dir "$PLUGINS_DIR")"
        FOUND_GODHOME="$(find_installed "$PLUGINS_DIR" 'Godhome.dll')"
        if [ -n "$FOUND_GODHOME" ]; then
            while IFS= read -r gf; do
                [ -n "$gf" ] || continue
                gd="$(dirname "$gf")"
                gd_abs="$(abs_dir "$gd")"
                in_auto=0
                if [ "${#AUTO_ABS[@]}" -gt 0 ]; then
                    for af in "${AUTO_ABS[@]}"; do
                        if [ "$gd_abs" = "$af" ] || [[ "$gd_abs" == "$af/"* ]]; then
                            in_auto=1
                            break
                        fi
                    done
                fi
                if [ "$in_auto" -eq 1 ]; then
                    continue
                fi
                if [ "$gd_abs" = "$PLUGINS_ABS" ]; then
                    LOOSE_FILES+=("$gf")
                elif [[ "$SEEN_OTHER" != *"|$gd_abs|"* ]]; then
                    OTHER_DIRS+=("$gd")
                    SEEN_OTHER="${SEEN_OTHER}${gd_abs}|"
                fi
            done <<< "$FOUND_GODHOME"
        fi
    fi
    HAS_CACHE=0
    [ -d "$CACHE_DIR" ] && HAS_CACHE=1
    if [ "${#AUTO_DIRS[@]}" -eq 0 ] && [ "$HAS_CACHE" -eq 0 ] && [ "${#LOOSE_FILES[@]}" -eq 0 ] && [ "${#OTHER_DIRS[@]}" -eq 0 ]; then
        say "没装织忆圣所，不用卸载。" "Not installed."
    else
        CANCELLED=0
        REMOVED_ANY=0
        if [ "${#AUTO_DIRS[@]}" -gt 0 ] || [ "$HAS_CACHE" -eq 1 ]; then
            say "将删除以下目录（存档不受影响）/ will remove (saves are not touched):"
            if [ "${#AUTO_DIRS[@]}" -gt 0 ]; then
                for t in "${AUTO_DIRS[@]}"; do
                    printf '  - %s\n' "$t"
                done
            fi
            if [ "$HAS_CACHE" -eq 1 ]; then
                printf '  - %s（缓存 / cache）\n' "$CACHE_DIR"
            fi
            if ask "确认卸载？/ uninstall now?"; then
                if [ "${#AUTO_DIRS[@]}" -gt 0 ]; then
                    for t in "${AUTO_DIRS[@]}"; do
                        [ -d "$t" ] && rm -rf "$t"
                    done
                fi
                [ "$HAS_CACHE" -eq 1 ] && rm -rf "$CACHE_DIR"
                REMOVED_ANY=1
            else
                CANCELLED=1
                say "取消了，什么都没改。" "Cancelled, nothing changed."
            fi
        fi
        if [ "$CANCELLED" -eq 0 ]; then
            if [ "${#LOOSE_FILES[@]}" -gt 0 ]; then
                for lf in "${LOOSE_FILES[@]}"; do
                    rel_file="${lf#"$GAME_DIR"/}"
                    warn "在 BepInEx/plugins 根目录发现散落的 ${rel_file}（不会删除 plugins 目录）/ loose ${rel_file} in BepInEx/plugins (will never delete plugins folder)"
                    if ask_to_delete "  仅删掉这一个文件（${rel_file}）？/ delete only this file?"; then
                        rm -f "$lf"
                        ok "删掉了 / removed ${rel_file}"
                        REMOVED_ANY=1
                        warn "若 BepInEx/plugins 根目录还有散落的 data / languages / music，请按需自行清理 / check for any loose data/languages/music files in BepInEx/plugins"
                    else
                        warn "留着了：${rel_file}；不用请自己删掉 / kept: ${rel_file}"
                    fi
                done
            fi
            if [ "${#OTHER_DIRS[@]}" -gt 0 ]; then
                for od in "${OTHER_DIRS[@]}"; do
                    rel_dir="${od#"$GAME_DIR"/}"
                    warn "在非标准目录发现另一份 Godhome.dll：${rel_dir}（可能混有其他文件，未自动删除）/ found Godhome.dll in non-standard folder: ${rel_dir}"
                    if ask_to_delete "  删掉这个目录（${rel_dir}）？/ delete this folder?"; then
                        rm -rf "$od"
                        ok "删掉了 / removed ${rel_dir}"
                        REMOVED_ANY=1
                    else
                        warn "留着了：${rel_dir}；确认无其他模组后再自行删掉 / kept: ${rel_dir}"
                    fi
                done
            fi
            if [ "$REMOVED_ANY" -eq 1 ]; then
                ok "卸载了 / uninstalled"
                say "前置插件（DataManager、I18N、UnitySceneRepacker）和 BepInEx 留着了，别的模组可能也在用；不要了可以删 BepInEx/plugins 里对应的文件夹。如果连 BepInEx 也一并删掉，记得把 Steam 启动选项里的 run_bepinex.sh 清空。神居存档还在原来的槽里，不要了在游戏里删。" \
                    "Dependencies and BepInEx were kept. If you also remove BepInEx, remember to clear Steam Launch Options. The Godhome save stays in its slot; delete it in game if you like."
            fi
        fi
    fi
    exit 0
fi

HK1_DIR=''
if [ "$NO_REPACKER" -eq 0 ]; then
    HK1_DIR="$(find_hk1 "$GAME_DIR" || true)"
fi
NEED_REPACKER=0
if [ "$NO_REPACKER" -eq 0 ] && { [ "$WITH_REPACKER" -eq 1 ] || [ -n "$HK1_DIR" ]; }; then
    NEED_REPACKER=1
fi

say "要装 / will install:"
printf '  - BepInEx 5（没装的话 / if missing）\n'
printf '  - DataManager 1.2.2、I18N 1.1.1（缺的话 / if missing）\n'
if [ -n "$HK1_DIR" ]; then
    printf '  - UnitySceneRepacker 0.3.0（找到前作 / Hollow Knight found: %s）\n' "$HK1_DIR"
elif [ "$NEED_REPACKER" -eq 1 ]; then
    printf '  - UnitySceneRepacker 0.3.0（按 --with-repacker 强制安装 / forced by --with-repacker）\n'
fi
printf '  - 织忆圣所 / The Loom of Recollection %s\n' "$MOD_VERSION"
if [ "$NO_REPACKER" -eq 0 ] && [ "$NEED_REPACKER" -eq 0 ]; then
    say "  （没找到前作《空洞骑士》，不装 UnitySceneRepacker；圣所用丝之歌的素材。若前作装在别处，可加 --with-repacker 并在 cfg 填写 Hk1GameDir。）" \
        "  (Hollow Knight not found: the sanctum uses Silksong assets. Pass --with-repacker if HK1 is in a custom folder.)"
fi

if ! ask "开始安装？/ install now?"; then
    say "取消了，什么都没改。" "Cancelled, nothing changed."
    exit 0
fi

# 在主进程里提前建立临时目录，让子 shell 继承 WORK_DIR，退出时 trap cleanup 才能彻底清理。
ensure_work_dir

install_bepinex "$GAME_DIR"
for spec in "${DEP_NAMES[@]}"; do
    install_plugin "$GAME_DIR" "$spec"
done
if [ "$NEED_REPACKER" -eq 1 ]; then
    install_plugin "$GAME_DIR" "$REPACKER_SPEC"
fi
install_godhome "$GAME_DIR"

printf '\n%s全部装好了。/ All done.%s\n' "$C_GREEN" "$C_RESET"
print_launch_notes "$GAME_DIR"
printf '\n'
say "启动游戏 → 主菜单选一个空的存档槽 → “模式选择”里选「织忆圣所」。" \
    "Start the game → pick an empty save slot → choose \"The Loom of Recollection\"."
