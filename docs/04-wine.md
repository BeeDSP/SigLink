# SigLink under Wine (Linux / macOS)

Status: **untested on hardware.** The plugin change below is built but has never run.
SigmaStudio's own TCP/IP channel (TCPIP1701) is buggy and is not used; Wine support
goes through the SigLink COM channel only.

## 1. What the plugin does under Wine

- `plugin/SigLink/WineHost.cs` detects Wine by looking for `ntdll!wine_get_version`.
  It also reads `wine_get_host_version` (`Linux` / `Darwin`). On real Windows, or if
  detection fails, it reports "not Wine".
- `SerialLinkTransport.FindCandidatePorts()` skips the WMI VID/PID query under Wine.
  Wine's WMI has no USB PnP tree, so the query would return nothing instead of failing.
  The plugin then sends HELLO to every port from `SerialPort.GetPortNames()`, using the
  usual back-off for ports that don't answer (docs/02 §7).
- The log gets one line: `transport: Wine <ver> on <host>, probing every COM port`.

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
- Map the ESP32 to a COM port. Use the **`/dev/cu.usbmodem*`** device, not `tty.*`:
  opening a `tty.*` device blocks until carrier detect is asserted.
  - Check whether Wine already mapped it: `ls -l "$WINEPREFIX/dosdevices"`.
  - If not, map it by hand:
    `ln -s /dev/cu.usbmodem1101 "$WINEPREFIX/dosdevices/com5"`.
  - Or set it in the registry: `HKLM\Software\Wine\Ports` → `"COM5"="/dev/cu.usbmodem1101"`.
- On Linux, Wine maps `/dev/ttyACM*` automatically. The user must be in the
  `dialout` group.
- On macOS (Homebrew `wine-stable` 11.0, tested 2026-12-19), Wine creates **no** COM
  port for the board: `dosdevices/` holds only `c:` and `z:`. Register it by hand, with
  SigmaStudio closed. A bare `dosdevices/com5` symlink is not enough: the plugin reads
  `HKLM\HARDWARE\DEVICEMAP\SERIALCOMM`, which only mountmgr fills in.

  ```bash
  WINE="/Applications/Wine Stable.app/Contents/Resources/wine/bin/wine"
  "$WINE" reg add 'HKLM\Software\Wine\Ports' /v COM5 /t REG_SZ /d /dev/cu.usbmodem14201 /f
  "$WINE"server -k   # next start: SERIALCOMM has COM5, dosdevices/com5 -> /dev/cu.usbmodem14201
  ```

  Use `/dev/cu.*`, never `/dev/tty.*`: opening `tty.*` blocks until DCD is asserted. The
  `usbmodemNNNNN` name depends on the physical USB port.

## 4. Installing the plugin

Do the same as `plugin/install.ps1`: add an entry to
`<prefix>/drive_c/users/<user>/AppData/Roaming/Analog Devices/SigmaStudio 4.7/addins.xml`:

```xml
<addin name="SigLink.dll" path="C:\SigLink" Enabled="True" />
```

Copy `SigLink.dll` into `<prefix>/drive_c/SigLink/`. A `Z:\...` path to the host
filesystem also works.

## 5. Status on macOS (2026-12-19, open)

With COM5 registered, the plugin logs the Wine line but then nothing. `Probe()` logs
every outcome, so the worker is stuck inside it. Under Wine the plugin now logs each probe
step (`probe COM5: open` / `opened, purge` / `HELLO`), so the last line shows where it
stalls. `SigLinkCli.exe --port COM5 info` (run from the plugin folder with SigmaStudio
closed) does the same probe without SigmaStudio.

## 6. Test checklist

1. SigmaStudio starts, and the SigLink block appears in the Hardware Configuration toolbox.
2. The log shows the Wine line, and the block connects ("SigLink fw X.Y (COMx)").
3. **ESP32-C3: does the chip reset when the port opens?** The host CDC driver raises
   DTR/RTS on open, before Wine applies `DtrEnable=false`. The C3 USB-Serial-JTAG reset
   logic may see that. A reset shows as a delay or a failed first HELLO, with the C3
   re-enumerating. The ESP32-S2 emulates the reset in firmware and should not be affected.
4. Unplug, then replug: the block disconnects and reconnects. The port-presence check
   reads `SERIALCOMM`, so check that Wine updates it on hot-plug. If it doesn't, the
   disconnect is still caught by the 2 s HELLO heartbeat.
5. Link/Compile/Download, live sliders, Readback.
6. EEPROM Write Program and Backup/Restore. The WP pin and /RESET go through the bridge,
   so they should behave the same as on Windows.
