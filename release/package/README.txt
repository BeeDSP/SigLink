SigLink {RELEASE} - {BOARD} USB bridge for ADI SigmaStudio + ADAU1701
=========================================================================

Contents
  install.bat      1) installs / replaces the SigmaStudio plugin
                   2) flashes the SigLink firmware into the {CHIP} and checks the wiring
  (step-by-step guide with pictures: see "Guide" below, it is online)
  uninstall.bat    removes the plugin from SigmaStudio (the board firmware is left as is)
  plugin\          SigLink.dll {PLUGIN_VERSION}
  firmware\        {FIRMWARE_FILE} (firmware {FIRMWARE_VERSION})
  tools\           setup script + esptool {ESPTOOL_VERSION} (Espressif, GPLv2, see tools\esptool\LICENSE)
  LICENSE.txt      SigLink license: PolyForm Noncommercial 1.0.0 (noncommercial use only)
  THIRD_PARTY_NOTICES.txt   licenses of ESP-IDF, TinyUSB and esptool used in this package

Before you start
  - SigmaStudio {SIGMASTUDIO_VERSION} is installed and has been started at least once.
  - The {BOARD} is plugged into this PC (USB data cable) and wired to the ADAU1701 board.
  - No Python, ESP-IDF or driver install is needed.

Install  (full illustrated steps: https://siglink.pages.dev/en/)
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

Default wiring ({BOARD} -> ADAU1701 board header)
  {WIRING}

Guide (English):    {SITE_URL}/en/
Guide (Vietnamese): {SITE_URL}/
Guide (Thai):       {SITE_URL}/th/
Source code and releases:   https://github.com/BeeDSP/SigLink
