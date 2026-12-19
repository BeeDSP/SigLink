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

## Release: install packages + site (for users)

Inside an ESP-IDF environment (it builds both firmwares), with the Release|x86 plugin built
(`dotnet build plugin/SigLink/SigLink.csproj -c Release -p:Platform=x86`, Windows) and Node.js installed:

```
python release/build_site.py [--plugin-dll path\to\SigLink.dll] [--skip-fw-build] [--packages-from DIR] [--skip-site]
gh release create v<release> --repo BeeDSP/SigLink --title "SigLink <release>" --notes-file <notes.md> dist/release-assets/*
cd site && npx wrangler pages deploy dist --project-name siglink --branch main    # https://siglink.pages.dev
```

`build_site.py` builds the packages (`dist/release-assets/SigLink-<release>-<chip>.zip`, about 11 MB each),
writes `site/src/data/release.json` (release number, versions, zip size and SHA-256; not committed), runs
`npm run build` in `site/` (`npm ci` first when `site/node_modules` is missing) and writes
`site/public/_redirects` (before the build, so every build copies it to `site/dist/`; git-ignored). `--skip-site` builds the packages only. `release/release.json` holds the release
number, the boards, the site URL and the pinned esptool; `release/boards/<chip>/board.json` the board name and wiring.

The site does not host the packages: every download button links the GitHub release asset
(`https://github.com/BeeDSP/SigLink/releases/download/v<release>/<zip>`), so publish the release
before (or right with) the site. Old `/download/<zip>` URLs redirect there (`_redirects`).
For a site-only change, keep the released files byte-identical:
`gh release download v<release> --repo BeeDSP/SigLink --dir <D>` then `build_site.py ... --packages-from <D>`.

Packages differ per board only in the firmware, `manifest.json` (chip, board, versions) and `README.txt` (board name and wiring); `siglink-setup.ps1` reads the chip from the manifest. Each zip:

| In the zip | |
|---|---|
| `install.bat` | (1) installs/replaces the plugin: copies `SigLink.dll` to `%LOCALAPPDATA%\SigLink\plugin`, removes the downloaded-file mark (.NET won't load a marked DLL), registers it in `addins.xml` (replaces any existing `SigLink.dll` entry, backup `addins.xml.siglink-backup`); (2) finds the board by VID/PID, flashes the firmware with the bundled `esptool.exe` (S2: switches it to the ROM download mode and follows it to its new COM port, or asks for the 0+RST buttons on a blank board), waits for it, checks HELLO + ADAU1701 (0x34) + EEPROM (0x50). Options: `-PluginOnly`, `-FirmwareOnly`, `-Port COMx`, `-Force` |
| `install.sh` | the same for macOS and Linux under Wine (`bash install.sh`): installs the plugin into the Wine prefix (`--prefix`, default `$WINEPREFIX`, then `~/.wine`), finds the board (VID 303a only), downloads the pinned esptool once (about 13 MB, SHA-256 checked, cached), flashes the firmware, then checks the version and the I2C wiring through `SigLinkCli.exe` under Wine. Options: `--plugin-only`, `--firmware-only`, `--port /dev/...`, `--force`, `--prefix DIR`, `--esptool PATH`, `--uninstall` |
| `uninstall.sh` | removes the plugin under Wine (same as `install.sh --uninstall`; firmware untouched) |
| `README.txt` | what is in the package, and the links to the online guide (English / Vietnamese / Thai) |
| `uninstall.bat` | removes the plugin registration and DLL (firmware untouched) |
| `plugin/`, `firmware/` | `SigLink.dll` (Release x86), merged firmware image for offset 0x0 |
| `tools/siglinkcli/` | `SigLinkCli.exe` for the wiring check run by `install.sh` under Wine |
| `tools/esptool/` | Espressif's standalone esptool (pinned version + SHA-256 in the build script, GPLv2 license and source link included): **no Python or ESP-IDF needed** |
| `manifest.json`, `SHA256SUMS.txt` | chip, board, versions; payload check done by the setup |

The Windows zip carries esptool for Windows only. `install.sh` fetches the esptool for the host from the release assets `esptool-<version>-<platform>` (platform `macos-arm64`, `macos-amd64`, `linux-amd64`, `linux-aarch64`; built by `build_site.py`, version and SHA-256 filled into the script), so these assets must be on the release too.

User prerequisites: SigmaStudio 4.7 installed and started once; the board plugged in and wired. The setup runs on the Windows PowerShell 5.1 that ships with Windows.

Note for development: `install.bat` and `plugin/install.ps1` both own the `SigLink.dll` entry; run `pwsh plugin/install.ps1` to point SigmaStudio back at your build folder.

### The site (`site/`, Astro Starlight)

```
site/src/content/docs/        Vietnamese pages (default, URL /); en/ and th/ hold the translations
site/src/content/i18n/        UI strings per language (Starlight + our own keys)
site/src/components/          landing, download buttons, install console sample...
site/public/                  guide/ screenshots, og/ link-preview images, favicon
site/functions/_middleware.js language redirect (Cloudflare Pages Functions)
```

Pages (same slug in every language): `index` (landing), `start/requirements`, `guide/*` (including
`guide/wine`, macOS and Linux through Wine).
Adding a page: create the MDX file in `site/src/content/docs/` and the same path under `en/` and `th/`
(a missing Thai page falls back to Vietnamese). Sidebar titles come from each language's frontmatter `title`,
so nothing goes into the i18n strings. A `guide/*` page needs one line in the Guide list of
`site/astro.config.mjs`. There is no Wiki group at the moment; for `wiki/*` pages, add one back to the sidebar
(`{ label: 'Wiki', items: [{ autogenerate: { directory: 'wiki' } }] }`). Then run
`npm run check-i18n` (lists pages missing in a language).

```
cd site && npm ci && npm run dev          # local preview (sample release data)
cd site && npm run build:sample && npm test   # build with sample data and run the tests
```

Deploy from `site/` (`npx wrangler pages deploy dist ...` as above): Pages then also deploys
`site/functions/_middleware.js`, the language detection. Vietnamese pages sit at the root, English ones
under `/en/`, Thai ones under `/th/`. A Vietnamese page redirects to the language the browser prefers
most (`Accept-Language`; English if it lists none of the three); the language links (`?lang=vi|en|th`)
store the choice in a `siglink_lang` cookie, which wins over the header. English and Thai pages are only
switched by that cookie. Link-preview bots are never redirected.

Note: `pagefind` is pinned to 1.5.2 through `overrides` in `site/package.json`. Version 1.6.0 crashes
(SIGILL) on CPUs without AVX2, and the build then silently skips the search index.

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
