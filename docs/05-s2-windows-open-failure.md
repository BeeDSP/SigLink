# ESP32-S2 on Windows: "Cannot open COMx … device not functioning"

Status: **port open fixed in SigLink 0.5.2** (firmware 1.5, plugin 0.4.2; 2026-12-23), reported
2026-12-22. With 0.5.2 a user's PC opens the port. Switching to download mode without the buttons
still failed there; 0.5.3 (firmware 1.6) should fix that, **not tested on an S2 yet**.

## Cause (confirmed on Windows 10 22H2 with an S2 Mini, fw 1.4)

The main hypothesis below was right. After plug-in Windows leaves the port at RTS=1, DTR=0
(`mode COMx`, `GetCommState`). .NET `SerialPort.Open()` with both lines disabled first writes DTR
(still off), then drops RTS, so the firmware saw (DTR 0, RTS 1) → (0, 0), took it for a reset
pulse and rebooted in the middle of `Open()`. After the reboot RTS is on again: every open fails.

| Test on the user's PC | Result |
|---|---|
| USB product string | `SigLink ESP32-S2`: fw 1.4 was running |
| .NET `Open()` 100 ms after enumeration, RTS left on | failed 5/5, board re-enumerated |
| Same, DTR/RTS cleared first in one `SetCommState` | OK 5/5, then SigmaStudio downloads |
| Win32 `CreateFile` with the lines untouched | stable, HELLO answered |

The USB control transfers were not captured.

## Fix

- **Firmware 1.5** (`fw/main/reset_lines.h`, host test `fw/test/test_reset_lines.c`): RTS=1/DTR=0
  followed by its release is a reset only if it was held 50-500 ms (every deliberate reset holds
  it about 100 ms), and only if the host had set another state since the board was attached. The
  time alone is not enough: a program that opens the port 50-500 ms after plug-in would still
  have rebooted the board.
- **Plugin 0.4.2** (`ComPortLines` in `SerialIo.cs`): clears DTR and RTS in one `SetCommState`
  before `SerialPort.Open()`, so the plugin also works with boards still on fw 1.4.
- **`siglink-setup.ps1`**: the same for the S2 through `mode COMx: dtr=off rts=off`, so a board on
  fw 1.4 can be updated without the buttons. A bridge port that still cannot be opened (and is not
  busy) now gives a warning and goes on to the "hold 0, press RST" path.

**0.5.3 (setup script only).** With 0.5.2 a user's board still needed the buttons: `install.bat`
stopped with `FAILED: Exception setting "RtsEnable": "A device attached to the system is not
functioning."`. That is `Request-S2Download`: the port had opened (0.5.2 got past the original
bug), the board detaches as soon as RTS is released, the call that released it throws, and the
script stopped before `Wait-S2Rom`. The script now ignores errors at that point and waits up to
20 s for the 303A:0002 port.

**Firmware 1.6 (also 0.5.3).** With that script the board was on USB neither as 303A:1001 nor as
303A:0002 and still needed the buttons. Likely cause: `reboot_task` set FORCE_DOWNLOAD_BOOT and
called `esp_restart()`, which on the S2 resets the CPU but not the USB peripheral
(`esp_system_reset_modules_on_exit`), so the ROM does not enumerate. arduino-esp32 resets the USB
module at this point; the firmware now does the same. A board on fw 1.5 or older needs the
buttons one last time to get 1.6. Not confirmed on hardware yet.

To check on Windows with an S2: the block connects right after plug-in; unplug/replug reconnects;
`install.bat -FirmwareOnly -Force` flashes a running board without buttons (from fw 1.4 and from
1.5); `SigLinkCli monitor 10 2` still restarts the board; 20 opens in a row, no re-enumeration.
UART log on GPIO39: `RTS released after N ms: port open, not a reset`.

The rest of this file is the analysis as written before the cause was confirmed.

## Report

A user ran SigLink 0.5.0 (`SigLink-0.5.0-esp32s2`, plugin 0.4.0, fw 1.4) on Windows 10 with a
Lolin-style **S2 Mini** (chip marked `ESP32-S2F N4R2`, confirmed from a photo).

```
== Plugin -> SigmaStudio 4.7
   OK   copied SigLink.dll 0.4.0 to C:\Users\...\AppData\Local\SigLink\plugin
   previous registration: C:\Users\...\AppData\Local\SigLink\plugin (Enabled=True)
   OK   existing SigLink registration replaced (addins.xml backup: addins.xml.siglink-backup)
== Firmware 1.4 -> ESP32-S2 Mini
   board: COM4
FAILED: Cannot open COM4: Exception calling "Open" with "0" argument(s):
        "A device attached to the system is not functioning."
```

User's account:

- On first plug-in, no COM port appeared (blank flash, or factory firmware without USB).
- After pressing 0 + RST, COM4 appeared. Device Manager shows COM4 with no error mark.
- Every later run of `install.bat` fails the same way.

## What the script did

`tools/siglink-setup.ps1`, `Install-FirmwareS2`:

1. `Find-S2RomPorts` looks for `VID_303A&PID_0002` (the S2 ROM download mode).
2. `Select-Port` / `Find-Bridges` looks for `VID_303A&PID_1001` (a SigLink bridge).
3. `board: COM4` is printed only on the bridge path. So COM4 enumerated as **303A:1001**,
   not 0002. From the ROM path the script would have printed
   "ESP32-S2 already in download mode on COM4".
4. `Assert-PortFree COM4` → `Open-Bridge` (`SerialPort`, DtrEnable/RtsEnable = false) → `.Open()`
   throws a Win32 `ERROR_GEN_FAILURE` (31). This is not `UnauthorizedAccessException`, which
   would mean the port is busy. Nothing in this run touched COM4 before this open.

## Reading so far

- 303A:1001 on an S2 is the SigLink S2 firmware's own descriptor (`sdkconfig.defaults.esp32s2`:
  custom PID 0x1001, bcdDevice 0x0200, product "SigLink ESP32-S2").
- The "previous registration … replaced" line shows `install.bat` ran before on that PC.
- Most likely sequence: an earlier run, with the board in ROM download mode (0002), flashed
  fw 1.4. Since then the board runs SigLink, but the port cannot be opened.
- **Not confirmed yet.** See the evidence to collect below.
- An earlier guess, that the chip was an ESP32-S3 (whose ROM uses USJ 303A:1001), was ruled
  out by the chip marking.
- The ESP32-S2 build had not been confirmed on real hardware before this report.

## Main hypothesis (unverified): the firmware reboots while Windows opens the port

The S2 has no USB-Serial-JTAG. `fw/main/usb_link_tusb.c` emulates the C3's USJ DTR/RTS reset
in `line_state_cb`:

- RTS=1, DTR=0 → `s_in_reset = true`;
- the next line-state change → `reboot_task`, which runs `tud_disconnect()`, waits 100 ms,
  then calls `esp_restart()`. If DTR=1/RTS=0 was seen earlier, it first sets
  `RTC_CNTL_FORCE_DOWNLOAD_BOOT`.

If usbser.sys plus .NET `SerialPort.Open()` (CreateFile, then SetCommState with DTR/RTS
disabled) produce a transient (DTR=0, RTS=1) → (0, 0), the firmware treats it as a reset
pulse. It disconnects USB in the middle of `Open()`, and a later IOCTL in `Open()` fails with
ERROR_GEN_FAILURE. Consequences:

- every open fails;
- the SigmaStudio plugin would hit the same thing;
- `Request-S2Download` (software switch to download mode) cannot work either.

Open question for this hypothesis: the C3 USJ resets on the same pattern in hardware, yet the
C3 opens fine on Windows. Either usbser does not emit that transient, or the USJ's trigger
differs from our emulation (edge versus level). This needs data, not a guess.

Other candidates if the hypothesis fails:

- a firmware panic/boot loop (the device keeps re-enumerating);
- a control request that TinyUSB stalls on Windows (SET_LINE_CODING / GET_LINE_CODING);
- a stale device instance left over from a previous reset.

## Evidence to collect (from the user's PC)

1. **Is fw 1.4 on the board?** With the board plugged in normally (no buttons), run:
   ```powershell
   Get-PnpDevice -PresentOnly | ? InstanceId -like 'USB\VID_303A*' | % { (Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName 'DEVPKEY_Device_BusReportedDeviceDesc').Data }
   ```
   If it prints "SigLink ESP32-S2", the firmware is ours. Also ask whether the first run printed
   "OK flashed".
2. **Does the open reboot the board?** Close SigmaStudio, then run:
   ```powershell
   function ids { (Get-PnpDevice -PresentOnly | ? InstanceId -like 'USB\VID_303A*' | % { $_.InstanceId + ' [' + $_.FriendlyName + ']' }) -join ' ; ' }
   "before : $(ids)"
   $sp = New-Object System.IO.Ports.SerialPort 'COM4',115200
   $sp.DtrEnable = $false; $sp.RtsEnable = $false
   try { $sp.Open(); 'open OK'; $sp.Close() } catch { "open FAILED: $($_.Exception.Message)" }
   Start-Sleep -Milliseconds 300; "0.3 s  : $(ids)"
   Start-Sleep -Seconds 2;        "2.3 s  : $(ids)"
   ```
   If the device is gone at 0.3 s and back at 2.3 s, it rebooted on open (hypothesis confirmed).
   If it is still present and the open fails, look elsewhere.
3. Optional: the S2 log UART on GPIO39 (TX) / GPIO40 (RX), 115200, shows
   "host reset over DTR/RTS: restarting" if the emulation fires.
4. Better: reproduce on an S2 Mini here. Note that Linux cdc_acm sets the line state
   differently from Windows usbser, so the final check must still be on Windows.

## Download mode from the PC without buttons: what is possible

| S2 state | Enter download mode from the PC? |
|---|---|
| Blank flash, firmware without USB, or crashed firmware | **No.** The S2 has no USB-Serial-JTAG and the S2 Mini has no USB-UART on GPIO0/EN. With no USB device there is nothing to talk to, so hold 0, press RST, release 0. |
| ROM download mode (303A:0002) | Already there. After flashing, the script leaves it with `write_mem 0x3F408128 0 0x1` plus a watchdog reset (the forced-download flag survives an RTS reset). |
| Running SigLink S2 firmware | **Yes.** `Request-S2Download` sends the DTR/RTS sequence; the firmware sets `RTC_CNTL_FORCE_DOWNLOAD_BOOT` and restarts into the ROM. |

So by design only the first flash of a new S2 needs the buttons. The ESP32-C3 never does,
because its USJ is hardware and is always present.

Workaround meanwhile: hold 0, press RST, release 0, then run `install.bat -FirmwareOnly`. The
board then shows as 303A:0002 and the script flashes it through the ROM port without opening
the bridge port. This does not fix using the board from SigmaStudio if the hypothesis holds.

## Script follow-up, independent of the root cause (done in 0.5.2)

In `Install-FirmwareS2`, a non-busy open failure on the bridge port should fall back to the
manual "hold 0, press RST, release 0" path and wait for 303A:0002, instead of failing outright.
