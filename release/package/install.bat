@echo off
rem SigLink: install/replace the SigmaStudio plugin, then flash the ESP32-C3 bridge.
rem Options: -PluginOnly  -FirmwareOnly  -Port COMx  -Force
setlocal
rem Started from a PowerShell 7 terminal, PSModulePath points at PS7 modules that Windows PowerShell 5.1 cannot load.
set "PSModulePath="
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\siglink-setup.ps1" %*
set RC=%ERRORLEVEL%
echo.
pause
exit /b %RC%
