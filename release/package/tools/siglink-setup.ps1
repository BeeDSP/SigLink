# SigLink setup: (1) install/replace the SigmaStudio plugin, (2) flash the ESP32-C3 bridge.
# Started by install.bat / uninstall.bat. Windows PowerShell 5.1 compatible, ASCII only.
#
#   install.bat                    plugin + firmware
#   install.bat -PluginOnly        only the plugin
#   install.bat -FirmwareOnly      only the firmware (e.g. a second board)
#   install.bat -Port COM5         use this port instead of auto-detect
#   install.bat -Force             re-flash even when the bridge already runs this firmware
#   uninstall.bat                  remove the plugin (the C3 firmware is left as is)
param(
    [switch]$PluginOnly,
    [switch]$FirmwareOnly,
    [switch]$Uninstall,
    [switch]$Force,
    [string]$Port,
    [string]$SigmaStudioVersion = '4.7'
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot

# Wrong-folder guards: run from inside the zip (Explorer extracts only the clicked file to a
# temp folder), or the source-repo template (release\package) instead of a built package.
if (-not (Test-Path (Join-Path $Root 'manifest.json'))) {
    Write-Host ''
    if ($Root -match '\\Temp\d*_[^\\]*\.zip') {
        Write-Host 'FAILED: install.bat was started from inside the zip.' -ForegroundColor Red
        Write-Host '   Right-click the zip > "Extract All...", open the extracted SigLink-x.y.z folder,'
        Write-Host '   then double-click install.bat there.'
    } elseif (Test-Path (Join-Path (Split-Path -Parent $Root) 'build-release.ps1')) {
        Write-Host 'FAILED: this is the package TEMPLATE in the source repo (release\package), not a release.' -ForegroundColor Red
        Write-Host '   Build it:  pwsh release\build-release.ps1'
        Write-Host '   then run:  dist\SigLink-<version>\install.bat  (or extract dist\SigLink-<version>.zip)'
    } else {
        Write-Host "FAILED: incomplete SigLink package (manifest.json missing in $Root)." -ForegroundColor Red
        Write-Host '   Extract the whole zip again and run install.bat from the extracted folder.'
    }
    exit 1
}
$Manifest = Get-Content -Raw (Join-Path $Root 'manifest.json') | ConvertFrom-Json
$AddinsDir = Join-Path $env:APPDATA "Analog Devices\SigmaStudio $SigmaStudioVersion"
$AddinsXml = Join-Path $AddinsDir 'addins.xml'
$PluginDir = Join-Path $env:LOCALAPPDATA 'SigLink\plugin'
$DllName = 'SigLink.dll'

function Say([string]$msg, [string]$color = 'Gray') { Write-Host $msg -ForegroundColor $color }
function Step([string]$msg) { Write-Host ''; Write-Host "== $msg" -ForegroundColor Cyan }
function Ok([string]$msg) { Say "   OK   $msg" 'Green' }
function Warn([string]$msg) { Say "   WARN $msg" 'Yellow' }
function Fail([string]$msg) { throw $msg }

function Ask-YesNo([string]$question, [bool]$default = $false) {
    $suffix = if ($default) { '[Y/n]' } else { '[y/N]' }
    $a = Read-Host "   $question $suffix"
    if ([string]::IsNullOrWhiteSpace($a)) { return $default }
    return $a.Trim().ToLower().StartsWith('y')
}

# --- 0. checks ---------------------------------------------------------------

function Test-Payload {
    $sums = Join-Path $Root 'SHA256SUMS.txt'
    foreach ($line in Get-Content $sums) {
        if ($line -notmatch '^([0-9a-f]{64})\s+\*?(.+)$') { continue }
        $file = Join-Path $Root $Matches[2]
        if (-not (Test-Path $file)) { Fail "Missing file: $($Matches[2]). Extract the whole zip again." }
        $h = (Get-FileHash -Algorithm SHA256 $file).Hash.ToLower()
        if ($h -ne $Matches[1]) { Fail "Corrupted file: $($Matches[2]). Download and extract the zip again." }
    }
    Ok 'package files verified'
}

function Wait-SigmaStudioClosed {
    while (Get-Process SStudio -ErrorAction SilentlyContinue) {
        Warn 'SigmaStudio is running. It locks the plugin, holds the COM port and rewrites addins.xml.'
        $a = Read-Host '   Close SigmaStudio, then press Enter (or type Q to quit)'
        if ($a -match '^[qQ]') { Fail 'Cancelled.' }
    }
}

# Files from a downloaded zip carry the "Internet" zone mark; .NET Framework refuses to load
# such a DLL into SigmaStudio, so remove it (also from the bundled tools).
function Clear-InternetMark([string]$path) {
    Get-ChildItem -Recurse -File $path | ForEach-Object {
        try { Unblock-File -Path $_.FullName } catch { }
    }
}

# --- 1. plugin -----------------------------------------------------------------

function Get-AddinsDoc {
    if (-not (Test-Path $AddinsXml)) {
        Fail ("SigmaStudio $SigmaStudioVersion add-in list not found:`n   $AddinsXml`n" +
              "   Is SigmaStudio $SigmaStudioVersion installed? Start it once, close it, then run this again.")
    }
    [xml](Get-Content -Raw $AddinsXml)
}

function Save-AddinsDoc($doc) {
    $bak = "$AddinsXml.siglink-backup"
    Copy-Item $AddinsXml $bak -Force
    $doc.Save($AddinsXml)
}

function Install-Plugin {
    Step "Plugin -> SigmaStudio $SigmaStudioVersion"
    $doc = Get-AddinsDoc
    $existing = @($doc.addins.addin | Where-Object { $_.name -ieq $DllName })

    New-Item -ItemType Directory -Force $PluginDir | Out-Null
    $src = Join-Path $Root "plugin\$DllName"
    $dst = Join-Path $PluginDir $DllName
    try { Copy-Item $src $dst -Force }
    catch { Fail "Cannot write $dst ($($_.Exception.Message)). Is SigmaStudio still running?" }
    Clear-InternetMark $PluginDir
    Ok "copied $DllName $($Manifest.pluginVersion) to $PluginDir"

    if ($existing.Count -gt 0) {
        foreach ($e in $existing) { Say "   previous registration: $($e.path) (Enabled=$($e.Enabled))" }
        $keep = $existing[0]
        $keep.SetAttribute('path', $PluginDir)
        $keep.SetAttribute('Enabled', 'True')
        foreach ($e in $existing | Select-Object -Skip 1) { [void]$doc.addins.RemoveChild($e) }
        Save-AddinsDoc $doc
        Ok 'existing SigLink registration replaced (addins.xml backup: addins.xml.siglink-backup)'
    } else {
        $e = $doc.CreateElement('addin')
        $e.SetAttribute('name', $DllName)
        $e.SetAttribute('path', $PluginDir)
        $e.SetAttribute('Enabled', 'True')
        [void]$doc.addins.AppendChild($e)
        Save-AddinsDoc $doc
        Ok 'registered in addins.xml (backup: addins.xml.siglink-backup)'
    }
}

function Uninstall-Plugin {
    Step "Remove plugin from SigmaStudio $SigmaStudioVersion"
    if (Test-Path $AddinsXml) {
        $doc = Get-AddinsDoc
        $existing = @($doc.addins.addin | Where-Object { $_.name -ieq $DllName })
        if ($existing.Count -gt 0) {
            foreach ($e in $existing) { [void]$doc.addins.RemoveChild($e) }
            Save-AddinsDoc $doc
            Ok "removed $($existing.Count) registration(s) from addins.xml"
        } else { Say '   not registered in addins.xml' }
    }
    if (Test-Path $PluginDir) {
        Remove-Item -Recurse -Force $PluginDir
        Ok "deleted $PluginDir"
    }
    Say '   The ESP32-C3 firmware is left as it is.'
}

# --- 2. firmware ----------------------------------------------------------------

function Get-Crc16([byte[]]$b, [int]$off, [int]$len) {
    $crc = 0xFFFF
    for ($i = $off; $i -lt $off + $len; $i++) {
        $crc = $crc -bxor ([int]$b[$i] -shl 8)
        for ($k = 0; $k -lt 8; $k++) {
            if ($crc -band 0x8000) { $crc = (($crc -shl 1) -bxor 0x1021) -band 0xFFFF }
            else { $crc = ($crc -shl 1) -band 0xFFFF }
        }
    }
    return $crc
}

# One SigLink L2 request/response (docs/02). Returns the payload (STATUS first) or $null.
function Invoke-Link([System.IO.Ports.SerialPort]$sp, [byte]$cmd, [byte[]]$payload, [int]$timeoutMs = 400) {
    $seq = Get-Random -Minimum 1 -Maximum 255
    $f = New-Object byte[] (7 + $payload.Length)
    $f[0] = 0xA5; $f[1] = $seq; $f[2] = $cmd
    $f[3] = [byte]($payload.Length -shr 8); $f[4] = [byte]($payload.Length -band 0xFF)
    [Array]::Copy($payload, 0, $f, 5, $payload.Length)
    $crc = Get-Crc16 $f 1 (4 + $payload.Length)
    $f[5 + $payload.Length] = [byte]($crc -shr 8); $f[6 + $payload.Length] = [byte]($crc -band 0xFF)
    $sp.DiscardInBuffer()
    $sp.Write($f, 0, $f.Length)

    $buf = New-Object System.Collections.Generic.List[byte]
    $deadline = [Environment]::TickCount + $timeoutMs
    while ([Environment]::TickCount -lt $deadline) {
        while ($sp.BytesToRead -gt 0) { $buf.Add([byte]$sp.ReadByte()) }
        $a = $buf.ToArray()
        for ($i = 0; $i -le $a.Length - 7; $i++) {
            if ($a[$i] -ne 0xA5 -or $a[$i + 1] -ne $seq -or $a[$i + 2] -ne $cmd) { continue }
            $len = ([int]$a[$i + 3] -shl 8) -bor $a[$i + 4]
            if ($i + 7 + $len -gt $a.Length) { continue }
            $c = Get-Crc16 $a ($i + 1) (4 + $len)
            if ($c -ne ((([int]$a[$i + 5 + $len]) -shl 8) -bor $a[$i + 6 + $len])) { continue }
            $p = New-Object byte[] $len
            [Array]::Copy($a, $i + 5, $p, 0, $len)
            return , $p
        }
        Start-Sleep -Milliseconds 5
    }
    return $null
}

function Open-Bridge([string]$name) {
    $sp = New-Object System.IO.Ports.SerialPort $name, 115200
    $sp.DtrEnable = $false      # keep DTR/RTS low: toggling them resets the C3 (docs/02 sec 1)
    $sp.RtsEnable = $false
    $sp.ReadTimeout = 300
    $sp.Open()
    return $sp
}

# HELLO -> @{ Fw = '1.3'; Caps = 3 } or $null (not a SigLink bridge / no firmware yet)
function Get-BridgeInfo([string]$name) {
    $sp = $null
    try {
        $sp = Open-Bridge $name
        Start-Sleep -Milliseconds 100
        $p = Invoke-Link $sp 0 @()
        if ($null -eq $p -or $p.Length -lt 10 -or $p[0] -ne 0) { return $null }
        if ([Text.Encoding]::ASCII.GetString($p, 1, 4) -ne 'SGLK') { return $null }
        $caps = 0
        if ($p.Length -ge 12) { $caps = ([int]$p[10] -shl 8) -bor $p[11] }
        return @{ Fw = "$($p[6]).$($p[7])"; Caps = $caps }
    } catch {
        return $null
    } finally {
        if ($null -ne $sp -and $sp.IsOpen) { $sp.Close() }
    }
}

function Find-Bridges {
    @(Get-CimInstance Win32_PnPEntity -Filter "PNPDeviceID LIKE 'USB\\VID_303A&PID_1001%'" |
        ForEach-Object { if ($_.Name -match '\((COM\d+)\)') { $Matches[1] } } | Sort-Object -Unique)
}

function Select-Port {
    if ($Port) { return $Port }
    $ports = @(Find-Bridges)          # @(): a single port must stay a 1-element array, not a string
    if ($ports.Count -eq 0) {
        Fail ("No ESP32-C3 found (USB VID 303A / PID 1001).`n" +
              "   - Plug the C3 in with a USB DATA cable (charge-only cables don't work), directly on its USB connector.`n" +
              "   - Check Device Manager > Ports (COM & LPT) for 'USB Serial Device (COMx)'.`n" +
              "   - Then run install.bat again (or install.bat -Port COMx).")
    }
    if ($ports.Count -eq 1) { return $ports[0] }
    Say '   Several ESP32-C3 boards are connected:'
    for ($i = 0; $i -lt $ports.Count; $i++) {
        $info = Get-BridgeInfo $ports[$i]
        $desc = if ($info) { "SigLink fw $($info.Fw)" } else { 'no SigLink firmware' }
        Say ("     [{0}] {1}  ({2})" -f ($i + 1), $ports[$i], $desc)
    }
    $n = Read-Host "   Which one to flash? 1..$($ports.Count)"
    $k = 0
    if (-not [int]::TryParse($n, [ref]$k) -or $k -lt 1 -or $k -gt $ports.Count) { Fail 'Cancelled.' }
    return $ports[$k - 1]
}

function Wait-Bridge([string]$name, [int]$seconds) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) {
        if ([IO.Ports.SerialPort]::GetPortNames() -contains $name) {
            $info = Get-BridgeInfo $name
            if ($info) { return $info }
        }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Test-Wiring([string]$name) {
    $sp = $null
    try {
        $sp = Open-Bridge $name
        # READ dev 0x34 (ADAU1701) core control 0x081C, 2 bytes
        $p = Invoke-Link $sp 2 @(0x34, 0x08, 0x1C, 0x00, 0x02)
        if ($null -ne $p -and $p[0] -eq 0) { Ok 'ADAU1701 answers at I2C 0x34' }
        elseif ($null -ne $p -and $p[0] -eq 0x12) { Warn 'I2C bus stuck low: is the DSP board powered? Are SDA/SCL swapped?' }
        else { Warn 'No ADAU1701 at I2C 0x34: check power, SDA/SCL/GND wiring and pull-ups (see the guide).' }
        # READ dev 0x50 (self-boot EEPROM) subaddress 0, 1 byte
        $p = Invoke-Link $sp 2 @(0x50, 0x00, 0x00, 0x00, 0x01)
        if ($null -ne $p -and $p[0] -eq 0) { Ok 'self-boot EEPROM answers at I2C 0x50' }
        else { Say '   (no EEPROM at 0x50: Write Program / Backup / Restore will not be available)' }
    } catch {
        Warn "wiring check skipped: $($_.Exception.Message)"
    } finally {
        if ($null -ne $sp -and $sp.IsOpen) { $sp.Close() }
    }
}

function Install-Firmware {
    Step "Firmware $($Manifest.firmwareVersion) -> ESP32-C3"
    $name = Select-Port
    Say "   board: $name"
    try { $sp = Open-Bridge $name; $sp.Close() }
    catch [System.UnauthorizedAccessException] {
        Fail "$name is in use by another program (SigmaStudio, a serial monitor, Arduino IDE...). Close it and run again."
    }
    catch { Fail "Cannot open $name`: $($_.Exception.Message)" }

    $info = Get-BridgeInfo $name
    if ($info) {
        Say "   currently running SigLink fw $($info.Fw)"
        if ($info.Fw -eq $Manifest.firmwareVersion -and -not $Force) {
            if (-not (Ask-YesNo "This board already runs fw $($info.Fw). Flash it again anyway?")) {
                Ok 'firmware already up to date'
                Test-Wiring $name
                return
            }
        }
    } else {
        Say '   no SigLink firmware on it yet (or it does not answer)'
    }

    $esptool = Join-Path $Root 'tools\esptool\esptool.exe'
    $bin = Join-Path $Root "firmware\$($Manifest.firmwareFile)"
    Say '   flashing (about 15 s)...'
    & $esptool --chip esp32c3 --port $name --baud 460800 --before default_reset --after hard_reset `
        write_flash 0x0 $bin
    if ($LASTEXITCODE -ne 0) {
        Fail ("esptool failed (exit $LASTEXITCODE).`n" +
              "   - Close every program that may use $name (SigmaStudio, serial monitors, Arduino IDE...).`n" +
              "   - If it still fails: hold the BOOT button, plug the C3 in, release BOOT, run again (download mode).")
    }
    Ok 'flashed'

    Say '   waiting for the bridge to restart...'
    $info = Wait-Bridge $name 15
    if (-not $info) { Fail "The board did not answer after flashing. Unplug/replug it and run install.bat -FirmwareOnly again." }
    Ok ("bridge answers: SigLink fw {0} on {1} (caps 0x{2:X4})" -f $info.Fw, $name, $info.Caps)
    Test-Wiring $name
}

# --- main ------------------------------------------------------------------------

try {
    Write-Host ''
    Write-Host ("SigLink {0}  (plugin {1}, firmware {2})" -f $Manifest.release, $Manifest.pluginVersion, $Manifest.firmwareVersion) -ForegroundColor White
    Test-Payload
    Wait-SigmaStudioClosed
    Clear-InternetMark (Join-Path $Root 'tools')

    if ($Uninstall) {
        Uninstall-Plugin
    } else {
        if (-not $FirmwareOnly) { Install-Plugin }
        if (-not $PluginOnly) { Install-Firmware }
        Write-Host ''
        Say 'Done. Next: open index.html in this folder (step 6 onwards).' 'White'
        Say 'In SigmaStudio: Hardware Configuration > Tree ToolBox > Communication Channels >' 'White'
        Say '"SigLink (ESP32-C3 USB)", then wire it to the ADAU1701 block.' 'White'
    }
    exit 0
} catch {
    Write-Host ''
    Say "FAILED: $($_.Exception.Message)" 'Red'
    exit 1
}
