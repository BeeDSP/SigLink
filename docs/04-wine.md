# SigLink under Wine (Linux / macOS)

Status: **works on macOS (Intel Mac) and Linux** with an ESP32-C3 (Wine 11.0, tested 2026-12-19:
`install.sh` installs the plugin and flashes the board, the SigLink block connects). Ships in
SigLink 0.5.0 (plugin 0.4.0); macOS needs 0.5.1 (plugin 0.4.1), see §9. ESP32-S2 under Wine and Apple Silicon Macs not tested yet. SigmaStudio's own TCP/IP
channel (TCPIP1701) is buggy and is not used; Wine support goes through the SigLink serial
channel only.

## 1. What the plugin does under Wine

- `plugin/SigLink/WineHost.cs` detects Wine by looking for `ntdll!wine_get_version`.
  It also reads `wine_get_host_version` (`Linux` / `Darwin`). On real Windows, or if
  detection fails, it reports "not Wine".
- `SerialLinkTransport.FindCandidatePorts()` skips the WMI VID/PID query under Wine.
  Wine's WMI has no USB PnP tree, so the query would return nothing instead of failing.
  Instead it lists the host's USB CDC devices, `/dev/cu.usbmodem*` (macOS) and
  `/dev/ttyACM*` (Linux), and sends HELLO to each, using the usual back-off for ports that
  don't answer (docs/02 §7). No COM port has to be mapped in the prefix.
- The list comes from the host's `/bin/sh` (`ls -d ...` into a temp file), started with
  `CreateProcessW("\\?\unix\bin\sh")`; listing `/dev` through Wine can crash wineserver
  on macOS (§9). Each port is then opened as `\\?\unix\dev\...`. The list runs once per
  second while not connected; once connected, only `GetFileAttributes` checks the name.
- The port is driven by `WineSerialIo` (plain Win32 calls), not `System.IO.Ports`; §5 says
  why. On Windows nothing changes.
- The log shows `transport: Wine <ver> on <host>, probing /dev/cu.usbmodem*, /dev/ttyACM*`,
  then `transport: host ports: ...`, then one line per probe step.

## 2. Building on Linux (no Windows needed)

```
dotnet build plugin/SigLink -c Release \
  -p:SigmaStudioDir="$HOME/SigmaStudio 4.7" -p:PathMap="$PWD=/_/"
```

- Needs `dotnet-sdk-8.0`. The `Microsoft.NETFramework.ReferenceAssemblies` package
  supplies net472.
- `SigmaStudioDir` points to a local SigmaStudio 4.7 folder, used as a reference only.
  **Never copy SigmaStudio DLLs into the repo.**
- `PathMap` keeps the build machine's path out of the embedded PDB path.
- Expected result: 0 errors, plus 1 harmless MSB3277 `mscorlib` warning.
  Output: `plugin/SigLink/bin/Release/SigLink.dll`.

## 3. SigmaStudio on Wine

Source: WineHQ AppDB, SigmaStudio, Silver rating. Tested on Ubuntu 22.04 with Wine 7.x
staging; macOS was not tested there.

- Use a **64-bit prefix**. The installer fails in a 32-bit one.
- Install `winetricks dotnet472`. The built-in wine-mono crashes after the splash screen.
- Install `winetricks gdiplus`. Without it, SigmaStudio crashes on the first button
  or menu click.
- Selecting a theme throws harmless errors on Wine 7.0; newer versions are fine.

### macOS notes

- The Wine build needs to run 32-bit .NET apps. Candidates:
  - Homebrew `wine-stable` (WineHQ build). Needs Rosetta 2 on Apple Silicon.
  - CrossOver.
- No COM port setup is needed: the plugin finds `/dev/cu.usbmodem*` itself (§1). On macOS
  (Homebrew `wine-stable` 11.0) Wine creates no COM port for the board anyway
  (`dosdevices/` holds only `c:` and `z:`). The plugin uses `cu.*`, never `tty.*`: opening
  `tty.*` blocks until DCD is asserted.
- A COM port mapped by hand (`HKLM\Software\Wine\Ports` → `"COM5"="/dev/cu.usbmodem14201"`)
  is harmless but unused; `SigLinkCli --port COM5` can still use it.
- On Linux the user must be in the `dialout` group to open `/dev/ttyACM*`.

## 4. Installing the plugin

`install.sh` in the release zip does this and the rest (`bash install.sh`, options
`--plugin-only`, `--firmware-only`, `--port`, `--force`, `--prefix`, `--esptool`,
`--uninstall`; `uninstall.sh` is the same as `--uninstall`). What it does:

1. Copies `SigLink.dll` to `<prefix>/drive_c/users/<user>/AppData/Local/SigLink/plugin/`
   and replaces any SigLink `<addin>` line of `addins.xml` with one that points there
   (backup `addins.xml.siglink-backup`). SigmaStudio must have been started once, and must
   be closed.
2. Finds the board by USB IDs, VID 303a only (so no other serial device is touched):
   Linux walks `/sys/class/tty/ttyACM*/device/../idVendor` and `idProduct` (ttyACM ports only);
   macOS reads `ioreg` (classes `IOUSBHostDevice` / `IOUSBDevice`) for the `/dev/cu.*`
   path. 303a:1001 is the bridge, 303a:0002 an ESP32-S2 in ROM download mode.
3. Gets esptool: the host's binary from the release assets
   `esptool-v4.14.0-<platform>` (platform `macos-arm64`, `macos-amd64`, `linux-amd64`,
   `linux-aarch64`; built by `release/build_site.py`, which also writes the version and
   the SHA-256 values into the script). It downloads once (about 13 MB), checks the
   SHA-256 and caches it in `~/Library/Caches/SigLink/esptool-<ver>/` (macOS) or
   `${XDG_CACHE_HOME:-~/.cache}/siglink/esptool-<ver>/` (Linux). `--esptool PATH` skips this.
4. Flashes, waits for the board and runs `SigLinkCli.exe` under Wine (from `tools/siglinkcli/`
   in the zip) to check the version and the I2C wiring (ADAU1701 0x34, EEPROM 0x50).

Manual equivalent, as `plugin/install.ps1` does it: copy `SigLink.dll` into
`<prefix>/drive_c/users/<user>/AppData/Local/SigLink/plugin/` and add an entry to
`<prefix>/drive_c/users/<user>/AppData/Roaming/Analog Devices/SigmaStudio 4.7/addins.xml`:

```xml
<addin name="SigLink.dll" path="C:\users\<user>\AppData\Local\SigLink\plugin" Enabled="True" />
```

A `Z:\...` path to the host filesystem also works.

## 5. Why not System.IO.Ports under Wine (found 2026-12-19, Wine 11.0 / macOS)

With `System.IO.Ports.SerialPort` the block stayed "Not connected": the log stopped at
`probe COM5: HELLO`. Three Wine behaviours, each confirmed in the Wine 11.0 source and on
the board:

1. **Reads never time out.** `SerialPort` opens the port overlapped and, for any finite
   `ReadTimeout`, sets `ReadIntervalTimeout = ReadTotalTimeoutMultiplier = MAXDWORD`
   ("return on the first byte, or after the constant"). Wine has no special case for it:
   `server/serial.c` computes the timeout as `constant + MAXDWORD × count`, and
   `get_io_avail_mode()` is false, so the read waits for the whole buffer, forever, even
   after HELLO came back. Synchronous `ReadFile` honours the timeouts, so `WineSerialIo`
   opens the handle synchronous with `{interval 1 ms, constant = timeout}`.
2. **Opening the port resets the C3.** macOS raises DTR and RTS on open. `SetCommState`
   then clears them in Wine's order, DTR first (`set_handflow()` in
   `dlls/ntdll/unix/serial.c`), and the USB-Serial-JTAG takes DTR=0 with RTS=1 as a chip
   reset (`rst:0x15 (USB_UART_CHIP_RESET)` in the ROM banner). `WineSerialIo` sends
   `CLRRTS` before `SetCommState`, so the lines go (1,1) → (DTR 1, RTS 0) → (0,0).
   `SerialPort.Open()` gives no way to do that.
3. **`GetFileAttributes` fails on a tty** (`ERROR_INVALID_PARAMETER`). The 0.5 s
   port-presence check therefore counts only `ERROR_FILE_NOT_FOUND` / `ERROR_PATH_NOT_FOUND`
   as "gone". `FindFirstFile` would work on Linux but opens `/dev`, which can crash
   wineserver on macOS (§9).

Measured with `SigLinkCli` on the C3 (fw 1.3): connect ~10 ms after open, no reset banner
on reopen, HELLO round trip 1.8 ms, READ 5120 B program RAM in 130 ms, WRITE 5120 B in
137 ms, idle link kept with the 2 s heartbeat.

`SigLinkCli.exe info` (run from a folder holding `SigLink.dll`, with SigmaStudio closed)
does the same probe without SigmaStudio. Run it inside `script -q /dev/null ...` or with
stdout on a terminal; some console tools crash in Wine when stdout is a pipe.

## 6. Test checklist

1. SigmaStudio starts, and the SigLink block appears in the Hardware Configuration toolbox.
2. The log shows the Wine line and `host ports: ...`, and the block connects
   ("SigLink fw X.Y (/dev/cu.usbmodemNNNNN)" or "(/dev/ttyACMn)").
3. ESP32-C3: the chip must not reset when the port opens (§5 item 2). Fixed on macOS;
   check Linux. On macOS a reset does not re-enumerate the USB device, so
   `SigLinkCli monitor 15 4` (RTS-pulse reboot) does reboot the C3 but the link usually
   survives it.
4. Unplug, then replug (also into another USB port): the block disconnects within ~0.5 s
   (the `/dev` node disappears) and reconnects under the new name.
5. Link/Compile/Download, live sliders, Readback.
6. EEPROM Write Program and Backup/Restore. The WP pin and /RESET go through the bridge,
   so they should behave the same as on Windows.

## 7. Notes for the user guide (wiki)

What the user has to do, in order. Keep commands free of `#` comments: zsh rejects them
when pasted interactively.

1. **Wine.** macOS: `brew install --cask --no-quarantine wine-stable` (or CrossOver).
   Apple Silicon also needs Rosetta 2: `softwareupdate --install-rosetta`. Linux: the
   distro's or WineHQ's `wine` package, plus `winetricks`.
2. **Prefix for SigmaStudio** (§3): 64-bit, then `winetricks dotnet472 gdiplus`, then run
   the SigmaStudio 4.7 installer with `wine`.
3. **Plugin** (§4): copy `SigLink.dll` into `<prefix>/drive_c/SigLink/` and add the
   `<addin .../>` line to `addins.xml`, or just run `bash install.sh` from the release
   zip (§4), which also flashes the board.
4. **Linux only:** `sudo usermod -aG dialout $USER`, then log out and back in. macOS needs
   nothing: `/dev/cu.usbmodem*` is `crw-rw-rw-`.
5. Plug in the board and start SigmaStudio. The SigLink block connects by itself.

Not needed any more (remove from older instructions): `reg add HKLM\Software\Wine\Ports`,
`wineserver -k`, `dosdevices/comN` symlinks, picking a COM port. No driver install: macOS
and Linux ship the USB CDC driver.

Good to know:

- Only one program can use the board at a time. Close SigmaStudio before `SigLinkCli`,
  `idf.py monitor` or any serial terminal, and the other way round.
- Moving the board to another USB port changes `usbmodemNNNNN`; the plugin finds it again.
- Log: `<prefix>/drive_c/users/$USER/AppData/Local/SigLink/log.txt`. Lines to expect:
  `transport: Wine <ver> on <host>, probing /dev/cu.usbmodem*, /dev/ttyACM*`,
  `transport: host ports: ...`, `probe ...: open` / `opened, purge` / `HELLO`,
  `transport: connected SigLink fw X.Y (...)`.
- Troubleshooting from the log:
  - `host ports: none`: the board isn't seen. Check `ls /dev/cu.usbmodem*` (macOS) or
    `ls /dev/ttyACM*` (Linux) and the cable.
  - `can't run \\?\unix\bin\sh` or `host port list timed out`: the plugin could not list
    ports through the host shell (§9); report it with the log.
  - `...: IOException ... open failed: Access denied`: another program holds the port, or
    (Linux) the user isn't in `dialout`.
  - `no SigLink HELLO (LinkTimeout)`: the board answers nothing. It may run other firmware,
    or sit in ROM download mode; unplug and replug it.
- Quick check without SigmaStudio: from a folder holding `SigLink.dll`, `SigLinkCli.exe`
  and `SigLinkCli.exe.config`, run `wine SigLinkCli.exe info` (prints
  `connected: SigLink fw X.Y (...)`) or `wine SigLinkCli.exe bench`.

Still to verify: hot-plug, the `dialout` permission error text on Linux, and on macOS
everything beyond the plugin (including `install.sh`, see §8).

## 8. Install walkthrough as done on real machines

The exact steps used on the two test machines, kept so the user guide (site wiki) can be
written from them. Both use Wine 11.0. Status 2026-12-19: on Linux and macOS, `install.sh` done and the block connects to the C3.

### Linux: Ubuntu 22.04, WineHQ `winehq-stable` 11.0

1. Wine from WineHQ. Ubuntu 22.04's own `wine` is 6.0.3, older than the 7.x AppDB tested.
   Needs `sudo` in a real terminal (it asks for a password):

   ```bash
   sudo dpkg --add-architecture i386
   sudo mkdir -pm755 /etc/apt/keyrings
   sudo wget -O /etc/apt/keyrings/winehq-archive.key https://dl.winehq.org/wine-builds/winehq.key
   sudo wget -NP /etc/apt/sources.list.d/ https://dl.winehq.org/wine-builds/ubuntu/dists/jammy/winehq-jammy.sources
   sudo apt update
   sudo apt install -y --install-recommends winehq-stable cabextract
   ```

   `cabextract` is needed by winetricks for the .NET installers. Other Ubuntu/Debian
   releases: replace `jammy` with the release codename.
2. Current winetricks, no root needed. The distro package is years old and its .NET
   download URLs may be stale:

   ```bash
   mkdir -p ~/.local/bin
   curl -fsSL -o ~/.local/bin/winetricks https://raw.githubusercontent.com/Winetricks/winetricks/master/src/winetricks
   chmod +x ~/.local/bin/winetricks
   ```
3. A separate 64-bit prefix. `WINEDLLOVERRIDES` skips the wine-mono and Gecko install
   prompts; dotnet472 removes wine-mono anyway.

   ```bash
   export WINEPREFIX=~/.wine-sigma
   WINEARCH=win64 WINEDLLOVERRIDES="mscoree,mshtml=" wineboot -i
   ```

   On Linux Wine maps every `/dev/ttyS*`, `/dev/ttyUSB*` and `/dev/ttyACM*` to a COM port
   in `dosdevices/` by itself (com33 and up here). The plugin does not need those.
4. .NET 4.7.2 and GDI+:

   ```bash
   winetricks -q dotnet472 gdiplus
   ```

   **Slow: plan on 30 minutes or more.** dotnet472 installs .NET 4.5, 4.6, 4.6.1, 4.6.2
   and 4.7.2 in turn, removing wine-mono before each. The five installers are about 330 MB
   from download.microsoft.com (about 250 KB/s here); the prefix grows to about 1.5 GB
   before 4.7.2. `-q` runs it unattended; without it, each .NET installer shows its own
   wizard.
   Measured on this host: the .NET chain took about 50 minutes. `gdiplus` then downloads
   the whole Windows 7 SP1 package (`windows6.1-kb976932-x64`, about 900 MB) only to
   extract `gdiplus.dll`; at ~7 MB/s that is about 10 more minutes. Free disk needed:
   about 3 GB (prefix plus `~/.cache/winetricks`).
5. SigmaStudio 4.7 from the official installer `adi_sigmastudio-rel4.7-x64.exe` (48.5 MB,
   2022-04-19, SHA-256 `4339e886e5b6dab1774df85d9b3939f49e432ef6619fe35f7d480a0fa0208032`).
   analog.com (Akamai) drops plain `curl` downloads; a browser, or `wget` with a browser
   User-Agent, works. Run it with `wine adi_sigmastudio-rel4.7-x64.exe`. InstallShield
   first installs its prerequisite, Microsoft Visual C++ 2015 Redistributable (x86), then
   the wizard: license, destination `C:\Program Files\Analog Devices\SigmaStudio 4.7\`,
   Install. About 2 minutes, no errors.
6. First start: `wine "C:\Program Files\Analog Devices\SigmaStudio 4.7\SStudio.exe"`
   (run from that folder). It shows a "what's new" window and creates
   `users/<user>/AppData/Roaming/Analog Devices/SigmaStudio 4.7/addins.xml`. Close it, copy
   `SigLink.dll` to `C:\SigLink\`, append the `<addin name="SigLink.dll" path="C:\SigLink"
   Enabled="True" />` line, start again. Result 2026-12-19: the toolbox lists "SigLink
   (ESP32-C3 USB)" under Communication Channels, the block drops onto Hardware
   Configuration, and the log shows `transport: Wine 11.0 on Linux 6.8.0-138-generic,
   probing ...` then `host ports: none` (no board was attached at that moment).
   With the C3 plugged in (`/dev/ttyACM3`), dragging the block in gives, within 25 ms:

   ```
   transport: host ports: /dev/ttyACM3
   probe /dev/ttyACM3: open
   probe /dev/ttyACM3: opened, purge
   probe /dev/ttyACM3: HELLO
   transport: connected SigLink fw 1.3 (/dev/ttyACM3) max_payload=8192 caps=0x0003
   ```

   The block shows "SigLink fw 1.3 (/dev/ttyACM3)". The kernel log shows no USB
   disconnect/re-enumeration of the C3 at that moment, so opening the port did not reset
   the chip (opening it with plain pyserial on Linux did: ROM banner `rst:0x15`).
   Not yet tried on Linux: hot-plug, the `dialout` error text, Link/Compile/Download,
   EEPROM.

   Headless test host only: SigmaStudio ran on Xvfb with Wine's virtual desktop
   (`HKCU\Software\Wine\Explorer` `Desktop=Default`, `...\Explorer\Desktops`
   `Default=1600x1000`), because without a window manager its windows have no title bars.
   Wine ran through a wrapper that exposes only the board's `/dev` node; that is a
   test-host detail, not part of the product.

### Linux: `install.sh` run (2026-12-19)

Host as above (Ubuntu 22.04, WineHQ 11.0, prefix with `dotnet472` + `gdiplus` and
SigmaStudio 4.7), package built by `build_site.py` for the ESP32-C3, board ESP32-C3
SuperMini (303a:1001) on `/dev/ttyACM3`, firmware 1.3 on it before. The esptool binary was
given with `--esptool` (the release assets are not published yet), stdin closed.

Run 1, `bash install.sh --prefix <prefix> --esptool <file>`:

- Plugin copied to `drive_c/users/<user>/AppData/Local/SigLink/plugin`; the old manual
  entry `C:\SigLink` in `addins.xml` was replaced by the new path (only that line changed).
- Board found on `/dev/ttyACM3`; "currently running SigLink fw 1.3"; esptool
  `write_flash` of 281184 bytes in 0.8 s, hash verified.
- "bridge answers: SigLink fw 1.4 on /dev/ttyACM3 (caps 0x0003)", ADAU1701 answers at
  0x34, EEPROM at 0x50. Whole run about 6 s, exit 0.

Run 2, answering `n` to the prompt: `addins.xml` byte-identical (same SHA-256); "already runs
fw 1.4. Flash it again anyway? [y/N]" then "firmware already up to date", wiring check OK,
exit 0.

SigmaStudio under Wine (Xvfb): dragging the SigLink block shows "SigLink fw 1.4
(/dev/ttyACM3)".

Not tested yet: `install.sh` on macOS, the ESP32-S2 download-mode switch (needs an S2
board), and the first-run esptool download from GitHub (assets not published; `--esptool`
was used). Cosmetic: with piped stdin the `[y/N]` prompt and the next line print on one
line (no echoed newline).

### macOS: Homebrew `wine-stable` 11.0 (Darwin 23.6)

- The user's machine already had Wine and SigmaStudio set up (prefix `~/.wine`). Steps for
  a fresh Mac are not recorded yet; expect the same as Linux steps 2 to 6 with:
  - Wine: `brew install --cask wine-stable`. Apple Silicon also needs Rosetta 2
    (`softwareupdate --install-rosetta`). winetricks: `brew install winetricks`.
  - The cask did not put `wine` on `PATH` on this machine. The binaries are in
    `/Applications/Wine Stable.app/Contents/Resources/wine/bin/` (`wine`, `wineserver`).
  - No `dialout` step; `/dev/cu.usbmodem*` is world-readable and writable.
- Pasting into zsh: `#` comments are not accepted on the command line, so user-facing
  command blocks must not contain them.

## 9. Fixed in SigLink 0.5.1: wineserver crash on macOS when the SigLink block is added (2026-12-23)

Seen by the owner on a Mac under Wine 11.0 (macOS 14.8.1, Intel): opening a project with the
SigLink block, or dragging the block in, froze SigmaStudio. The board made no difference.

- Log: every run stopped after `transport: started`, before `Wine ... probing`, i.e. inside
  `HostPorts()`. `SigLinkCli.exe info` hung the same way, with `wineserver crashed` from Wine.
- A test exe calling only `FindFirstFileW("\\?\unix\dev\cu.*")` crashed wineserver too;
  `FindFirstFileW` on an ordinary folder did not. `wineserver -f -d2` showed the last request:
  `create_file(..., filename="/dev")` with `FILE_DIRECTORY_FILE`. lldb: `EXC_BAD_ACCESS` at
  `0x1100085fa0`.
- Cause, Wine `server/fd.c` `get_device()` (wine-11.0 line 1053, unchanged in master):
  `unsigned int hash = dev % DEVICE_HASH_SIZE;`. On macOS `dev_t` is a signed 32-bit int, and
  devfs (`/dev`) had `st_dev = 0xba7511d9` = -1166732839, so `dev % 7` = -6, the hash became
  `0xfffffffa`, and `device_hash[hash]` read 0xfffffffa0 bytes past the table (fault address
  minus that offset = `0x100086000`, the page-aligned table). `open_fd()` only calls
  `get_inode()`/`get_device()` for regular files and directories, so opening a tty (a char
  device) is safe; listing `/dev` is not. Linux has an unsigned 64-bit `dev_t` and is not hit.
- Why it worked on 2026-12-19: probably devfs gets a different `st_dev` each boot, and the
  crash needs the top bit set and `st_dev % 7 != 0`. Not verified; `stat -f %d /dev` after a
  reboot tells.
- Fix in the plugin (§1): the host's `/bin/sh` lists `/dev`, so Wine never opens the folder.
  Wine runs a non-PE image with `fork_and_exec()` (`dlls/ntdll/unix/process.c`) as a plain
  Unix process, double-forked, so no zombies, and returns no process handle; hence the temp
  file. Measured on the crashing boot: 16-24 ms per listing, 20 of 20 correct, wineserver
  stays up. `IsPresent()` uses `GetFileAttributes` (87 = present, 2 = gone, same on Linux).
- Upstream: a one-line Wine fix would be `hash = (unsigned int)dev % DEVICE_HASH_SIZE;`
  (the inode hash uses `ino`, which is unsigned). Not reported yet.

Still to test with a board on the crashing boot: the port is found, the block connects,
unplug and replug reconnect.
