# install.sh: plugin + firmware on macOS and Linux

Status: draft for the owner's approval, 2026-12-19. Replaces the earlier draft
`2026-12-19-install-sh-web-flasher-design.md` (install.sh for the plugin + a web flasher),
which the owner turned down: "if the user has downloaded the zip, make the same tool as on
Windows, detect and flash by itself; moving to the web is not convenient".

## Intent

On Windows, `install.bat` in the release zip installs the plugin and flashes the ESP32 in
one run. Under Wine (macOS, Linux) the user copies `SigLink.dll` and edits `addins.xml` by
hand, and needs a Windows PC to flash the firmware. Goal: the same zip, one more script,
`install.sh`, that does on macOS/Linux what `install.bat` does on Windows. The user runs no
other command (standing rule: "Tui không muốn user phải chạy mấy lệnh lẻ này").

## Approaches

- **Chosen: `install.sh` in the zip does everything**: plugin, board detection, version
  check, flashing with a native esptool, wiring check.
- Rejected (owner): plugin by `install.sh`, firmware in the browser (ESP Web Tools). Two
  places to go, Chrome only, no S2 auto-switch, no version or wiring check.
- Rejected: running `install.bat` under Wine. No PowerShell in the prefix, and `esptool.exe`
  under Wine hits the serial problems the plugin had to work around.
- How esptool gets to the user (owner chose the last one):
  - Rejected: bundle the four native esptool binaries in every zip. About +53 MB per zip,
    and macOS Gatekeeper blocks unsigned binaries extracted from a downloaded zip.
  - Rejected: download Espressif's release archive at first run. 48-63 MB per platform
    because it bundles espefuse/espsecure/rfc2217; measured 21-35 s at ~2 MB/s.
  - **Chosen: the SigLink GitHub release carries the bare `esptool` binary per platform
    (~13 MB each, already compressed, ~6-7 s).** `install.sh` downloads the one for this
    machine at first run, checks its SHA-256 (pinned in the script) and caches it. A file
    fetched with `curl` gets no quarantine flag, so Gatekeeper does not interfere.

## Goals

### 1. esptool binaries as release assets

- Platforms and asset names (version from `release.json`, today `v4.14.0`):
  - `esptool-v4.14.0-macos-arm64`, `esptool-v4.14.0-macos-amd64`
  - `esptool-v4.14.0-linux-amd64`, `esptool-v4.14.0-linux-aarch64`
- Each is the unmodified `esptool` file from Espressif's
  `esptool-v4.14.0-<platform>.tar.gz` (or `.zip`) on
  https://github.com/espressif/esptool/releases.
- `release/release.json` pins, per platform, the Espressif archive name, URL and SHA-256 in
  a new `esptoolNative` object keyed by platform; the existing `esptool` (Windows) entry
  keeps its shape, so `get_esptool` and `--packages-from` are unchanged. (Builder's call.)
- Checked 2026-12-19: the macOS arm64 `esptool` v4.14.0 binary carries a Developer ID
  code signature from Espressif, so arm64 launch and Gatekeeper are not a concern.
- `build_site.py`:
  - downloads each archive into its cache (as it does for Windows), checks the pinned
    SHA-256, extracts the single `esptool` file;
  - writes it to `dist/release-assets/` under the asset name, so the existing
    `gh release create ... dist/release-assets/*` uploads it with the zips;
  - computes the SHA-256 of each extracted binary and bakes the four values, the version
    and the download base URL `https://github.com/<repo>/releases/download/v<rel>/` into
    `install.sh` (same `{PLACEHOLDER}` fill as README.txt).
- `--packages-from` (site-only rebuild): the released zips are reused as today; the esptool
  assets are not rebuilt or needed.
- Licence: esptool is GPLv2. The zip already carries `tools/esptool/LICENSE` and
  `SOURCE.txt`; `SOURCE.txt` gains the four archive URLs. THIRD_PARTY_NOTICES already
  covers esptool.

### 2. `install.sh` and `uninstall.sh` in both zips (C3 and S2)

- **Where it runs:** macOS (bash 3.2, BSD tools, no Python, no Homebrew assumed) and Linux
  (x86_64, aarch64). POSIX tools plus `curl` (macOS always; Linux falls back to `wget`) and
  `shasum -a 256` / `sha256sum`. Never `sed -i`. No root.
- **Options** (same meaning as `install.bat`):
  - `--plugin-only`, `--firmware-only`, `--force`
  - `--port DEV` (e.g. `/dev/cu.usbmodem14201`, `/dev/ttyACM0`)
  - `--prefix DIR`: Wine prefix. Default `$WINEPREFIX`, then `~/.wine`.
  - `--esptool PATH`: use this esptool instead of downloading (offline use, and the way
    to test before the GitHub release exists: point it at `dist/release-assets/...`).
  - `--uninstall`, `-h`
  - `uninstall.sh` = `install.sh --uninstall`.
- **Output:** `== Step` headers and `OK` / `WARN` / `FAILED` lines like `siglink-setup.ps1`,
  colour only on a TTY. Exit 0 on success, 1 on failure.
- **Guards** (same as the ps1): run from the source template (`release/package`) or with
  `manifest.json` missing → FAILED with what to do. `manifest.json` is read with
  `sed`/`grep` (flat JSON, written by `build_site.py`).

#### 2a. Plugin

Mirrors `Install-Plugin` / `Uninstall-Plugin` in `siglink-setup.ps1`, inside the prefix:

1. The prefix holds `drive_c/Program Files/Analog Devices/SigmaStudio 4.7/SStudio.exe`.
   If not → FAILED, pointing to the guide (`<site>/en/guide/wine/`). Never touch a prefix
   without SigmaStudio.
2. Find the Windows user folder: the `drive_c/users/<name>` (not `Public`) that has
   `AppData/Roaming/Analog Devices/SigmaStudio 4.7/addins.xml`. None → FAILED "start
   SigmaStudio once, close it, run again".
3. SigmaStudio must not be running (`SStudio.exe` in `ps`): ask to close it and wait, as
   `Wait-SigmaStudioClosed` does.
4. Copy `plugin/SigLink.dll` to `drive_c/users/<name>/AppData/Local/SigLink/plugin/`,
   the same place as on Windows (`%LOCALAPPDATA%\SigLink\plugin`). The plugin log is
   already in `AppData/Local/SigLink/`.
5. Back up `addins.xml` to `addins.xml.siglink-backup`, then: keep the first `<addin>`
   whose name is `SigLink.dll` (case-insensitive) with `path` set to
   `C:\users\<name>\AppData\Local\SigLink\plugin` and `Enabled="True"`, drop the other
   SigLink entries (this also fixes the manual `C:\SigLink` entry from the old guide); if
   none, insert one line before `</addins>`. Other add-ins and the rest of the file stay
   byte-identical. Running twice gives the same file.
6. `--uninstall`: remove every SigLink entry (with backup) and the `SigLink/plugin` folder;
   the firmware is left as is.

#### 2b. Board detection

- Only Espressif USB devices, VID `303a`, are ever opened or passed to a tool. Other serial
  ports (e.g. RP2040 or CP210x ports on the same machine) are never touched.
- PIDs: `1001` = SigLink bridge, or a blank C3 (USB-Serial-JTAG); `0002` = ESP32-S2 ROM
  download mode.
- **Linux:** walk `/sys/class/tty/ttyACM*`, read `idVendor`/`idProduct` from the USB device
  directory above `device`; the port is `/dev/<name>`. The sysfs root is overridable by an
  environment variable for tests.
- **macOS:** `ioreg -r -c IOUSBHostDevice -l` (also `IOUSBDevice` on older macOS): for each
  device with `idVendor` 12346 (0x303a), take its `idProduct` and the `IOCalloutDevice`
  (`/dev/cu.usbmodem*`) below it.
- `--port` skips detection (the given port must still exist). Several bridges and no
  `--port` → list them and ask which one, as `Select-Port` does.
- **Linux permission:** if the port is not readable and writable → FAILED with the
  `sudo usermod -aG dialout $USER` line and "log out and in again". (This is the only
  command the user may have to run, and only on Linux when the group is missing; the
  script cannot do it without root.)

#### 2c. esptool

1. `--esptool PATH` wins. Otherwise the cache:
   `~/Library/Caches/SigLink/esptool-<ver>/esptool` (macOS),
   `${XDG_CACHE_HOME:-~/.cache}/siglink/esptool-<ver>/esptool` (Linux).
2. Platform from `uname -s` / `uname -m`: Darwin arm64 / x86_64, Linux x86_64 / aarch64.
   Anything else → FAILED, suggesting `--esptool`.
3. Missing or wrong SHA-256 in the cache → download `<base>/esptool-<ver>-<platform>` to a
   temp file in the cache folder, check the pinned SHA-256, `chmod +x`, move into place.
   Mismatch → delete it and FAILED. Print the size and that it happens once.
4. On macOS, remove `com.apple.quarantine` from the cached file if present (no error if
   absent).

#### 2d. Firmware

Same flow as `Install-FirmwareC3` / `Install-FirmwareS2`:

- **Version check:** ask the bridge with HELLO (see 2e). Same firmware version and no
  `--force` → "Flash it again anyway? [y/N]"; no → skip to the wiring check.
- **C3:** `esptool --chip esp32c3 --port P --baud 460800 --before default_reset
  --after hard_reset write_flash 0x0 firmware/<file>`, then wait up to 15 s for the bridge
  and print its HELLO. Failure text as in the ps1 (close other programs; BOOT button
  fallback).
- **S2:**
  1. Bridge found (PID 1001): switch it to download mode. The SigLink S2 firmware emulates
     the USB-Serial-JTAG DTR/RTS reset, which is the sequence esptool itself sends on a
     PID 1001 port with `--before default_reset`. So run esptool once on the bridge port
     (e.g. `--chip esp32s2 --before default_reset --after no_reset chip_id`), expect it to
     fail when the port disappears, then wait up to 10 s for a PID 0002 port.
     **To verify on an S2 board (owner).** If it does not switch, a later change may add a
     `siglinkcli s2-download` command (WineSerialIo already has `SetLines`); not in this
     plan. Either way the manual path in step 2 always remains, so the S2 works without
     Wine and without the automatic switch.
  2. No ROM port → the manual steps (hold 0, press RST, release 0), wait 60 s.
  3. `--chip esp32s2 --port ROM --before no_reset --after hard_reset write_flash 0x0 ...`.
  4. Still in ROM after 15 s → `--before no_reset --after watchdog_reset --no-stub
     write_mem 0x3F408128 0 0x1`; still nothing → "press RST once", wait 30 s.
- After flashing, run the wiring check.

#### 2e. HELLO and wiring check through SigLinkCli under Wine

- Bash cannot set DTR/RTS or talk the link protocol, so the zip gains
  `tools/siglinkcli/SigLinkCli.exe` + its `SigLink.dll` (the bench tool, net472 x86).
- Run as `WINEPREFIX=<prefix> wine tools/siglinkcli/SigLinkCli.exe --port <dev> <cmd>`.
  `wine` is `$WINE` if set, else `wine` on `PATH` (covers Homebrew `/opt/homebrew/bin`,
  `/usr/local/bin`, distro packages), else `/Applications/Wine {Stable,Devel,Staging}.app/
  Contents/Resources/wine/bin/wine`. `WINEDEBUG=-all`. CrossOver is not supported.
- Contract (my call, so the bash side has stable output to parse). Two new SigLinkCli
  commands, with tests in `SigLink.Tests` where the logic is testable without a port:
  - `hello`: one line `fw X.Y caps 0xNNNN max_payload N`, exit 0; no SigLink bridge
    answers on that port (blank board, other firmware) → `no SigLink bridge found`, exit 1.
  - `probe ADDR`: L2 READ of 1 byte at subaddress 0 (0x34: reg 0x081C, 2 bytes, as
    `Test-Wiring`); prints `ack`, `nack` or `bus-stuck` (status 0x12), exit 0 / 1 / 3.
  - Any other exit code, or Wine itself failing to start, = "check unavailable".
- `install.sh` therefore tells apart: Wine missing (skip checks, WARN), CLI failing
  (skip checks, WARN), no SigLink answer (flash without asking), old/same version.
- If Wine or the CLI is unavailable or fails, WARN "version / wiring check skipped" and go
  on: flash without asking (as for a board with no SigLink firmware), and tell the user to
  check the block in SigmaStudio.
- `--port` must reach the CLI so it opens only that device.

#### 2f. Next steps printed at the end

Start SigmaStudio, drag the SigLink block, check it shows `SigLink fw X.Y (/dev/...)`;
link to `<site>/en/guide/wine/`.

### 3. Packaging

- `install.sh`, `uninstall.sh`: ASCII, LF endings, mode 0755 in the zip (`zip_dir` sets
  `external_attr` for `*.sh`), so `unzip` and macOS Archive Utility keep the exec bit.
  Guide and README also show `bash install.sh`, which works without it.
- `SHA256SUMS.txt` covers the new files as it does the rest.
- `README.txt`: a macOS/Linux section (`bash install.sh`, options, where things go in the
  prefix).

### 4. Docs and site

- `guide/wine` (vi/en/th): install steps become prefix + winetricks → SigmaStudio installer
  → `bash install.sh` (plugin and firmware). The manual copy/`addins.xml` steps and
  "flash on a Windows PC" go away (a short "without the script" note may stay).
  Requirements keep linking out to WineHQ/winetricks.
- `README.md` (zip contents), `docs/04-wine.md` (§4/§7, and how the script finds ports).

## Non-goals

- Installing Wine, winetricks, .NET or SigmaStudio by script.
- Linux armv7, Windows on ARM, 32-bit hosts.
- Changing `install.bat` / `siglink-setup.ps1` behaviour.
- Code signing or notarisation.
- Touching the released v0.4.0 zips; this ships in the next release.

## Anti-goals

- Opening any serial device that is not VID 303a.
- Asking the user to type extra commands (registry, port setup, chmod, xattr).
- Downloading anything that is not SHA-256 pinned.
- Making the Windows path slower or harder.

## Constraints

- No SigmaStudio DLLs in the repo; no TCPIP1701.
- `build_site.py --skip-fw-build` and `npm run build:sample` keep working.
- GitHub push only after the owner tests.

## Testing

- **Automated (Linux, no hardware):** a test runner (Python `unittest` in `release/tests`,
  builder's call) runs `install.sh` with stub `esptool`, `wine` and `ioreg` on `PATH` and a
  fake sysfs tree and prefix in a temp dir:
  - plugin: fresh install, second run identical, old `C:\SigLink` entry replaced, backup,
    uninstall, no SigmaStudio, no `addins.xml`;
  - detection: only 303a ports picked, 1001 vs 0002, several bridges, `--port`;
  - esptool: cache hit, download with good/bad SHA-256 (served from a local file URL or
    stub `curl`), unsupported platform, `--esptool`;
  - argument lines passed to esptool for C3 and S2;
  - Wine missing → WARN and continue.
  - `shellcheck` if available; `bash -n` always.
- `build_site.py`: the esptool assets exist with the right names, the SHA-256 values are
  filled into `install.sh`, `*.sh` have mode 0755 and LF endings.
- **This Linux host, C3 on hand:** real `install.sh` against the test Wine prefix (plugin,
  version check, re-flash, wiring check), with `--esptool` pointing at the built
  linux-amd64 asset. Run inside a bwrap wrapper that only exposes 303a devices, because
  wineserver on this host would otherwise open the RP2040 ports. That wrapper is a
  test-host helper (session scratchpad `run-sigma.sh`), not part of the repo or the
  product.
- **Owner:** the Mac (C3) run, early: as soon as the esptool assets and `install.sh`
  exist, before docs; an S2 board run for the download-mode switch.

## Left to the builder

- Script structure, function names, exact message wording (match the ps1 style).
- Exact `ioreg` parsing.
- SigLinkCli additions if `info`/`read` are not enough.
- Test runner layout.
