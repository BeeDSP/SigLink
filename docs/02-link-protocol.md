# L2: Link protocol (SigLink plugin ↔ ESP32-C3 over USB-CDC)

> Part of the SigLink doc set (see [README](README.md)). Draft **protocol version 1**, doc v0.1.

## 1. Physical transport

| Item | Value |
|---|---|
| Interface | USB Full-Speed, CDC-ACM class, no USB-UART chip in between. **ESP32-C3:** the built-in **USB-Serial-JTAG** controller. **ESP32-S2:** TinyUSB CDC-ACM on the USB-OTG controller (the S2 has no USB-Serial-JTAG), firmware `usb_link_tusb.c`. |
| VID:PID | `303A:1001` (Espressif's, **fixed**, cannot be changed on the C3). Any C3/S3/C6 in USB-Serial-JTAG mode has the same ID, so it **must** be confirmed with HELLO (§7). The S2 firmware **uses the same VID:PID on purpose** (product string `SigLink ESP32-S2`, bcdDevice `0x0200`, serial = MAC), so one plugin finds both boards. The S2's ROM download mode is a different device, `303A:0002` (another COM port). |
| Windows | Appears as `COMx` (built-in usbser driver, no driver install needed) |
| Baud rate | Ignored (virtual). The plugin sets 115200 for form's sake. |
| DTR / RTS | **Hold them still: DTR = false, RTS = false, set BEFORE `Open()`.** The C3's USB-Serial-JTAG treats DTR/RTS patterns as reset / download-mode requests. Toggling them can reset the chip. The S2 firmware emulates the same behaviour: RTS=1 with DTR=0 holds it "in reset", leaving that state restarts it, into the ROM download mode if DTR=1 was seen before (esptool's sequences). Since fw 1.5 the S2 counts it as a reset only if RTS=1/DTR=0 is held 50-500 ms (docs/05). |
| Byte order | Every multi-byte field = **big-endian** |

## 2. Frame

Both directions use the same structure:

```
offset  size   field
0       1      SOF      = 0xA5
1       1      SEQ      0..255
2       1      CMD
3       2      LEN      payload length (BE), 0..MAX_PAYLOAD
5       LEN    PAYLOAD
5+LEN   2      CRC      CRC-16/CCITT-FALSE over [SEQ .. end of PAYLOAD] (excludes SOF), BE
```

- Overhead: 7 bytes/frame.
- **CRC-16/CCITT-FALSE:** poly `0x1021`, init `0xFFFF`, no reflection, xorout `0x0000`. Check value: `CRC("123456789") = 0x29B1`.
- **MAX_PAYLOAD** = **8192** in protocol v1 (declared again in HELLO). It applies to both directions.
- **Request** (plugin → C3):
  - `SEQ` = request counter, +1 for each new request (wraps 255→0).
  - `PAYLOAD` = the command's arguments.
- **Response** (C3 → plugin):
  - `SEQ` and `CMD` **echo** the request.
  - `PAYLOAD[0]` = **STATUS** (§5), followed by data (if any).
  - A response always has `LEN ≥ 1`.
- In v1 the C3 **never sends anything on its own**: no unsolicited frames, no logs over USB. See §8.

## 3. Exchange rules

1. **Strictly 1 request in flight.** The plugin sends a request and waits for the response with matching `SEQ` (or a timeout) before sending the next one.
2. The C3 handles requests **sequentially**, one at a time, and returns exactly 1 response for each valid request (correct CRC, `LEN ≤ MAX_PAYLOAD`).
3. Invalid frames (bad CRC, `LEN > MAX_PAYLOAD`, inter-byte timeout) → the C3 **drops them silently** (no response) and goes back to hunting for SOF. The plugin will time out.
4. A response whose `SEQ` does not match the request being waited on is **discarded** (stale from before) and the plugin keeps waiting.

## 4. Commands (protocol v1)

| CMD | Name | Request payload | Response payload (after STATUS) |
|---|---|---|---|
| `0x00` | HELLO | (empty) | `magic[4]="SGLK"`, `proto u8`, `fw_ver u16`, `max_payload u16` |
| `0x01` | WRITE | `dev u8`, `addr u16`, `data[N]` (N ≥ 1) | (empty) |
| `0x02` | READ | `dev u8`, `addr u16`, `n u16` (1 ≤ n ≤ MAX_PAYLOAD−1) | `data[n]` (only when STATUS = OK) |
| `0x03` | DSP_RESET (extension, §9) | (ignored) | (empty). Pulses the DSP /RESET GPIO low 10 ms. `ERR_UNKNOWN_CMD` when the firmware has no reset GPIO. Only sent when HELLO caps bit0 is set. |
| `0x04` | EEPROM_WP (extension, §9) | `wp u8`: 1 = protect, 0 = writable | `level u8` = WP pin level read back. `ERR_BAD_LEN` if LEN ≠ 1 or wp > 1; `ERR_UNKNOWN_CMD` without a WP GPIO. Only sent when HELLO caps bit1 is set. The firmware **re-protects by itself** after 2 s (`SIGLINK_EEPROM_WP_AUTO_MS`) without any request. |

`dev` = the 7-bit I2C address (ADAU1701: `0x34`–`0x37`, default `0x34`). The firmware does not validate `dev` against a list; it simply uses it.

### 4.1 HELLO (`0x00`)

- Used for **detection** and to check compatibility.
- `proto` = **1** for this doc. If the plugin sees `proto != 1`, it treats the device as incompatible: show "Incompatible firmware (proto N)" and do not connect.
- `fw_ver` = the firmware version (`major << 8 | minor`), only for display/logging.
- `max_payload` = 8192 in v1. The plugin uses `min(its own value, max_payload)`.
- fw ≥ 1.1 appends `caps u16`: bit0 = `DSP_RESET` available, bit1 (fw ≥ 1.2) = `EEPROM_WP` available. Older plugins ignore it; a missing field means caps = 0.
- HELLO does not touch I2C and must always return `STATUS = OK`.

### 4.2 WRITE (`0x01`)

The C3 performs **exactly one I2C write transaction** (L3 §3.1):

```
START | dev<<1|0 | addr_hi | addr_lo | data[0] … data[N-1] | STOP
```

- Returns OK only after the transaction has finished (all bytes ACKed).
- No chunking, no reinterpretation of the data.
- `N = LEN − 3`.

### 4.3 READ (`0x02`)

The C3 performs **one I2C transaction with a repeated start** (L3 §3.2):

```
START | dev<<1|0 | addr_hi | addr_lo | REPEATED-START | dev<<1|1 | n bytes (ACK…, last one NACK) | STOP
```

- **No STOP between the address phase and the read phase.** The ADAU1701 does not return correct data if a STOP is inserted.
- Returns the raw `n` bytes. **No masking/processing.** Masking is the plugin's job.

## 5. STATUS

| Value | Name | Meaning | Plugin handling |
|---|---|---|---|
| `0x00` | OK | Success | — |
| `0x01` | ERR_UNKNOWN_CMD | CMD not supported | Log. Incompatible fw. |
| `0x02` | ERR_BAD_LEN | Payload length wrong for the CMD (WRITE N=0, READ n=0 or too large, …) | Log. Plugin bug. |
| `0x10` | ERR_I2C_NACK | The device NACKed (address or data) | Op fails. "DSP not responding" (unpowered, wrong `dev`) |
| `0x11` | ERR_I2C_TIMEOUT | The I2C transaction did not finish in time (clock stretching / bus hung) | Op fails. The C3 has already tried to recover the bus (L3 §7). |
| `0x12` | ERR_I2C_BUS | Other bus error (SDA/SCL stuck low, arbitration lost, …) | Op fails |

The 0x10–0x1F range is reserved for I2C errors; 0x20+ is reserved for later.

## 6. Timeouts and resync

**Plugin side (waiting for a response):**
- `timeout_ms = 100 + ceil(bytes_on_i2c × 0.025)`, where `bytes_on_i2c` = `N+3` for WRITE, `n+4` for READ (address 3 B + read address byte 1 B). 0.025 ms/byte ≈ 9 bits at 400 kHz with margin. HELLO: fixed 300 ms.
- Example: WRITE Program RAM 5120 B → ~229 ms.

**When a timeout, a `SEQ` mismatch, or a response with STATUS `0x10`/`0x11`/`0x12` occurs:**
1. `DiscardInBuffer()`.
2. **Retry once** with the same op and a new SEQ. Every v1 op is **idempotent**: writing the same data twice gives the same result, and reads have no side effects. In the worst case, setting IST twice writes the same values again, which is harmless.
3. Still failing → the op fails, and the plugin sends HELLO to check the link. If HELLO also fails → treat it as disconnected.
4. `0x01`/`0x02` (protocol errors) → **no retry**, fail immediately and log.

Retrying a NACK once is worth it: it covers the brief window after an ADAU reset/self-boot (L3 §1).

**C3 side (parser):**
- State machine: `HUNT_SOF → HEADER(4 B) → PAYLOAD(LEN) → CRC(2 B)`.
- In HEADER, if `LEN > MAX_PAYLOAD` → drop it, **rescan starting from the byte right after that SOF** (same as a CRC error).
- **Inter-byte timeout 50 ms.** Mid-frame with no new byte for 50 ms → drop it, go back to HUNT_SOF.
- When the CRC is wrong → **rescan starting from the byte right after that SOF** (not skipping the whole frame), so a 0xA5 inside the payload of a real frame is not missed.

## 7. Device detection (plugin)

1. Every **1 s**, while not connected: list COM ports whose PnP ID contains `VID_303A&PID_1001` (WMI `Win32_PnPEntity`, `PNPDeviceID LIKE 'USB\\VID_303A&PID_1001%'`, take `COMx` from `Name`). If WMI fails, fall back to `SerialPort.GetPortNames()` and try each port.
   - **Under Wine** (Linux/macOS; detected by `ntdll!wine_get_version`, see `WineHost.cs`): skip WMI, whose Wine implementation has no USB PnP tree and returns an empty result instead of failing, and try every host USB CDC device (`/dev/cu.usbmodem*` on macOS, `/dev/ttyACM*` on Linux), listed by the host's `/bin/sh` (docs/04 §9) and opened through Wine's `\\?\unix\` namespace by `WineSerialIo`. No COM port mapping is needed; docs/04 §5 explains why `System.IO.Ports` is not used there.
2. For each candidate:
   - Open with `DtrEnable = false`, `RtsEnable = false`, `ReadTimeout = 300`.
   - `DiscardInBuffer()`.
   - Send HELLO and wait ≤ 300 ms.
   - Correct `magic` + `proto == 1` → **connected**: keep the port, fire `ConnectionChanged(true, "SigLink fw X.Y (COMx)")`.
   - Otherwise close the port and try the next one.
3. While connected and idle: every **0.5 s** check that the COM port still exists (`SerialPort.GetPortNames()`, a registry read), every **2 s** a quiet HELLO (no I2C traffic; 2 misses = lost). An unplugged USB CDC port often doesn't raise an error until the next I/O, so without this the block stays \"connected\" until SigmaStudio's next write fails. The connection is also lost on any I/O exception or when HELLO fails after an op timeout (§6). Measured: unplug → disconnected in < 0.5 s; replug → connected ≈ 1–2 s after the C3 enumerates. `BaseChannel.UsbDeviceNotification` (if SigmaStudio calls it) triggers an immediate check / rescan without back-off.
4. v1 uses the **first** device found (one bridge per SigmaStudio process, shared by all channel blocks).
5. Implementation detail: a port that fails the probe (busy, no HELLO) is retried with exponential back-off (1, 2, 4 … 30 s) instead of every second, so the plugin does not keep grabbing a port that `idf.py flash/monitor` wants. A port that disappears and comes back is probed immediately.
6. Host parser: while a frame is incomplete it also looks for a later SOF that starts a complete CRC-valid frame, so a stray `0xA5` with a plausible LEN cannot stall a real response until the timeout.

## 8. Requirements for the bridge firmware related to USB

- **Disable the console/logs on USB-Serial-JTAG**, both the app and the **2nd-stage bootloader**. Route the console to UART0, or set it to none, so log text does not mix into the binary stream.
- The C3's ROM may still print a boot message onto USB on reset. SOF/CRC hunting (§6) absorbs that junk, but the plugin should `DiscardInBuffer()` before HELLO.
- RX buffer ≥ `MAX_PAYLOAD + 7` + margin (≥ 9 KB). TX buffer sized for the largest response (READ of 8191 B).
- When the PC has not opened the port, writes to USB must not block forever: use a TX timeout of **10 ms**, then drop the frame.
- **(Q8, answered)** Opening with DTR = RTS = false works: the C3 sends normally and does not reset.
- **ESP32-S2 / TinyUSB gotcha:** TinyUSB makes the CDC TX FIFO *overwritable* while DTR is low (`CFG_TUD_CDC_TX_OVERWRITABLE_IF_NOT_CONNECTED`, default 1), and the plugin keeps DTR low: a response longer than the FIFO would overwrite itself. `fw/CMakeLists.txt` builds TinyUSB with it set to 0 and `usb_link_tusb.c` refuses to compile otherwise. The S2 writer refills the 4 KB FIFO as the host drains it and drops the frame after 10 ms **without progress**.
- **ESP32-S2 logs:** UART0's default pins (GPIO43/44) are not on the S2 Mini headers; the console is moved to GPIO39 (TX) / GPIO40 (RX). The S2 ROM prints nothing on USB in a normal boot.
- **ESP-IDF gotcha (C3):** with the console on UART0, IDF never detaches the ROM's printf channel 2 (= USB-Serial-JTAG), so the 2nd-stage bootloader and early app logs still leak onto USB. The firmware sets `CONFIG_BOOTLOADER_LOG_LEVEL_NONE`, early log level WARN, and `app_main` calls `esp_rom_install_channel_putc(2, NULL)` before restoring INFO (UART only).

- **Length check per CMD** (after a valid CRC):
  - HELLO: any LEN, the payload is ignored.
  - WRITE: `LEN ≥ 4` (dev + addr + ≥1 data byte), otherwise `ERR_BAD_LEN`.
  - READ: `LEN == 5` and `1 ≤ n ≤ MAX_PAYLOAD − 1`, otherwise `ERR_BAD_LEN`.
  - CMD not known: respond `ERR_UNKNOWN_CMD`, echoing SEQ/CMD.
  - Error responses are still valid frames with a CRC.

## 9. Extensions (not in v1, reserved)

- `CMD 0x03..0x0F`: reserved for **v1-compatible** extensions (e.g. `XFER` = a list of WRITE/READ ops in one frame to cut safeload round trips, `SAFELOAD` done on the device side, `SET_I2C_SPEED`).
- `CMD 0x10..0x7F`: reserved.
- When a new CMD is added: bump `fw_ver`, keep `proto = 1` if old CMDs are unchanged, and add a `caps` field to the end of the HELLO response (an old plugin ignores extra bytes, because it only reads the fields it knows).
- Changing the meaning of an old CMD → `proto = 2`.

## 10. Test vectors

The CRC is computed with the algorithm in §2 (verified with check value 0x29B1).

| Case | Bytes (hex) |
|---|---|
| HELLO req, SEQ=01 | `A5 01 00 00 00 F2 74` |
| HELLO rsp (OK, "SGLK", proto 1, fw 1.0, max 8192) | `A5 01 00 00 0A 00 53 47 4C 4B 01 01 00 20 00 3C AB` |
| WRITE req, SEQ=02, dev 0x34, addr 0x081C, data `00 1C` | `A5 02 01 00 05 34 08 1C 00 1C 3F 53` |
| WRITE rsp OK | `A5 02 01 00 01 00 10 0A` |
| READ req, SEQ=03, dev 0x34, addr 0x081A, n=3 | `A5 03 02 00 05 34 08 1A 00 03 4D 7B` |
| READ rsp OK, data `12 34 56` | `A5 03 02 00 04 00 12 34 56 CE CF` |
| WRITE rsp, SEQ=04, ERR_I2C_NACK | `A5 04 01 00 01 10 CF BE` |

Recommended tests for both sides:
- A parser fed **byte by byte** and fed in **arbitrary chunks**.
- Junk (ASCII text, a stray `0xA5`) before a frame.
- A frame with a flipped CRC bit, which must be dropped.
- `LEN = MAX_PAYLOAD + 1`, which must be dropped.
- A frame stopping partway, which must be dropped after 50 ms.
- 2 frames back to back in the same buffer.

## 11. Performance

Measured 2026-12-15 (fw 1.1, ESP32-C3, I2C 400 kHz, plugin transport via `SigLinkCli bench`):

| Operation | Measured |
|---|---|
| Small READ round trip (2 B) | **0.44 ms** |
| READ Program RAM 5120 B | 129 ms |
| READ Param RAM 4096 B | 103 ms |
| WRITE Program RAM 5120 B | 132–135 ms |
| Safeload 1 param (4 RTs) | 6 ms |

Original estimate (on paper):

| Operation | RTs | Estimated time |
|---|---|---|
| Full download (CoreReg + 5120 B program + 4096 B param + 24 B HWConfig) | 4 | dominated by I2C: ~9.3 KB × 22.5 µs ≈ **0.21 s** at 400 kHz |
| One normal param write (slider without safeload) | 1 | ~1–2 ms |
| Safeload of a group of 5 params (e.g. one biquad) | 12 | ~12–25 ms |
| Readback (write capture + read 3 B) | 2 | ~2–4 ms |
