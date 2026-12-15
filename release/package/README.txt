SigLink {RELEASE} - ESP32-C3 USB bridge for ADI SigmaStudio + ADAU1701
=========================================================================

Contents
  install.bat      1) installs / replaces the SigmaStudio plugin
                   2) flashes the SigLink firmware into the ESP32-C3 and checks the wiring
  index.html       step-by-step guide (open it in a browser): board, wiring, first project
  uninstall.bat    removes the plugin from SigmaStudio (the C3 firmware is left as is)
  plugin\          SigLink.dll {PLUGIN_VERSION}
  firmware\        {FIRMWARE_FILE} (firmware {FIRMWARE_VERSION})
  tools\           setup script + esptool {ESPTOOL_VERSION} (Espressif, GPLv2, see tools\esptool\LICENSE)

Before you start
  - SigmaStudio {SIGMASTUDIO_VERSION} is installed and has been started at least once.
  - The ESP32-C3 is plugged into this PC (USB data cable) and wired to the ADAU1701 board.
  - No Python, ESP-IDF or driver install is needed.

Install  (full illustrated steps: index.html)
  1. Extract the whole zip to a folder (do not run it from inside the zip).
  2. Close SigmaStudio.
  3. Double-click install.bat and follow the messages.
     (If Windows SmartScreen asks: "More info" > "Run anyway".)

Options (run from a command prompt in this folder)
  install.bat -PluginOnly      only (re)install the plugin
  install.bat -FirmwareOnly    only flash the firmware (e.g. another board)
  install.bat -Port COM5       use this COM port instead of auto-detect
  install.bat -Force           re-flash even if the board already runs this firmware

Where things go
  Plugin:    %LOCALAPPDATA%\SigLink\plugin\SigLink.dll
  Registry:  %APPDATA%\Analog Devices\SigmaStudio {SIGMASTUDIO_VERSION}\addins.xml
             (backup of the previous file: addins.xml.siglink-backup)
  Log:       %LOCALAPPDATA%\SigLink\log.txt

Default wiring (ESP32-C3 -> ADAU1701 board)
  GPIO5 -> SDA   GPIO6 -> SCL   GPIO8 -> /RESET   GPIO7 -> EEPROM WP   GND -> GND
