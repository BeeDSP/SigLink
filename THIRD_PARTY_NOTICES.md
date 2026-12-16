# Third-party software

SigLink's own code is under the PolyForm Noncommercial License 1.0.0 (see `LICENSE.md`).
It uses, or its release packages contain, the following third-party software under its own license.

| Component | Used in | License | Source |
|---|---|---|---|
| ESP-IDF (Espressif IoT Development Framework) | firmware binaries (both boards) | Apache License 2.0 | https://github.com/espressif/esp-idf |
| TinyUSB | ESP32-S2 firmware binary | MIT | https://github.com/hathach/tinyusb |
| esp_tinyusb (Espressif's TinyUSB additions) | ESP32-S2 firmware binary | Apache License 2.0 | https://github.com/espressif/esp-usb |
| GitHub mark icon (Primer Octicons `mark-github-16`) | download site, guide pages (link to the repository) | MIT | https://github.com/primer/octicons |
| esptool (standalone Windows build) | release packages, `tools/esptool/`, bundled unmodified | GNU GPL v2 or later | https://github.com/espressif/esptool |

ESP-IDF, TinyUSB and esp_tinyusb are fetched at build time (ESP-IDF install, ESP component
registry) and are not stored in this repository. esptool is downloaded by `release/build_site.py`
(pinned version, SHA-256 checked) and shipped with its own `LICENSE` and a `SOURCE.txt` pointing at
its source code.

Not included and not redistributed: Analog Devices SigmaStudio and its libraries (`BaseLib.dll`,
`DataLib.dll`, `FixIntLib.dll`, `Northwoods.Go.dll`). The plugin is built against a local
SigmaStudio installation. SigmaStudio, SigmaDSP and ADAU1701 are trademarks of Analog Devices, Inc.;
ESP32 is a trademark of Espressif Systems. SigLink is not affiliated with either company.
