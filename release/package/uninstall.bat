@echo off
rem SigLink: remove the SigmaStudio plugin (the ESP32-C3 firmware is left as is).
setlocal
rem Started from a PowerShell 7 terminal, PSModulePath points at PS7 modules that Windows PowerShell 5.1 cannot load.
set "PSModulePath="
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\siglink-setup.ps1" -Uninstall %*
set RC=%ERRORLEVEL%
echo.
pause
exit /b %RC%
