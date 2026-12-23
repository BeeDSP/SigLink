# SigLink: a USBi replacement for SigmaStudio (ADAU1701) over an ESP32-C3

> **Status:** v0.2 (2026-12-15). Plugin + C3 firmware implemented and tested on hardware at the L2/L3 level (CLI bench). SigmaStudio end-to-end (Q2–Q7) still to be run.
> This doc set is **standalone**. It does not depend on any other repo or file.

## 1. Goal

ADI SigmaStudio needs a **USBi** (USB↔I2C/SPI programmer) to talk to the DSP. SigLink replaces the USBi with:

- **A channel plugin for SigmaStudio** (a .NET DLL). It appears in Toolbox › Channel. The user drags it onto the schematic in place of the USBi block.
- **An ESP32-C3** plugged into the PC via its built-in USB. It acts as a USB-CDC ↔ I2C bridge.
- **An ADAU1701** (SigmaDSP family "Sigma100") on the I2C bus of the C3.

Expected result: **Link-Compile-Download**, live tuning (sliders, safeload) and **Readback** all work in SigmaStudio, exactly as with a USBi.

## 2. The three protocol layers

```
┌──────────────────────┐
│ SigmaStudio (x86)     │
│  IC block "Sigma100"  │
└─────────┬────────────┘
          │  (L1) Plugin API: BaseChannel / BaseHWdriver
          │       Package{parameterName,address,values,mode,read}
          │       → 01-sigmastudio-plugin.md
┌─────────▼────────────┐
│ SigLink plugin (DLL)  │  holds all ADAU1701 knowledge:
│                       │  safeload, readback, 28-bit mask, splitting
└─────────┬────────────┘
          │  (L2) Link protocol over USB-CDC (COM port)
          │       framed SOF+SEQ+CMD+LEN+payload+CRC16
          │       HELLO / WRITE / READ
          │       → 02-link-protocol.md
┌─────────▼────────────┐
│ ESP32-C3 firmware     │  a "dumb" bridge: 1 request = 1 I2C transaction
└─────────┬────────────┘
          │  (L3) I2C to ADAU1701 (≤400 kHz, repeated-start read)
          │       → 03-adau1701-i2c.md
┌─────────▼────────────┐
│ ADAU1701              │
└──────────────────────┘
```

| Doc | What it defines | Who reads it |
|---|---|---|
| [01-sigmastudio-plugin.md](01-sigmastudio-plugin.md) | How SigmaStudio loads and calls the plugin; the meaning of `Package`; how each call maps to L2 operations | Plugin author (C#) |
| [02-link-protocol.md](02-link-protocol.md) | USB framing, commands, error codes, timeouts, resync, device detection, test vectors | Both plugin and firmware |
| [03-adau1701-i2c.md](03-adau1701-i2c.md) | I2C transactions, the parts of the ADAU1701 memory map that matter, safeload / readback / download sequences, firmware requirements | Firmware author (C3) + plugin (sequences) |
| [04-wine.md](04-wine.md) | Running SigmaStudio + SigLink under Wine (Linux/macOS): Wine detection in the plugin, building on Linux, COM port mapping, test checklist | Plugin author + testers |
| [05-s2-windows-open-failure.md](05-s2-windows-open-failure.md) | Open issue: ESP32-S2 bridge port fails to open on Windows ("device not functioning"); hypothesis, evidence to collect, download mode without buttons | Firmware author + setup script |

## 3. Approaches considered and the choice

| Approach | Description | Verdict |
|---|---|---|
| Emulate a real USBi at the USB level | The C3 pretends to be a USBi (Cypress FX2, ADI VID/PID, closed protocol, firmware loaded at enumeration) | **Rejected.** The C3 has no USB OTG (only a fixed USB-Serial-JTAG), and the protocol is closed. |
| **"Dumb" bridge** (chosen) | The C3 only knows **I2C WRITE / READ** at a 16-bit subaddress. The plugin builds safeload, readback, masking etc. out of those two primitives. | **Chosen.** The firmware is tiny and easy to test. All knowledge of the ADAU and of SigmaStudio lives in one place (C#). Swapping MCUs only means rewriting the very simple bridge. The cost is a few extra round trips for safeload (≤ 12 round trips ≈ 12–25 ms per group of 5 params), which is acceptable for live tuning. |
| "Smart" bridge | The C3 has a SAFELOAD/READBACK command and does the sequences itself | Fewer round trips, but the logic is split across two places, and the firmware has to know about the ADAU. Can be added later as an **extension command** (L2 §9) without breaking v1. |
| Wi-Fi / BLE transport | Talk to the C3 wirelessly | **Dropped.** It needs pairing, discovery and power-save handling, and has large latency spikes. With USB you just plug the cable in. |

## 4. Design decisions (decision log)

| # | Decision | Reason |
|---|---|---|
| D1 | Transport = native **USB-Serial-JTAG (CDC-ACM)** of the ESP32-C3. No USB-UART chip. | Cable straight to the C3. VID/PID fixed at `303A:1001`. |
| D2 | **Dumb bridge**: L2 only has `HELLO`, `WRITE`, `READ` | See §3 |
| D3 | Every frame has a **SOF (0xA5) + CRC-16/CCITT-FALSE** | The USB link is reliable, but the stream can be **polluted** by the C3's ROM boot log or by opening the port mid-stream. SOF+CRC lets the receiver resync on its own. |
| D4 | **Strict request/response**: one request in flight at a time, `SEQ` echoed back | Simple. USB round trip ≈ 1–2 ms is fast enough. No BLE-style batching. |
| D5 | The **I2C device address is sent in every request** | The ADAU1701 has 4 possible addresses (ADDR0/ADDR1 pins). The firmware stores no config. |
| D6 | Big-endian for every multi-byte field of L2 | Same as the ADAU's subaddress/data order, so a hex dump is easy to read |
| D7 | Safeload groups have **at most 5** params | Hardware limit: the ADAU1701 only has 5 safeload slots |
| D8 | The plugin **preserves the order** of the Packages from SigmaStudio | The old BLE plugin let pending safeloads be overtaken by normal writes. Fixed here. |
| D9 | Implement only `Read(Package)`, `Write(Package)`, `Write(Package[])`, `ReadWrite(Package[])`. `Read(Package[])` and the other overloads: log + "not supported". | The earlier plugin found SigmaStudio never calls the other overloads. `ReadWrite` is needed for Readback (write the capture address, then read). |
| D10 | No OS version check in the plugin | Serial I/O + .NET 4.7.2 work on every supported Windows. Win10 was only needed for BLE/WebView2. Whether a specific API is missing on an older version: check later. |
| D11 | One transport per SigmaStudio process, shared (ref-counted) by every channel instance | SigmaStudio may create extra channel objects (toolbox, copy/paste, reload). Separate transports would fight over the single COM port. v1 = one bridge anyway. |
| D14 | Several open projects (one SigmaStudio) share the bridge and the DSP: one process-wide lock for EEPROM/reset operations, and the block of a project whose program is **not** the last one downloaded shows "DSP: other project" (warning only, writes are not blocked) | Two projects driving one ADAU1701 can't both be right: the last download wins and the other project's sliders would write into a foreign program silently. Several boards = pin each block to one C3 (not done; USB serial number). |
| D13 | Optional `EEPROM_WP` extension (CMD `0x04`, caps bit1) on an open-drain GPIO, with firmware auto re-protect | The firmware stays a dumb bridge (doesn't guess which writes target the EEPROM); the host unprotects only around an EEPROM write, and a crashed host can't leave it writable. |
| D15 | **ESP32-S2** support (Wemos/Lolin S2 Mini): TinyUSB CDC-ACM enumerating as the same `303A:1001`, the USB-Serial-JTAG DTR/RTS reset behaviour emulated in firmware. Same L2, same plugin; one install package per board | The plugin and its WMI scan stay unchanged (no rebuild). Reusing Espressif's USJ PID is fine for this tool; a dedicated PID would need a plugin change. Cost: the S2's ROM download mode is another COM port, so the setup script waits for it (and the first flash of a blank board needs the 0+RST buttons). |
| D12 | Optional `DSP_RESET` extension (CMD `0x03`, HELLO caps bit0) driving the ADAU1701 /RESET from a C3 GPIO | Lets the user restart / re-self-boot the DSP from the channel block ("Reset DSP" button). v1-compatible per L2 §9. |

## 5. Scope

**In v1:**
- Self-boot EEPROM: Write Program (image built from the last download), Backup, Restore (L3 §6a). Added in v0.3.
- 1 PC, 1 C3, 1 ADAU1701 (one IC per channel).
- Link-Compile-Download.
- Live tuning (normal writes + safeload).
- Readback (ReadWrite).
- Read (`Read(Package)`).
- Automatic device detection, plus a connection-state label on the block.

**Not in v1 (non-goals):**
- Multiple ICs / multiple bridges.
- SPI.
- Other SigmaDSP chips. (The ADAU1401/1702 share the Sigma100 family and probably work, but are untested.)
- Wi-Fi / BLE.
- Emulating a USBi.

**Anti-goal:** the plugin must not reverse-engineer or extract anything from SigmaStudio. It only implements the official plugin interface (BaseChannel/BaseHWdriver).

## 6. Open questions (must be checked in SigmaStudio on Windows)

Each item gives how to check it. The plugin must log each Package type the **first** time it sees it (see L1 §8) so these can be answered from the log.

| # | Question | How to check | Affects |
|---|---|---|---|
| Q1 | ~~How to install the DLL~~ **Answered:** an `<addin name="SigLink.dll" path="<dir>" Enabled="True"/>` entry in `%APPDATA%\Analog Devices\SigmaStudio 4.7\addins.xml` (`plugin/install.ps1`), or copy the DLL into the SigmaStudio folder. See L1 §2. | — | Deployment |
| Q2 | ~~Shape of ReadWrite for Readback~~ **Answered:** 2 packs (write capture 2 B, `FixInt32Package` read 3 B, both at `0x081A`, mode −1). The value must be delivered through the `IAsyncRead` callback. See L1 §6.4. | — | L1 §6.4 |
| Q3 | Does SigmaStudio use the return value of `Read(Package)` when the driver has `IAsyncRead`? | Log; try returning a filled value vs an empty one | L1 §6.3 |
| Q4 | Effect of `PCdevicesCount` returning 0 (no device) on Link/Download, and when it is called | Unplug the C3 → Link | L1 §4.3 |
| Q5 | ~~Download order~~ **Answered:** exactly L3 §5.5 (CoreRegister `00 18` → Program 5120 B → Param 4096 B → HWConFiguration 24 B, all `Write(Package)`, mode 0). Slider/DC changes arrive as single `Write(Package)` (FixInt32Package, mode 0). | — | L3 §5.5 |
| Q6 | Which `parameterName` values appear for cells other than Program/Param/HWConfig/CoreRegister | Log | Only for the log |
| Q7 | Does `FixInt32Package.TruncatedValue` give the right value from a 3-byte readback / 4-byte param read? | Compare with the value SigmaStudio shows via USBi (if one is available) or a computed value | L1 §6 |
| Q8 | ~~DTR = RTS = false OK?~~ **Answered (HW, 2026-12-15):** yes. The C3 does not reset and sends responses normally with both lines held false. | — | L2 §1, §7 |
| Q9 | ~~Exact API signatures~~ **Answered** from the public metadata of SigmaStudio 4.7: see L1 §2.1 (notably `Package`/`PackageReturn`/`ComStatus` live in **DataLib.dll**, namespace `Analog.BaseLib.IC`; `Package.address` is `uint`). | — | L1 |

## 7. Glossary

| Term | Meaning |
|---|---|
| **Channel** | The "communication interface" block in SigmaStudio (e.g. USBi). Class `BaseChannel`. |
| **HW driver** | The object that actually Reads/Writes for one IC. Class `BaseHWdriver`. Created by SigmaStudio itself via attributes. |
| **Package** | One read/write request that SigmaStudio hands to the driver |
| **Param RAM** | The ADAU1701 parameter memory: 1024 words × 4 bytes (28-bit, 5.23 format) |
| **Program RAM** | The ADAU1701 program memory: 1024 words × 5 bytes (40-bit instruction) |
| **Safeload** | A mechanism for loading ≤5 params into Param RAM atomically on a frame boundary (no glitch) |
| **Readback / Data capture** | Capturing the value of a point in the DSP program in real time: write the program step to the capture register, then read 3 bytes |
| **Round trip (RT)** | One L2 request + its response |
| **5.23** | Signed fixed point, 5 integer bits + 23 fractional bits (28 bits total) |
