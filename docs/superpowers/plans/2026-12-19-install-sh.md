# install.sh (macOS/Linux plugin + firmware) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** One `install.sh` in each release zip that does on macOS/Linux (Wine) what `install.bat` does on Windows: install the plugin into the Wine prefix, find the board, download a pinned native esptool, flash, check version and wiring.

**Architecture:** A bash 3.2 script (`release/package/install.sh`, placeholders `@NAME@` filled by `build_site.py`) mirrors `tools/siglink-setup.ps1`. Board detection reads sysfs (Linux) or `ioreg` (macOS), VID 303a only. esptool binaries are extracted from Espressif's archives by `build_site.py` and published as SigLink release assets. Link-level checks (HELLO, I2C probe) go through `SigLinkCli.exe` run under Wine, with two new commands `hello` and `probe`.

**Tech Stack:** bash 3.2 + POSIX tools, Python 3 (`build_site.py`, `unittest`), C# net472 (SigLinkCli), Astro Starlight site (mdx, node tests).

**Spec:** `docs/superpowers/specs/2026-12-19-install-sh-design.md`

## Global Constraints

- Repo: `~/sigma-link-c3`, branch `main`. Commit per task; never push (owner pushes gitea/GitHub after testing).
- `install.sh` runs on macOS bash 3.2 with BSD tools and no Python, and on Linux. No `sed -i`, no bash 4 features (`declare -A`, `${x,,}`, `mapfile`, `|&`), no root.
- `install.sh` and `uninstall.sh`: ASCII only, LF endings, mode 0755 in git and in the zip.
- Only USB devices with VID `303a` are ever opened or passed to esptool/Wine. PIDs: `1001` bridge or blank C3, `0002` S2 ROM.
- esptool version comes from `release.json` (`v4.14.0`); asset names `esptool-v4.14.0-{macos-arm64,macos-amd64,linux-amd64,linux-aarch64}`; download base `https://github.com/BeeDSP/SigLink/releases/download/v<release>/`.
- Every download is SHA-256 checked against a pinned value; mismatch deletes the file and fails.
- Plugin location in the prefix: `drive_c/users/<name>/AppData/Local/SigLink/plugin/SigLink.dll`; `addins.xml` entry path `C:\users\<name>\AppData\Local\SigLink\plugin`; backup `addins.xml.siglink-backup`.
- Output style of `siglink-setup.ps1`: `== Step`, `   OK   ...`, `   WARN ...`, `FAILED: ...`; colour only when stdout is a TTY. Exit 0 / 1.
- No SigmaStudio DLLs in the repo; no TCPIP1701. Released v0.4.0 zips untouched.
- `npm run build:sample`, `npm test` (site) and `build_site.py --skip-fw-build` keep working.

## Test hooks (shared by Tasks 2-5)

`install.sh` reads these, for tests only; defaults are the real system:

| Variable | Default | Use |
|---|---|---|
| `SIGLINK_SYSFS` | `/sys` | root of the Linux sysfs tree |
| `SIGLINK_DEV` | `/dev` | where device nodes are checked (`-e`, `-r`, `-w`) |
| `SIGLINK_WAIT_SCALE` | `100` | percent applied to every wait/timeout |

Every external command is called by name through `PATH` (`uname`, `ioreg`, `ps`, `curl`, `wget`, `wine`, `xattr`), so tests put stubs first in `PATH`. `HOME` and `XDG_CACHE_HOME` decide the cache location.

Test harness: `release/tests/` (Python `unittest`, run with `python3 -m unittest discover -s release/tests -v` from the repo root). `release/tests/helpers.py` provides `make_package(tmp, chip) -> path` (fills `install.sh` through `build_site.fill_at`, writes `manifest.json`, a dummy `plugin/SigLink.dll`, `firmware/siglink-<chip>-fw1.4.bin`, `tools/siglinkcli/SigLinkCli.exe`), `make_prefix(tmp, user='me', addins=TEXT|None, sigmastudio=True)`, `make_sysfs(tmp, ports=[('ttyACM3','303a','1001'), ...])`, and `stub(bindir, name, script)`. Stubs log their argv to `$STUB_LOG` so tests assert on calls.

## Review Focus

1. `addins.xml` with Windows CRLF endings, a BOM, or the entry on several lines / other attribute order: other add-ins must stay byte-identical and SigLink must end up registered exactly once. (Task 2 tests a CRLF + BOM file and a multi-attribute-order entry.)
2. A prefix path or Windows user name with spaces (`~/My Wine`, `drive_c/users/Jane Doe`): every path quoted. (Task 2 test uses both.)
3. Running from a folder whose path has spaces, or with `bash install.sh` from another cwd. (Task 2 test runs from a different cwd via an absolute path containing a space.)
4. Interrupted download leaving a partial file in the cache: next run must re-download, not use it. (Task 3 test seeds a truncated cached file.)
5. Machine with other serial devices (RP2040 `cafe:4012`, CP210x `10c4`) and no SigLink board: no tool is called on them; clear "no board" message. (Task 3 test.)

---

### Task 1: SigLinkCli `hello` and `probe` commands

**Files:**
- Modify: `plugin/SigLinkCli/Program.cs`

**Interfaces:**
- Produces (stdout contract used by `install.sh`, one line each):
  - `SigLinkCli.exe --port DEV hello` → `fw <maj>.<min> caps 0x<4 hex> max_payload <n>`, exit 0; no SigLink bridge on DEV → `no SigLink bridge found`, exit 1.
  - `SigLinkCli.exe --port DEV probe 0x34` → L2 READ 2 bytes at reg `0x081C`; `probe 0x50` (any other address) → 1 byte at subaddress 0. Prints `ack` exit 0, `nack` exit 1, `bus-stuck` (status 0x12) exit 3. No bridge → `no SigLink bridge found`, exit 4 (not 1, so it is not confused with `nack`).
  - Both print only that line on stdout (the existing `connected: ...` line is not printed for these two commands).

- [ ] **Step 1:** Add the firmware version to the transport: `SerialLinkTransport` gains `public ushort FirmwareVersion { get; }` (raw `fw` from HELLO, set where `_deviceName` is built, `SerialLinkTransport.cs` ~line 292). Not added to `ILinkTransport`.
- [ ] **Step 2:** In `Program.Main`, for `hello` / `probe` skip the `connected:` line; `hello` prints `fw {fw>>8}.{fw&0xFF} caps 0x{Caps:X4} max_payload {MaxPayload}`; `probe` uses `t.Run(ops => ops.Read(...))` and maps `LinkStatus.Ok` / the 0x12 status / anything else. When `connected.Wait(5000)` fails: `hello` exit 1, `probe` exit 4. Update the usage comment block and usage line.
- [ ] **Step 3:** Build on this host: `dotnet build plugin/SigLinkCli -c Release -p:SigmaStudioDir="$HOME/SigmaStudio 4.7" -p:PathMap="$PWD=/_/"`. Expected: 0 errors.
- [ ] **Step 4:** Hardware check (C3 on `/dev/ttyACM3`, fw 1.3), inside the bwrap wrapper `/tmp/claude-1000/s/140688496088/scratchpad/run-sigma.sh` (exposes only 303a devices; never run Wine on this host without it):
  `run-sigma.sh wine plugin/SigLinkCli/bin/Release/SigLinkCli.exe --port /dev/ttyACM3 hello` → `fw 1.3 caps 0x0003 max_payload 8192`, exit 0. Then `probe 0x34` and `probe 0x50` → `ack`/`nack` with matching exit codes. Record the outputs in the commit message. If no board is attached, report BLOCKED rather than skipping.
- [ ] **Step 5:** Commit `SigLinkCli: hello and probe commands for install.sh`.

### Task 2: install.sh skeleton, plugin install/uninstall, test harness

**Files:**
- Create: `release/package/install.sh`, `release/package/uninstall.sh`
- Create: `release/tests/helpers.py`, `release/tests/test_install_plugin.py`
- Modify: `release/build_site.py` (add `fill_at` only)

**Interfaces:**
- Produces `fill_at(text: str, values: dict) -> str` in `build_site.py`: replaces `@KEY@`; exits with `unfilled placeholder(s)` if any `@[A-Z0-9_]+@` remains. Placeholders in `install.sh`: `@RELEASE@`, `@SITE_URL@`, `@ESPTOOL_VERSION@`, `@ESPTOOL_BASE_URL@`, `@ESPTOOL_SHA256_MACOS_ARM64@`, `@ESPTOOL_SHA256_MACOS_AMD64@`, `@ESPTOOL_SHA256_LINUX_AMD64@`, `@ESPTOOL_SHA256_LINUX_AARCH64@`. (`fill` with `{KEY}` cannot be used: it would match `${HOME}`.)
- Produces the option parser for the whole script: `--plugin-only --firmware-only --force --port DEV --prefix DIR --esptool PATH --uninstall -h`; `uninstall.sh` = `exec bash "$(dirname "$0")/install.sh" --uninstall "$@"`.
- Chip, versions and firmware file are read at run time from `manifest.json` (flat JSON) with `sed`.

- [ ] **Step 1: Failing tests** in `test_install_plugin.py` (each runs `bash <pkg>/install.sh --plugin-only --prefix <prefix>` with stubs, `stdin` closed unless stated):
  - `test_fresh_install`: entry `<addin name="SigLink.dll" path="C:\users\me\AppData\Local\SigLink\plugin" Enabled="True" />` inserted before `</addins>`; DLL copied; backup equals the original; exit 0; output contains `OK`.
  - `test_second_run_identical`: running twice leaves `addins.xml` byte-identical to after the first run.
  - `test_replaces_manual_entry`: input has `<addin name="siglink.dll" path="C:\SigLink" Enabled="False" />` and a second SigLink entry with attributes in another order; result has exactly one SigLink entry with the new path and `Enabled="True"`; another add-in line stays byte-identical.
  - `test_crlf_bom_preserved`: CRLF + UTF-8 BOM file keeps its BOM and CRLF on every line.
  - `test_spaces_in_paths`: prefix `.../My Wine`, user `Jane Doe`, package dir with a space, run from another cwd.
  - `test_no_sigmastudio`: prefix without `SStudio.exe` → exit 1, `FAILED`, guide URL `/en/guide/wine/`, prefix unchanged.
  - `test_no_addins`: → exit 1, message says to start SigmaStudio once and close it.
  - `test_waits_for_sigmastudio`: stub `ps` lists `SStudio.exe` for the first 2 calls then not; script proceeds (`SIGLINK_WAIT_SCALE=1`).
  - `test_uninstall`: entries removed, plugin folder deleted, backup written; `uninstall.sh` gives the same result.
  - `test_template_guard`: running `release/package/install.sh` from the repo → exit 1, message names `build_site.py`.
  - `test_fill_at`: fills `@RELEASE@`; leftover `@FOO@` exits; `${HOME}` untouched.
  - `test_static`: `bash -n` passes; file is ASCII with no CR; git mode 100755 (`git ls-files -s`); `shellcheck -s bash` if installed.
- [ ] **Step 2:** Run `python3 -m unittest discover -s release/tests -v`; expect failures (no script).
- [ ] **Step 3:** Implement the skeleton (guards, option parsing, output helpers, `wait_until` honouring `SIGLINK_WAIT_SCALE`) and the plugin steps of spec §2a. `addins.xml` edit with `awk` reading the file as-is (keep `\r` and BOM): drop every line containing an `<addin` element whose `name` is `SigLink.dll` case-insensitively, insert the new line (same line ending as the file) before `</addins>`; write to a temp file then `mv`. A SigLink entry spread over several lines is out of scope (SigmaStudio writes one per line) but must not corrupt the file: if `name="SigLink.dll"` appears on a line without `<addin`, FAILED and leave the file untouched.
- [ ] **Step 4:** `chmod 755` both scripts, `git add --chmod=+x`. Run the tests; all pass.
- [ ] **Step 5:** Commit `install.sh: plugin install/uninstall in a Wine prefix, with tests`.

### Task 3: board detection and esptool download

**Files:**
- Modify: `release/package/install.sh`
- Create: `release/tests/test_install_detect.py`, `release/tests/fixtures/ioreg-c3.txt`, `release/tests/fixtures/ioreg-s2rom.txt`

**Interfaces:**
- Produces in `install.sh`: `find_ports PID` → prints matching device paths one per line (VID 303a only); `select_bridge` → the bridge port (honours `--port`, asks when several); `get_esptool` → sets `ESPTOOL` to a verified executable path.
- Consumes: placeholders and harness from Task 2.

- [ ] **Step 1: Failing tests** (`--firmware-only`, esptool stub returns 0):
  - Linux sysfs: `ttyACM0` `cafe:4012`, `ttyUSB0` `10c4:ea60`, `ttyACM3` `303a:1001` → only `/dev/ttyACM3` used; stub logs show no other device.
  - Only non-303a devices → exit 1, message "no SigLink board found" with cable hints; no esptool/wine call.
  - Two bridges, no `--port`, stdin `2\n` → second one used. `--port` naming a missing node → FAILED.
  - Node not readable/writable (mode 000) on Linux → FAILED containing `usermod -aG dialout`.
  - macOS (`uname` stub `Darwin arm64`, `ioreg` stub prints `fixtures/ioreg-c3.txt`) → `/dev/cu.usbmodem14201`; `ioreg-s2rom.txt` → found as PID 0002. Fixtures follow `ioreg -r -c IOUSBHostDevice -l` layout (`+-o Name@...  <class IOUSBHostDevice, ...>`, `"idVendor" = 12346`, `"idProduct" = 4097`, nested `"IOCalloutDevice" = "/dev/cu.usbmodem14201"`), with one non-Espressif device in the same file.
  - esptool: cache miss → stub `curl` copies a fixture binary; SHA-256 matches (test fills the placeholder with the fixture's hash) → cached, mode +x, `ESPTOOL` used. Bad hash → file deleted, exit 1. Truncated file already in cache → re-downloaded. Second run makes no `curl` call. `--esptool PATH` → no download. `uname` `Linux armv7l` → FAILED mentioning `--esptool`. Linux without `curl` → `wget` stub used. macOS → `xattr -d com.apple.quarantine` called (stub), its failure ignored. Cache dirs: `~/Library/Caches/SigLink/esptool-v4.14.0/` (Darwin), `$XDG_CACHE_HOME/siglink/esptool-v4.14.0/` (Linux).
- [ ] **Step 2:** Run; expect failures.
- [ ] **Step 3:** Implement spec §2b and §2c. Linux: for each `$SIGLINK_SYSFS/class/tty/ttyACM*`, resolve `device` and read `../idVendor`, `../idProduct`. macOS: one `awk` pass over `ioreg -r -c IOUSBHostDevice -l` (and `IOUSBDevice` when the first prints nothing) splitting devices at lines starting `+-o`. Download to `<cache>/esptool.part`, hash, then `mv`.
- [ ] **Step 4:** All tests pass (Task 2 tests too).
- [ ] **Step 5:** Commit `install.sh: find Espressif boards, fetch the pinned esptool`.

### Task 4: flashing, version and wiring checks

**Files:**
- Modify: `release/package/install.sh`
- Create: `release/tests/test_install_flash.py`

**Interfaces:**
- Consumes: `find_ports`, `select_bridge`, `get_esptool` (Task 3); SigLinkCli contract (Task 1); plugin step (Task 2).
- `wine` lookup: `$WINE`, `wine` on `PATH`, `/Applications/Wine {Stable,Devel,Staging}.app/Contents/Resources/wine/bin/wine`. Run as `WINEPREFIX=<prefix> WINEDEBUG=-all "$WINE" "<pkg>/tools/siglinkcli/SigLinkCli.exe" --port <dev> <cmd>`.

- [ ] **Step 1: Failing tests** (stub `wine` answers by argv: `hello` → configurable line/exit; `probe` → configurable; stub esptool logs argv and can create/remove sysfs nodes to simulate USB re-enumeration):
  - C3, bridge runs older fw (`fw 1.3 ...`) → esptool argv exactly `--chip esp32c3 --port /dev/ttyACM3 --baud 460800 --before default_reset --after hard_reset write_flash 0x0 <pkg>/firmware/siglink-esp32c3-fw1.4.bin`; then `hello` again → `OK` line with `fw 1.4`; `probe 0x34` ack → `ADAU1701 answers at I2C 0x34`; `probe 0x50` nack → the "no EEPROM at 0x50" note.
  - Same version, stdin `n\n` → no esptool call, "firmware already up to date", wiring check still runs. `--force` → flashes without asking.
  - `hello` exit 1 (blank board) → flashes without asking.
  - No `wine` anywhere → WARN "version / wiring check skipped", flashes, exit 0.
  - esptool exit 2 → exit 1, message names closing other programs and the BOOT button.
  - S2 bridge: first esptool call argv `--chip esp32s2 --port /dev/ttyACM3 --before default_reset --after no_reset chip_id` (stub removes `ttyACM3`, adds `ttyACM4` `303a:0002`, exits 2); second `--chip esp32s2 --port /dev/ttyACM4 --before no_reset --after hard_reset write_flash 0x0 <bin>` (stub removes ROM, re-adds bridge); `hello` OK.
  - S2 stays in ROM after flashing → `--chip esp32s2 --port /dev/ttyACM4 --before no_reset --after watchdog_reset --no-stub write_mem 0x3F408128 0 0x1` is called.
  - S2 does not switch → the hold-0 / RST / release-0 text printed, then a ROM port appearing is used.
  - `probe 0x34` exit 3 → WARN "I2C bus stuck low".
  - Full run (no `--plugin-only`/`--firmware-only`) does plugin then firmware and ends with the next-steps text (`SigmaStudio`, `guide/wine`).
- [ ] **Step 2:** Run; expect failures.
- [ ] **Step 3:** Implement spec §2d-§2f, mirroring `Install-FirmwareC3`, `Install-FirmwareS2`, `Confirm-Flash`, `Test-Wiring` in `siglink-setup.ps1` (waits 15 / 10 / 60 / 15 / 30 s, scaled).
- [ ] **Step 4:** All tests pass.
- [ ] **Step 5:** Commit `install.sh: flash C3/S2 with the native esptool, check version and wiring`.

### Task 5: packaging in build_site.py

**Files:**
- Modify: `release/release.json`, `release/build_site.py`, `release/package/README.txt`
- Create: `release/tests/test_build_site.py`

**Interfaces:**
- `release.json` gains `"esptoolNative": {"macos-arm64": {"archive", "url", "sha256"}, "macos-amd64": {...}, "linux-amd64": {...}, "linux-aarch64": {...}}`. Archive names and SHA-256 from https://github.com/espressif/esptool/releases/tag/v4.14.0: take the `digest` of each asset from `gh api repos/espressif/esptool/releases/tags/v4.14.0` and confirm it against a download.
- `get_native_esptool(platform: str, cfg: dict) -> str`: path of the extracted `esptool` binary (cached under `CACHE`, archive hash checked).
- `build_site.py --cli-dir DIR` (default `plugin/SigLinkCli/bin/Release`): copies `SigLinkCli.exe`, `SigLinkCli.exe.config` and `SigLink.dll` into `tools/siglinkcli/`; missing → exit with the build command.

- [ ] **Step 1: Failing tests** (no network: a fake `.tar.gz` and `.zip` holding `esptool-x/esptool`):
  - `get_native_esptool` extracts the single file from both archive types; wrong archive hash exits.
  - `zip_dir` writes `*.sh` with `external_attr >> 16 == 0o100755` and other files `0o100644`, regardless of the file mode on disk.
  - The staged `install.sh` has no `@...@` left, the four SHA-256 values equal the hashes of the extracted binaries, base URL `https://github.com/BeeDSP/SigLink/releases/download/v<release>/`, LF only.
- [ ] **Step 2:** Run; expect failures.
- [ ] **Step 3:** Implement: per release build, write each binary to `dist/release-assets/esptool-<ver>-<platform>`; fill `install.sh` with `fill_at` and write it LF; copy `uninstall.sh`; SigLinkCli copy; `SOURCE.txt` lists the four archive URLs; `SHA256SUMS.txt` covers the new files. `--packages-from`: unchanged behaviour (the released zips are reused, native esptool not fetched). README.txt: add a "macOS / Linux (Wine)" section: `bash install.sh`, its options, where things go in the prefix, the dialout note.
- [ ] **Step 4:** Tests pass. Then `python3 release/build_site.py --plugin-dll plugin/SigLink/bin/Release/SigLink.dll --skip-fw-build --skip-site` succeeds and `unzip -Z dist/release-assets/SigLink-*-esp32c3.zip | grep install.sh` shows `-rwxr-xr-x`.
- [ ] **Step 5:** Commit `Release: native esptool assets, install.sh and SigLinkCli in the zips`.

### Task 6: real run on this host (controller, not a subagent)

- [ ] Stop the SigmaStudio test instance started earlier in this session (background task, by its id).
- [ ] Unzip `dist/release-assets/SigLink-<rel>-esp32c3.zip` into the scratchpad; run inside `run-sigma.sh` (needs `/sys` visible): `bash install.sh --prefix ~/.wine-sigma --esptool <dist>/release-assets/esptool-v4.14.0-linux-amd64`. Expected: plugin OK (entry moves from `C:\SigLink` to the AppData path), board found on `/dev/ttyACM3`, fw 1.3 → flashed 1.4, `hello` shows `fw 1.4`, wiring lines.
- [ ] Second run: "already up to date" prompt, answer `n`.
- [ ] Start SigmaStudio, drag the block: shows `SigLink fw 1.4 (/dev/ttyACM3)`. Screenshot to the owner.
- [ ] Record results in `docs/04-wine.md` §8 (in Task 7's commit). Ask the owner for the Mac run (and an S2 run if they have one): send the zip path and the one command.

### Task 7: docs and site

**Files:**
- Modify: `site/src/content/docs/{,en/,th/}guide/wine.mdx`, `site/tests/wine.test.mjs`, `README.md`, `docs/04-wine.md`

- [ ] **Step 1: Failing test** in `wine.test.mjs`: each language page contains `bash install.sh` and no longer contains `install.bat -FirmwareOnly` or `AppData/Roaming/Analog Devices/SigmaStudio 4.7/addins.xml` in the install steps; keep the existing checks (`ttyACM`, `dialout`, `host ports:`, forbidden strings).
- [ ] **Step 2:** Rewrite the install steps: (1) prefix + `winetricks -q dotnet472 gdiplus` (links out as now), (2) SigmaStudio installer, (3) download the zip for the board, extract, `bash install.sh` (plugin + firmware; first run downloads esptool ~13 MB). A short "without the script" note keeps the manual `addins.xml` line. Thai and Vietnamese follow the English text. Caution aside: script ships after 0.4.0.
- [ ] **Step 3:** `README.md` zip contents table and Wine section; `docs/04-wine.md` §4/§7 (port lookup in the script, esptool assets) and §8 results from Task 6.
- [ ] **Step 4:** `cd site && npm run build:sample && npm test` → exit 0, all pass. `python3 -m unittest discover -s release/tests` → all pass.
- [ ] **Step 5:** Commit `Docs: guide/wine uses install.sh; release notes for the script`.
