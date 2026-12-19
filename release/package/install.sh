#!/bin/bash
# SigLink @RELEASE@ setup for macOS and Linux (Wine): install the SigmaStudio plugin into a
# Wine prefix, then flash the bridge board. Counterpart of install.bat / siglink-setup.ps1.
# Needs bash 3.2+, POSIX tools, no root. ASCII only.
#
#   ./install.sh                  plugin + firmware
#   ./install.sh --plugin-only    only the plugin
#   ./install.sh --firmware-only  only the firmware
#   ./uninstall.sh                remove the plugin (the board firmware is left as is)

# Re-run under bash when started as `sh install.sh` (dash has no here-strings).
[ -n "$BASH_VERSION" ] || exec bash "$0" "$@"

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
      tmp = low; ntag = gsub(/<addin[ \t]/, "", tmp)
      if (named && (ntag != 1 || low ~ /<!--/ || low ~ /-->/)) { bad = 1 }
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
      fail "A SigLink entry in addins.xml is spread over several lines, shares its line with another add-in, or is inside a comment: $ADDINS_XML" \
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
        }' | awk '!seen[$0]++')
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
  [ -t 0 ] || printf '\n'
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

# --- 3. firmware: HELLO / wiring checks (SigLinkCli under Wine) and flashing ---------

WINE="${WINE:-}"
CHECKS=0            # 1 when SigLinkCli can be run (Wine + usable prefix)
CLI_OUT=''; CLI_RC=0
INFO_FW=''; INFO_CAPS=''; PROBE_RC=1; FOUND_PORT=''; ROM=''; FW_BIN=''
CR=$(printf '\r')

# find_wine: $WINE (authoritative when set), else wine on PATH, else a Wine.app bundle.
find_wine() {
  local w app
  if [ -n "$WINE" ]; then
    w=$(command -v "$WINE" 2>/dev/null) && [ -x "$w" ] && { WINE="$w"; return 0; }
    WINE=''; return 1
  fi
  if w=$(command -v wine 2>/dev/null); then WINE="$w"; return 0; fi
  for app in Stable Devel Staging; do
    w="/Applications/Wine $app.app/Contents/Resources/wine/bin/wine"
    [ -x "$w" ] && { WINE="$w"; return 0; }
  done
  return 1
}

setup_checks() {
  local why=''
  if [ ! -f "$ROOT/tools/siglinkcli/SigLinkCli.exe" ]; then why='SigLinkCli.exe is missing from this package'
  elif [ ! -d "$PREFIX/drive_c" ]; then why="not a Wine prefix: $PREFIX"
  elif ! find_wine; then why='Wine not found'
  fi
  if [ -n "$why" ]; then
    warn "version / wiring check skipped ($why)."
    say '   Afterwards check in SigmaStudio that the SigLink block shows the firmware version.'
    return 0
  fi
  CHECKS=1
}

# run_cli DEV ARGS...: SigLinkCli under Wine, only on that device. Sets CLI_OUT (stdout only,
# CRs removed) and CLI_RC.
run_cli() {
  local dev="$1"
  shift
  CLI_OUT=$(WINEPREFIX="$PREFIX" WINEDEBUG=-all "$WINE" "$ROOT/tools/siglinkcli/SigLinkCli.exe" \
    --port "$dev" "$@" 2>/dev/null </dev/null)
  CLI_RC=$?
  CLI_OUT=${CLI_OUT//"$CR"/}
}

# bridge_probe DEV: HELLO. Sets INFO_FW, INFO_CAPS. 0 = SigLink bridge, 1 = none, 2 = unavailable.
bridge_probe() {
  local tag fw cw caps rest
  INFO_FW=''; INFO_CAPS=''
  [ "$CHECKS" = 1 ] || return 2
  run_cli "$1" hello
  case "$CLI_RC" in
    0) read -r tag fw cw caps rest <<< "$CLI_OUT"
       if [ "$tag" = fw ] && [ -n "$fw" ]; then INFO_FW="$fw"; INFO_CAPS="$caps"; return 0; fi
       return 2 ;;
    1) return 1 ;;
    *) return 2 ;;
  esac
}

# is_bridge_port DEV: DEV exists and is a current 303a:1001 port (or the one given with --port).
is_bridge_port() {
  [ -e "$1" ] || return 1
  [ -n "$PORT" ] && [ "$1" = "$PORT" ] && return 0
  find_ports 1001 | grep -qxF "$1"
}

# bridge_ready DEV: a 303a:1001 device that answers HELLO (or HELLO is unavailable). For wait_until.
bridge_ready() {
  is_bridge_port "$1" || return 1
  bridge_probe "$1"
  PROBE_RC=$?
  [ "$PROBE_RC" = 0 ] && return 0
  [ "$PROBE_RC" = 2 ] && [ "$CHECKS" = 0 ] && return 0
  return 1
}

# any_bridge_ready PREFERRED: some 303a:1001 device is a ready bridge (the preferred one first).
any_bridge_ready() {
  local list p
  PROBE_RC=1
  list=$(find_ports 1001)
  if [ -n "$1" ] && printf '%s\n' "$list" | grep -qxF "$1"; then list="$1"; fi
  for p in $list; do
    if bridge_ready "$p"; then FOUND_PORT="$p"; return 0; fi
  done
  return 1
}

# same_or_new_bridge DEV: DEV is a ready bridge again, or the board re-enumerated under a new name.
same_or_new_bridge() {
  if bridge_ready "$1"; then FOUND_PORT="$1"; return 0; fi
  any_bridge_ready "$1"
}

# wait_bridge DEV SECONDS / wait_any_bridge PREFERRED SECONDS: set FOUND_PORT and INFO_*.
# If the device is there but SigLinkCli keeps failing, go on unverified (INFO_FW empty).
wait_bridge() {
  FOUND_PORT="$1"
  PROBE_RC=1
  wait_until "$2" same_or_new_bridge "$1" && return 0
  [ "$PROBE_RC" = 2 ] && is_bridge_port "$1" && { FOUND_PORT="$1"; INFO_FW=''; return 0; }
  return 1
}

wait_any_bridge() {
  local p
  wait_until "$2" any_bridge_ready "$1" && return 0
  p=$(find_ports 1001 | head -n 1)
  [ "$PROBE_RC" = 2 ] && [ -n "$p" ] && { FOUND_PORT="$p"; INFO_FW=''; return 0; }
  return 1
}

report_bridge() {
  if [ -n "$INFO_FW" ]; then ok "bridge answers: SigLink fw $INFO_FW on $1 (caps $INFO_CAPS)"
  else ok "board is back on $1 (firmware version not verified)"; fi
}

# ask_yes_no QUESTION: default No; closed stdin counts as No.
ask_yes_no() {
  local a
  printf '   %s [y/N] ' "$1"
  read -r a || { printf '\n'; return 1; }
  [ -t 0 ] || printf '\n'
  a=$(printf '%s' "$a" | tr -d ' \t')
  case "$a" in [yY]*) return 0 ;; esac
  return 1
}

# confirm_flash DEV: 0 = flash it, 1 = already up to date and the user does not want to re-flash.
confirm_flash() {
  bridge_probe "$1"
  case $? in
    0) say "   currently running SigLink fw $INFO_FW"
       if [ "$INFO_FW" = "$FIRMWARE_VERSION" ] && [ "$FORCE" != 1 ]; then
         if ! ask_yes_no "This board already runs fw $INFO_FW. Flash it again anyway?"; then
           ok 'firmware already up to date'
           return 1
         fi
       fi ;;
    1) say '   no SigLink firmware on it yet (or it does not answer)' ;;
    *) [ "$CHECKS" = 1 ] && warn "version / wiring check skipped (SigLinkCli failed, exit $CLI_RC); flashing." ;;
  esac
  return 0
}

test_wiring() {
  [ "$CHECKS" = 1 ] || return 0
  run_cli "$1" probe 0x34
  case "$CLI_RC" in
    0) ok 'ADAU1701 answers at I2C 0x34' ;;
    3) warn 'I2C bus stuck low: is the DSP board powered? Are SDA/SCL swapped?' ;;
    1|4) warn 'No ADAU1701 at I2C 0x34: check power, SDA/SCL/GND wiring and pull-ups (see the guide).' ;;
    *) warn "wiring check skipped (SigLinkCli failed, exit $CLI_RC)"; return 0 ;;
  esac
  run_cli "$1" probe 0x50
  if [ "$CLI_RC" = 0 ]; then ok 'self-boot EEPROM answers at I2C 0x50'
  else say '   (no EEPROM at 0x50: Write Program / Backup / Restore will not be available)'; fi
}

# esptool_failed RC DEV HINT: stop with the usual advice.
esptool_failed() {
  fail "esptool failed (exit $1)." \
    "- Close every program that may use $2 (SigmaStudio, serial monitors, Arduino IDE...)." \
    "$3"
}

no_answer() {
  fail 'The board did not answer after flashing. Unplug/replug it and run install.sh --firmware-only again.'
}

flash_c3() {
  local board rc
  select_bridge
  board="$BRIDGE_PORT"
  ok "board on $board"
  check_port_access "$board"
  get_esptool
  say "   esptool: $ESPTOOL"
  confirm_flash "$board" || { test_wiring "$board"; return 0; }
  say '   flashing (about 15 s)...'
  "$ESPTOOL" --chip esp32c3 --port "$board" --baud 460800 --before default_reset --after hard_reset \
    write_flash 0x0 "$FW_BIN"
  rc=$?
  [ "$rc" = 0 ] || esptool_failed "$rc" "$board" \
    '- If it still fails: hold the BOOT button, plug the C3 in, release BOOT, run again (download mode).'
  ok 'flashed'
  say '   waiting for the bridge to restart...'
  wait_bridge "$board" 15 || no_answer
  report_bridge "$FOUND_PORT"
  test_wiring "$FOUND_PORT"
}

rom_ready() { ROM=$(find_ports 0002 | head -n 1); [ -n "$ROM" ]; }

flash_s2() {
  local name='' rc still got=0
  ROM=''
  if [ -n "$PORT" ]; then
    # --port may name the bridge itself or an S2 already in download mode
    if find_ports 0002 | grep -qxF "$PORT"; then ROM="$PORT"; else select_bridge; name="$BRIDGE_PORT"; fi
  elif select_bridge allow-none; then
    name="$BRIDGE_PORT"
  else
    rom_ready
  fi
  if [ -n "$name" ]; then ok "board on $name"; check_port_access "$name"
  elif [ -n "$ROM" ]; then ok "ESP32-S2 already in download mode (ROM) on $ROM"; check_port_access "$ROM"
  else say '   no SigLink ESP32-S2 found'; fi
  get_esptool
  say "   esptool: $ESPTOOL"

  if [ -n "$name" ]; then
    confirm_flash "$name" || { test_wiring "$name"; return 0; }
    say '   switching the board to download mode...'
    # esptool resets a PID 1001 port into the ROM loader with its normal DTR/RTS sequence; the
    # port then vanishes, so this call is expected to fail.
    "$ESPTOOL" --chip esp32s2 --port "$name" --before default_reset --after no_reset chip_id >/dev/null 2>&1
    wait_until 10 rom_ready || { ROM=''; warn 'the board did not switch to download mode by itself'; }
  fi
  if [ -z "$ROM" ]; then
    say ''
    say '   Put the S2 Mini in download mode by hand:'
    say '     1. hold the button marked 0'
    say '     2. press and release the button marked RST'
    say '     3. release 0'
    say '   Waiting up to 60 s for it (Ctrl+C to quit)...'
    wait_until 60 rom_ready || fail 'No ESP32-S2 in download mode (USB VID 303A / PID 0002).' \
      "- Use a USB DATA cable, plugged straight into the S2 Mini's USB-C." \
      '- Hold 0, press RST, release 0, and run this again.'
  fi
  ok "download mode on $ROM"
  check_port_access "$ROM"
  sleep "$(awk -v s="$WAIT_SCALE" 'BEGIN { printf "%.3f", s / 200 }')"

  say '   flashing (about 20 s)...'
  "$ESPTOOL" --chip esp32s2 --port "$ROM" --before no_reset --after hard_reset write_flash 0x0 "$FW_BIN"
  rc=$?
  [ "$rc" = 0 ] || esptool_failed "$rc" "$ROM" \
    '- Put the board in download mode by hand (hold 0, press RST, release 0) and run install.sh --firmware-only again.'
  ok 'flashed'

  say '   waiting for the bridge to start...'
  wait_any_bridge "$name" 15 && got=1
  if [ "$got" = 0 ]; then
    # Still in the ROM (download mode forced by software survives an RTS reset): clear the
    # force-download flag (RTC_CNTL_OPTION1_REG bit 0) and reset with the watchdog.
    still=$(find_ports 0002 | head -n 1)
    if [ -n "$still" ]; then
      say '   still in download mode: leaving it with a watchdog reset...'
      "$ESPTOOL" --chip esp32s2 --port "$still" --before no_reset --after watchdog_reset --no-stub \
        write_mem 0x3F408128 0 0x1 >/dev/null 2>&1
      wait_any_bridge "$name" 15 && got=1
    fi
  fi
  if [ "$got" = 0 ]; then
    say '   Press the RST button on the S2 Mini once (or unplug and replug it).'
    wait_any_bridge "$name" 30 || no_answer
  fi
  report_bridge "$FOUND_PORT"
  test_wiring "$FOUND_PORT"
}

firmware_phase() {
  step "Firmware $FIRMWARE_VERSION -> board"
  wait_sigmastudio_closed   # it holds the serial port; no-op when the plugin step already waited
  FW_BIN="$ROOT/firmware/$FIRMWARE_FILE"
  [ -f "$FW_BIN" ] || fail "Firmware file missing from the package: $FW_BIN"
  setup_checks
  if [ "$CHIP" = esp32s2 ]; then flash_s2; else flash_c3; fi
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
say 'Next: start SigmaStudio, drag the "SigLink" block from Hardware Configuration > Tree ToolBox >'
say 'Communication Channels, and check that it shows "SigLink fw X.Y (/dev/...)" for your board.'
say "Guide: $GUIDE_URL"
exit 0
