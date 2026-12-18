# SigLink

A USBi replacement for **ADI SigmaStudio** + **ADAU1701**:
a SigmaStudio channel plugin (C#) ↔ USB-CDC ↔ **ESP32-C3** or **ESP32-S2** ↔ I2C ↔ ADAU1701.

**Homepage, downloads and user guides: [https://siglink.pages.dev/](https://siglink.pages.dev/)**
(Vietnamese / English / Thai; one install package per board, same plugin). The same packages are attached
to the [GitHub releases](https://github.com/BeeDSP/SigLink/releases).

Status: **v0.3**. Works with SigmaStudio 4.7: Link-Compile-Download, sliders, safeload and
Readback verified on hardware. Self-boot EEPROM: Backup / Restore verified; Write Program's image
format verified byte-for-byte against SigmaStudio's own export, the on-board self-boot run is
still to be confirmed.

| Path | Contents |
|---|---|
| `docs/` | Protocol specs. Start with [docs/README.md](docs/README.md) |
| `plugin/SigLink/` | Channel plugin (.NET Framework 4.7.2, x86) |
| `plugin/SigLink.Tests/` | Unit tests: L2 test vectors, parser, ADAU1701 mapping |
| `plugin/SigLinkCli/` | Bench/debug tool using the plugin's transport (no SigmaStudio needed) |
| `fw/` | Bridge firmware (ESP-IDF v5.5): ESP32-C3 (USB-Serial-JTAG) and ESP32-S2 (TinyUSB CDC) |
| `release/` | Install packages + download site (`build_site.py`), per-board guide fragments in `release/boards/<chip>/` |

## Wiring (reference boards)

| ADAU1701 board | ESP32-C3 SuperMini | ESP32-S2 Mini (Wemos/Lolin) |
|---|---|---|
| SD (SDA) | GPIO5 | GPIO35 |
| SC (SCL) | GPIO6 | GPIO33 |
| WP (EEPROM write protect, optional, open-drain) | GPIO7 | GPIO18 |
| R (/RESET, optional) | GPIO8 (strapping pin, must be high at C3 boot: the board's /RESET pull-up does that) | GPIO16 |
| G (GND) | GND | GND |
| log UART (optional, 115200) | GPIO21 TX / GPIO20 RX | GPIO39 TX / GPIO40 RX |
| PC | native USB | native USB (OTG) |

On the S2 Mini, GPIO35, 33, 18, 16 and GND are five holes in a row on the outer header (back
view, USB-C down: left edge), in the order of the ADAU header SD SC WP, then R and G swapped.
Don't use GPIO15 there (on-board LED to GND). Change pins with `idf.py menuconfig` → *SigLink bridge*
(defaults per target in `fw/main/Kconfig.projbuild`). External pull-ups on SDA/SCL are required.

## Firmware

One build dir per chip (`sdkconfig.defaults` + `sdkconfig.defaults.<chip>` apply automatically):

```powershell
. D:\ESP-IDF\esp-idf\export.ps1
cd fw
idf.py -B build-esp32c3 -DIDF_TARGET=esp32c3 -DSDKCONFIG=build-esp32c3/sdkconfig build
idf.py -B build-esp32s2 -DIDF_TARGET=esp32s2 -DSDKCONFIG=build-esp32s2/sdkconfig build
idf.py -B build-esp32c3 -p COM3 flash    # close SigmaStudio first: the plugin holds the COM port
```

The S2 build pulls `espressif/esp_tinyusb` from the component registry (`main/idf_component.yml`).
Flashing an S2 by hand: its ROM download mode is a different COM port (`303A:0002`); hold 0, press
RST, release 0, then `idf.py -B build-esp32s2 -p <that port> flash`, then press RST.
Logs go to UART0 (pins above, 115200). The USB port carries only L2 frames.

## Plugin

1. Copy `plugin/Directory.Build.local.props.example` → `plugin/Directory.Build.local.props` and set `SigmaStudioDir` to the SigmaStudio install folder (it must contain `BaseLib.dll`, `DataLib.dll`, `FixIntLib.dll`, `Northwoods.Go.dll`).
2. Build `Debug|x86`: `dotnet build SigLink.sln -p:Platform=x86` (or Visual Studio).
3. Tests: `dotnet test plugin/SigLink.Tests -p:Platform=x86`.
4. Register in SigmaStudio (close SigmaStudio first): `pwsh plugin/install.ps1`.
   This adds `<addin name="SigLink.dll" path="…\plugin\SigLink\bin\x86\Debug" Enabled="True" />` to
   `%APPDATA%\Analog Devices\SigmaStudio 4.7\addins.xml`. `-Uninstall` removes it.
5. In SigmaStudio → Hardware Configuration: drag **SigLink (ESP32-C3 USB)** from Tree ToolBox › Communication Channels, wire it to the ADAU1701 IC block. The block shows `SigLink fw 1.3 (COMx)` in green when the bridge is found.

Buttons on the block:

| Button | Does |
|---|---|
| Reset DSP | Pulses the ADAU1701 /RESET (it restarts / self-boots) |
| Write Program | Builds the self-boot image from the last Link-Compile-Download **with the current parameter values** (slider/safeload changes included), writes it to the EEPROM (0x50) with WP handling, verifies it, then offers a reset and checks that the DSP really booted it |
| Backup | Reads the whole EEPROM (size auto-detected) into a `.bin` |
| Restore | Writes a `.bin` (or SigmaStudio's `E2Prom.bin` / `E2Prom.Hex` export) to the EEPROM, only the 32-byte pages that differ, then verifies |

Log: `%LOCALAPPDATA%\SigLink\log.txt`. The first call of each kind dumps the full Package list (used to answer Q2–Q7).

## Release: install packages + download site (for users)

Inside an ESP-IDF environment (it builds both firmwares), with the Release|x86 plugin built
(`dotnet build plugin/SigLink/SigLink.csproj -c Release -p:Platform=x86`, Windows):

```
python release/build_site.py [--plugin-dll path\to\SigLink.dll] [--skip-fw-build]
gh release create v<release> --repo BeeDSP/SigLink --title "SigLink <release>" --notes-file <notes.md> dist/release-assets/*.zip
cd dist && wrangler pages deploy site --project-name siglink --branch main    # https://siglink.pages.dev
```

The site does not host the packages: every download button links the GitHub release asset
(`https://github.com/BeeDSP/SigLink/releases/download/v<release>/<zip>`), so publish the release
before (or right with) the site. Old `/download/<zip>` URLs redirect there (`_redirects`).
For a site-only change, keep the released files byte-identical:
`gh release download v<release> --repo BeeDSP/SigLink --dir <D>` then `build_site.py ... --packages-from <D>`.

Run the deploy from `dist/`: Pages then also deploys `dist/functions/_middleware.js` (copied from
`release/functions/`), the language detection. Vietnamese pages sit at the root (`/`, `/esp32c3`,
`/esp32s2`), English ones under `/en/`, Thai ones under `/th/`. A Vietnamese page redirects to the
language the browser prefers most (`Accept-Language`; English if it lists none of the three); the
language links (`?lang=vi|en|th`) store the choice in a `siglink_lang` cookie, which wins over the
header. English and Thai pages are only switched by that cookie.

`release/release.json` holds the release number, the boards, the site URL and the pinned esptool.
Output `dist/site/`: `index.html` (pick a board), `esp32c3.html` / `esp32s2.html` (online guide with
the GitHub download button, SHA-256), the same pages under `en/` and `th/`, `guide/`, `favicon.ico`
(the plugin's icon), `og/` (link-preview images); packages in `dist/release-assets/SigLink-<release>-<chip>.zip` (≈ 11 MB each).
The guide is one template per language (`release/package/index.html` Vietnamese,
`release/i18n/<lang>/index.html` English and Thai) plus per-board fragments (`release/boards/<chip>/*.html`,
`board.json`; translations in `release/boards/<chip>/<lang>/`). Each zip carries the Vietnamese and
English guides (`index.html`, `index.en.html`); Thai is on the site only; the same `siglink-setup.ps1` reads the chip from
`manifest.json`. Each zip:

| In the zip | |
|---|---|
| `install.bat` | (1) installs/replaces the plugin: copies `SigLink.dll` to `%LOCALAPPDATA%\SigLink\plugin`, removes the downloaded-file mark (.NET won't load a marked DLL), registers it in `addins.xml` (replaces any existing `SigLink.dll` entry, backup `addins.xml.siglink-backup`); (2) finds the board by VID/PID, flashes the firmware with the bundled `esptool.exe` (S2: switches it to the ROM download mode and follows it to its new COM port, or asks for the 0+RST buttons on a blank board), waits for it, checks HELLO + ADAU1701 (0x34) + EEPROM (0x50). Options: `-PluginOnly`, `-FirmwareOnly`, `-Port COMx`, `-Force` |
| `index.html`, `guide/` | step-by-step user guide (Vietnamese, images in `guide/`), offline copy of the online one: board, SigmaStudio install, wiring, install.bat, first project, Backup, Write Program |
| `uninstall.bat` | removes the plugin registration and DLL (firmware untouched) |
| `plugin/`, `firmware/` | `SigLink.dll` (Release x86), merged firmware image for offset 0x0 |
| `tools/esptool/` | Espressif's standalone esptool (pinned version + SHA-256 in the build script, GPLv2 license and source link included): **no Python or ESP-IDF needed** |
| `manifest.json`, `SHA256SUMS.txt` | chip, board, versions; payload check done by the setup |

User prerequisites: SigmaStudio 4.7 installed and started once; the board plugged in and wired. The setup runs on the Windows PowerShell 5.1 that ships with Windows.

Note for development: `install.bat` and `plugin/install.ps1` both own the `SigLink.dll` entry; run `pwsh plugin/install.ps1` to point SigmaStudio back at your build folder.

## Bench tool

```powershell
plugin\SigLinkCli\bin\x86\Debug\SigLinkCli.exe info | scan | bench | reset
plugin\SigLinkCli\bin\x86\Debug\SigLinkCli.exe read 0x081C 2
plugin\SigLinkCli\bin\x86\Debug\SigLinkCli.exe safeload 0x0010 00 80 00 00
plugin\SigLinkCli\bin\x86\Debug\SigLinkCli.exe --dev 0x50 read 0 64   # EEPROM, raw bytes
plugin\SigLinkCli\bin\x86\Debug\SigLinkCli.exe wp off | wp on          # EEPROM write protect (fw >= 1.2)
plugin\SigLinkCli\bin\x86\Debug\SigLinkCli.exe ewrite 0x0FF0 AA BB      # WP off -> write -> ACK poll -> WP on
plugin\SigLinkCli\bin\x86\Debug\SigLinkCli.exe backup my.bin            # / restore my.bin
```

Only one program can own the COM port: close SigmaStudio (or remove the SigLink block) before using the CLI or `idf.py`.

SigmaStudio DLLs are **never** committed (ADI copyright). `.gitignore` blocks `*.dll`/`*.exe`.

## License

SigLink is **source-available** under the [PolyForm Noncommercial License 1.0.0](LICENSE.md):
free to use, study, modify and share for personal, hobby, educational, research and other
noncommercial purposes (and by noncommercial organizations). **Commercial use is not allowed**
without a separate license from BeeDSP: ask through GitHub (open an issue on
[BeeDSP/SigLink](https://github.com/BeeDSP/SigLink/issues)). Because it restricts commercial use, this is not an OSI
"open source" license.

Third-party components (ESP-IDF, TinyUSB, esptool…) keep their own licenses: see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Contributions: by submitting a pull request you agree that your contribution may be distributed
under the PolyForm Noncommercial License 1.0.0 and also under commercial licenses granted by
BeeDSP.
