#!/bin/bash
# SigLink @RELEASE@ setup for macOS and Linux (Wine): install the SigmaStudio plugin into a
# Wine prefix, then flash the bridge board. Counterpart of install.bat / siglink-setup.ps1.
# Needs bash 3.2+, POSIX tools, no root. ASCII only.
#
#   ./install.sh                  plugin + firmware
#   ./install.sh --plugin-only    only the plugin
#   ./install.sh --firmware-only  only the firmware
#   ./uninstall.sh                remove the plugin (the board firmware is left as is)

# Filled in by release/build_site.py (fill_at).
SITE_URL='@SITE_URL@'
ESPTOOL_VERSION='@ESPTOOL_VERSION@'
ESPTOOL_BASE_URL='@ESPTOOL_BASE_URL@'
ESPTOOL_SHA256_MACOS_ARM64='@ESPTOOL_SHA256_MACOS_ARM64@'
ESPTOOL_SHA256_MACOS_AMD64='@ESPTOOL_SHA256_MACOS_AMD64@'
ESPTOOL_SHA256_LINUX_AMD64='@ESPTOOL_SHA256_LINUX_AMD64@'
ESPTOOL_SHA256_LINUX_AARCH64='@ESPTOOL_SHA256_LINUX_AARCH64@'

# Test hooks: SIGLINK_WAIT_SCALE (percent applied to every wait), SIGLINK_SYSFS, SIGLINK_DEV.
WAIT_SCALE="${SIGLINK_WAIT_SCALE:-100}"

PLUGIN_ONLY=0
FIRMWARE_ONLY=0
FORCE=0
UNINSTALL=0
PORT=''
PREFIX=''
ESPTOOL_PATH=''

# --- output ------------------------------------------------------------------

if [ -t 1 ]; then
  C_CYAN=$(printf '\033[36m'); C_GREEN=$(printf '\033[32m'); C_YELLOW=$(printf '\033[33m')
  C_RED=$(printf '\033[31m'); C_OFF=$(printf '\033[0m')
else
  C_CYAN=''; C_GREEN=''; C_YELLOW=''; C_RED=''; C_OFF=''
fi

say()  { printf '%s\n' "$*"; }
step() { printf '\n%s== %s%s\n' "$C_CYAN" "$*" "$C_OFF"; }
ok()   { printf '%s   OK   %s%s\n' "$C_GREEN" "$*" "$C_OFF"; }
warn() { printf '%s   WARN %s%s\n' "$C_YELLOW" "$*" "$C_OFF"; }
# fail MESSAGE...: each argument is printed on its own line; first one after "FAILED: ".
fail() {
  printf '\n%sFAILED: %s%s\n' "$C_RED" "$1" "$C_OFF"
  shift
  for line in "$@"; do printf '   %s\n' "$line"; done
  exit 1
}

usage() {
  cat <<'USAGE'
Usage: install.sh [options]
  --plugin-only     only install the SigmaStudio plugin
  --firmware-only   only flash the board
  --force           flash even when the board already runs this firmware
  --port DEV        use this serial port instead of auto-detect
  --prefix DIR      Wine prefix (default: $WINEPREFIX, then ~/.wine)
  --esptool PATH    use this esptool instead of downloading one
  --uninstall       remove the plugin (the board firmware is left as is)
  -h, --help        this help
USAGE
}

# wait_until SECONDS CMD...: poll CMD once a second until it succeeds; SECONDS 0 = no limit.
# Every wait is scaled by SIGLINK_WAIT_SCALE percent (tests). Returns 1 on timeout.
wait_until() {
  local limit="$1" n=0 nap
  shift
  nap=$(awk -v s="$WAIT_SCALE" 'BEGIN { printf "%.3f", s / 100 }')
  while ! "$@"; do
    n=$((n + 1))
    if [ "$limit" -gt 0 ] && [ "$n" -ge "$limit" ]; then return 1; fi
    sleep "$nap"
  done
  return 0
}

# --- options -----------------------------------------------------------------

need_arg() { [ $# -ge 2 ] || { usage; fail "Option $1 needs a value."; }; }

while [ $# -gt 0 ]; do
  case "$1" in
    --plugin-only) PLUGIN_ONLY=1 ;;
    --firmware-only) FIRMWARE_ONLY=1 ;;
    --force) FORCE=1 ;;
    --uninstall) UNINSTALL=1 ;;
    --port) need_arg "$@"; PORT="$2"; shift ;;
    --prefix) need_arg "$@"; PREFIX="$2"; shift ;;
    --esptool) need_arg "$@"; ESPTOOL_PATH="$2"; shift ;;
    -h|--help) usage; exit 0 ;;
    *) usage; fail "Unknown option: $1" ;;
  esac
  shift
done
if [ "$PLUGIN_ONLY" = 1 ] && [ "$FIRMWARE_ONLY" = 1 ]; then
  fail '--plugin-only and --firmware-only exclude each other.'
fi
[ -n "$PREFIX" ] || PREFIX="${WINEPREFIX:-$HOME/.wine}"

# --- package guards and manifest ----------------------------------------------

ROOT=$(cd "$(dirname "$0")" && pwd) || fail 'Cannot find the folder of this script.'

if [ ! -f "$ROOT/manifest.json" ]; then
  if [ -f "$ROOT/../build_site.py" ]; then
    fail 'this is the package TEMPLATE in the source repo (release/package), not a release.' \
      'Build it:  python release/build_site.py' \
      "(or download it from $SITE_URL)" \
      'then run:  dist/SigLink-<release>-<chip>/install.sh'
  fi
  fail "incomplete SigLink package (manifest.json missing in $ROOT)." \
    'Extract the whole zip again and run install.sh from the extracted folder.'
fi

# manifest_get KEY: value of a string field of the flat manifest.json (one key per line).
manifest_get() {
  sed -n 's/^[[:space:]]*"'"$1"'"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' "$ROOT/manifest.json" | head -n 1
}

CHIP=$(manifest_get chip); [ -n "$CHIP" ] || CHIP=esp32c3
FIRMWARE_FILE=$(manifest_get firmwareFile)
FIRMWARE_VERSION=$(manifest_get firmwareVersion)
PLUGIN_VERSION=$(manifest_get pluginVersion)
SS_VERSION=$(manifest_get sigmaStudioVersion); [ -n "$SS_VERSION" ] || SS_VERSION=4.7
DLL_NAME=SigLink.dll
GUIDE_URL="$SITE_URL/en/guide/wine/"

# --- 1. plugin ----------------------------------------------------------------

SS_EXE="$PREFIX/drive_c/Program Files/Analog Devices/SigmaStudio $SS_VERSION/SStudio.exe"
WIN_USER=''
ADDINS_XML=''
PLUGIN_DIR=''

sigmastudio_running() { ps -A -o command= 2>/dev/null | grep -qi 'SStudio[.]exe'; }
sigmastudio_closed() { ! sigmastudio_running; }

wait_sigmastudio_closed() {
  sigmastudio_running || return 0
  warn 'SigmaStudio is running. It locks the plugin, holds the serial port and rewrites addins.xml.'
  say '   Close SigmaStudio; this continues by itself (Ctrl+C to quit).'
  wait_until 0 sigmastudio_closed
}

# find_prefix_user: sets WIN_USER, ADDINS_XML, PLUGIN_DIR; fails when the prefix is not usable.
find_prefix_user() {
  local d name
  if [ ! -f "$SS_EXE" ]; then
    fail "SigmaStudio $SS_VERSION not found in the Wine prefix: $PREFIX" \
      'Install it there first, or pick the prefix with --prefix DIR.' \
      "Guide: $GUIDE_URL"
  fi
  for d in "$PREFIX"/drive_c/users/*/; do
    name=$(basename "$d")
    [ "$name" = Public ] && continue
    if [ -f "${d}AppData/Roaming/Analog Devices/SigmaStudio $SS_VERSION/addins.xml" ]; then
      WIN_USER="$name"
      break
    fi
  done
  if [ -z "$WIN_USER" ]; then
    fail "SigmaStudio $SS_VERSION add-in list (addins.xml) not found in the prefix: $PREFIX" \
      "Start SigmaStudio once, close it, then run this again."
  fi
  case "$WIN_USER" in
    *[\"\&\<\>]*) fail "Unsupported character in the Windows user name: $WIN_USER" ;;
  esac
  ADDINS_XML="$PREFIX/drive_c/users/$WIN_USER/AppData/Roaming/Analog Devices/SigmaStudio $SS_VERSION/addins.xml"
  PLUGIN_DIR="$PREFIX/drive_c/users/$WIN_USER/AppData/Local/SigLink/plugin"
}

# prepare_addins ENTRY: drop every SigLink <addin> line of addins.xml (any attribute order, any
# case); with ENTRY, add it as a new line before </addins>. Everything else stays byte-identical
# (CRLF, BOM). prepare_addins writes the result to a temp file (nothing else is touched, so a
# file it cannot handle fails cleanly); commit_addins makes a backup and moves it into place.
# Sets REWRITE_DROPPED to the number of dropped entries.
prepare_addins() {
  local tmp="$ADDINS_XML.siglink-tmp.$$" rc dropped nl=1
  # A file without a final newline keeps none (awk prints records without ORS, see below).
  [ -z "$(tail -c 1 "$ADDINS_XML")" ] || nl=0
  dropped=$(SL_ENTRY="$1" SL_NL="$nl" LC_ALL=C awk '
    BEGIN { entry = ENVIRON["SL_ENTRY"]; indent = "  "; dropped = 0; bad = 0; done = (entry == ""); ORS = ""; sep = "" }
    {
      if (NR == 1) crlf = ($0 ~ /\r$/)
      low = tolower($0)
      named = (low ~ /[ \t]name[ \t]*=[ \t]*["'"'"']siglink[.]dll["'"'"']/)
      if (named && (low !~ /<addin[ \t]/ || low ~ /<!--/ || low ~ /-->/)) { bad = 1 }
      if (named && low ~ /<addin[ \t]/) { dropped++; next }
      if (!done && low ~ /^[ \t]*<\/addins>/) {
        eol = crlf ? "\r" : ""
        printf "%s%s", sep indent entry, eol > OUT
        sep = "\n"
        done = 1
      }
      printf "%s%s", sep, $0 > OUT
      sep = "\n"
    }
    END { if (ENVIRON["SL_NL"] == "1") printf "\n" > OUT
      if (bad) exit 3; if (!done) exit 4; print dropped }
  ' OUT="$tmp" "$ADDINS_XML") ; rc=$?
  if [ "$rc" -ne 0 ]; then
    rm -f "$tmp"
    if [ "$rc" = 3 ]; then
      fail "A SigLink entry in addins.xml is spread over several lines or inside a comment: $ADDINS_XML" \
        'Remove it by hand (or put it on one line, outside comments), then run this again. Nothing was changed.'
    fi
    fail "addins.xml has no </addins> line to add the entry to: $ADDINS_XML" 'Nothing was changed.'
  fi
  REWRITE_DROPPED="$dropped"
}

commit_addins() {
  local tmp="$ADDINS_XML.siglink-tmp.$$"
  cp "$ADDINS_XML" "$ADDINS_XML.siglink-backup" || fail "Cannot write the backup next to $ADDINS_XML"
  mv -f "$tmp" "$ADDINS_XML" || fail "Cannot write $ADDINS_XML"
}

install_plugin() {
  step "Plugin -> SigmaStudio $SS_VERSION"
  find_prefix_user
  wait_sigmastudio_closed
  prepare_addins "<addin name=\"$DLL_NAME\" path=\"C:\\users\\$WIN_USER\\AppData\\Local\\SigLink\\plugin\" Enabled=\"True\" />"
  mkdir -p "$PLUGIN_DIR" || fail "Cannot create $PLUGIN_DIR"
  cp "$ROOT/plugin/$DLL_NAME" "$PLUGIN_DIR/$DLL_NAME" ||
    fail "Cannot write $PLUGIN_DIR/$DLL_NAME" 'Is SigmaStudio still running?'
  ok "copied $DLL_NAME $PLUGIN_VERSION to $PLUGIN_DIR"
  commit_addins
  if [ "$REWRITE_DROPPED" -gt 0 ]; then
    ok 'existing SigLink registration replaced (addins.xml backup: addins.xml.siglink-backup)'
  else
    ok 'registered in addins.xml (backup: addins.xml.siglink-backup)'
  fi
}

uninstall_plugin() {
  step 'Remove the SigLink plugin'
  find_prefix_user
  wait_sigmastudio_closed
  prepare_addins ''
  commit_addins
  if [ "$REWRITE_DROPPED" -gt 0 ]; then
    ok 'removed from addins.xml (backup: addins.xml.siglink-backup)'
  else
    ok 'was not registered in addins.xml'
  fi
  rm -rf "$PLUGIN_DIR" || fail "Cannot remove $PLUGIN_DIR"
  ok "removed $PLUGIN_DIR"
  say '   The board firmware is left as is.'
}

# --- 2. firmware: board detection and esptool ---------------------------------

SYSFS="${SIGLINK_SYSFS:-/sys}"
DEV_DIR="${SIGLINK_DEV:-/dev}"
OS_NAME=$(uname -s 2>/dev/null)
BRIDGE_PORT=''
ESPTOOL=''

# find_ports PID: device paths of USB devices with VID 303a and this PID (4 hex digits), one
# per line. Other vendors' ports are never listed, so they are never opened.
find_ports() {
  local want="$1" d vid pid out
  if [ "$OS_NAME" = Darwin ]; then
    for cls in IOUSBHostDevice IOUSBDevice; do
      out=$(ioreg -r -c "$cls" -l 2>/dev/null | awk -v want="$want" '
        /\+-o / { if ($0 ~ /<class (IOUSBHostDevice|IOUSBDevice)[,>]/) { vid = ""; pid = "" } }
        /"idVendor" = / { vid = $NF + 0 }
        /"idProduct" = / { pid = $NF + 0 }
        /"IOCalloutDevice" = / {
          p = $NF; gsub(/"/, "", p)
          if (vid == 12346 && sprintf("%04x", pid) == want) print p
        }')
      [ -n "$out" ] && { printf '%s\n' "$out"; return 0; }
    done
    return 0
  fi
  for d in "$SYSFS"/class/tty/ttyACM*; do
    [ -e "$d/device" ] || continue
    vid=''; pid=''
    read -r vid < "$d/device/../idVendor" 2>/dev/null
    read -r pid < "$d/device/../idProduct" 2>/dev/null
    vid=$(printf '%s' "$vid" | tr 'A-F' 'a-f'); pid=$(printf '%s' "$pid" | tr 'A-F' 'a-f')
    if [ "$vid" = 303a ] && [ "$pid" = "$want" ]; then printf '%s\n' "$DEV_DIR/$(basename "$d")"; fi
  done
}

fail_no_board() {
  fail 'no SigLink board found (USB VID 303A / PID 1001).' \
    "- Plug the board in with a USB DATA cable (charge-only cables do not work), straight into the board's USB connector." \
    '- Try another USB port or cable; avoid unpowered hubs.' \
    "- Then run this again (or: install.sh --port /dev/...)."
}

# select_bridge [allow-none]: sets BRIDGE_PORT. --port wins (must exist); several bridges and
# no --port: ask. With allow-none and no board, returns 1 instead of failing.
select_bridge() {
  local ports n i p count
  BRIDGE_PORT=''
  if [ -n "$PORT" ]; then
    [ -e "$PORT" ] || fail "Port not found: $PORT"
    BRIDGE_PORT="$PORT"
    return 0
  fi
  ports=$(find_ports 1001)
  if [ -z "$ports" ]; then
    [ -n "$1" ] && return 1
    fail_no_board
  fi
  count=$(printf '%s\n' "$ports" | wc -l | tr -d ' ')
  if [ "$count" = 1 ]; then BRIDGE_PORT="$ports"; return 0; fi
  say '   Several boards are connected:'
  i=0
  for p in $ports; do i=$((i + 1)); say "     [$i] $p"; done
  printf '   Which one to flash? 1..%s ' "$count"
  read -r n || n=''
  case "$n" in ''|*[!0-9]*) fail 'Cancelled.' ;; esac
  if [ "$n" -lt 1 ] || [ "$n" -gt "$count" ]; then fail 'Cancelled.'; fi
  BRIDGE_PORT=$(printf '%s\n' "$ports" | sed -n "${n}p")
}

# check_port_access DEV: Linux only, needs read and write permission on the node.
check_port_access() {
  [ "$OS_NAME" = Darwin ] && return 0
  [ -e "$1" ] || fail "Port not found: $1"
  if [ ! -r "$1" ] || [ ! -w "$1" ]; then
    fail "No permission to use $1." \
      'Add yourself to the serial group once, then log out and in again:' \
      '  sudo usermod -aG dialout $USER' \
      '(Arch and some others call the group uucp.)'
  fi
}

file_sha256() {
  if command -v shasum >/dev/null 2>&1; then shasum -a 256 "$1" | awk '{print $1}'
  else sha256sum "$1" | awk '{print $1}'; fi
}

# download URL FILE
download() {
  if command -v curl >/dev/null 2>&1; then curl -fL --retry 2 -o "$2" "$1"
  elif command -v wget >/dev/null 2>&1; then wget -O "$2" "$1"
  else return 127; fi
}

# get_esptool: sets ESPTOOL to an executable whose SHA-256 matches the pinned value.
get_esptool() {
  local arch plat want dir exe part got size
  if [ -n "$ESPTOOL_PATH" ]; then
    [ -f "$ESPTOOL_PATH" ] && [ -x "$ESPTOOL_PATH" ] || fail "esptool not found or not executable (--esptool): $ESPTOOL_PATH"
    ESPTOOL="$ESPTOOL_PATH"
    return 0
  fi
  arch=$(uname -m 2>/dev/null)
  case "$OS_NAME/$arch" in
    Darwin/arm64) plat=macos-arm64; want="$ESPTOOL_SHA256_MACOS_ARM64" ;;
    Darwin/x86_64) plat=macos-amd64; want="$ESPTOOL_SHA256_MACOS_AMD64" ;;
    Linux/x86_64) plat=linux-amd64; want="$ESPTOOL_SHA256_LINUX_AMD64" ;;
    Linux/aarch64|Linux/arm64) plat=linux-aarch64; want="$ESPTOOL_SHA256_LINUX_AARCH64" ;;
    *) fail "No prebuilt esptool for $OS_NAME $arch." \
         'Install esptool yourself and pass it with --esptool PATH.' ;;
  esac
  if [ "$OS_NAME" = Darwin ]; then dir="$HOME/Library/Caches/SigLink/esptool-$ESPTOOL_VERSION"
  else dir="${XDG_CACHE_HOME:-$HOME/.cache}/siglink/esptool-$ESPTOOL_VERSION"; fi
  exe="$dir/esptool"
  part="$dir/esptool.part"
  if [ ! -f "$exe" ] || [ "$(file_sha256 "$exe")" != "$want" ]; then
    mkdir -p "$dir" || fail "Cannot create $dir"
    rm -f "$exe" "$part"
    say "   Downloading esptool $ESPTOOL_VERSION ($plat); this happens once, it is cached in $dir"
    if ! download "$ESPTOOL_BASE_URL/esptool-$ESPTOOL_VERSION-$plat" "$part"; then
      rm -f "$part"
      fail "Download of esptool failed ($ESPTOOL_BASE_URL/esptool-$ESPTOOL_VERSION-$plat)." \
        'Check the network (and that curl or wget exists), or pass your own with --esptool PATH.'
    fi
    got=$(file_sha256 "$part")
    if [ "$got" != "$want" ]; then
      rm -f "$part"
      fail 'Downloaded esptool does not match its pinned SHA-256; it was deleted.' \
        "expected $want" "got      $got"
    fi
    chmod +x "$part" && mv -f "$part" "$exe" || fail "Cannot install esptool into $dir"
    size=$(wc -c < "$exe" | tr -d ' ')
    ok "esptool downloaded ($size bytes)"
  fi
  [ "$OS_NAME" = Darwin ] && { xattr -d com.apple.quarantine "$exe" >/dev/null 2>&1 || true; }
  ESPTOOL="$exe"
}

firmware_phase() {
  local board rom
  step "Firmware $FIRMWARE_VERSION -> board"
  if ! select_bridge allow-none; then
    rom=$(find_ports 0002 | head -n 1)
    [ -n "$rom" ] || fail_no_board
    ok "ESP32-S2 in download mode (ROM) on $rom"
    BRIDGE_PORT="$rom"
  else
    ok "board on $BRIDGE_PORT"
  fi
  board="$BRIDGE_PORT"
  check_port_access "$board"
  get_esptool
  say "   esptool: $ESPTOOL"
}

# --- main -----------------------------------------------------------------------

say "SigLink @RELEASE@ setup ($CHIP)"
if [ "$UNINSTALL" = 1 ]; then
  uninstall_plugin
  say ''
  exit 0
fi
[ "$FIRMWARE_ONLY" = 1 ] || install_plugin
[ "$PLUGIN_ONLY" = 1 ] || firmware_phase
say ''
ok 'done'
exit 0
