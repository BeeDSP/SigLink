# ESP32-S2 on Windows: "Cannot open COMx … device not functioning" (open issue)

Status: **open, not reproduced here yet** (reported 2026-12-22). Nothing has been changed yet.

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

## Script follow-up, independent of the root cause

In `Install-FirmwareS2`, a non-busy open failure on the bridge port should fall back to the
manual "hold 0, press RST, release 0" path and wait for 303A:0002, instead of failing outright.
