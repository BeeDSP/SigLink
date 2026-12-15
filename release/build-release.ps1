# Builds the SigLink release zip (dev machine): dist\SigLink-<version>.zip
#   - plugin\SigLink.dll       (Release|x86, needs plugin/Directory.Build.local.props -> SigmaStudioDir)
#   - firmware\*.bin           (ESP-IDF build, bootloader + partition table + app merged at 0x0)
#   - tools\esptool\esptool.exe (Espressif standalone build, pinned + SHA-256 checked; no Python for users)
#   - install.bat / uninstall.bat / tools\siglink-setup.ps1 / README.txt / index.html + guide\ / manifest.json / SHA256SUMS.txt
#
#   pwsh release/build-release.ps1
#   pwsh release/build-release.ps1 -IdfPath D:\ESP-IDF\esp-idf -IdfToolsPath D:\ESP-IDF\tools
#   pwsh release/build-release.ps1 -SkipFirmwareBuild      # reuse fw/build as is
param(
    [string]$IdfPath = 'D:\ESP-IDF\esp-idf',
    [string]$IdfToolsPath = 'D:\ESP-IDF\tools',
    [switch]$SkipFirmwareBuild
)
$ErrorActionPreference = 'Stop'
$Repo = Split-Path -Parent $PSScriptRoot
$Dist = Join-Path $Repo 'dist'
$Cache = Join-Path $PSScriptRoot '.cache'

# Pinned esptool (https://github.com/espressif/esptool/releases/tag/v4.14.0); 4.x = same CLI as ESP-IDF 5.5.
$EsptoolVersion = 'v4.14.0'
$EsptoolZip = "esptool-$EsptoolVersion-windows-amd64.zip"
$EsptoolUrl = "https://github.com/espressif/esptool/releases/download/$EsptoolVersion/$EsptoolZip"
$EsptoolSha256 = 'de9f26e5de5b8e0ed59ce5477d1c1dc2216b4388929aefcfc5f8b127ac38fb22'

$SigmaStudioVersion = '4.7'

function Step($m) { Write-Host "== $m" -ForegroundColor Cyan }

# --- versions ---
$csproj = Get-Content -Raw (Join-Path $Repo 'plugin\SigLink\SigLink.csproj')
if ($csproj -notmatch '<Version>([^<]+)</Version>') { throw 'No <Version> in SigLink.csproj' }
$PluginVersion = $Matches[1]
$mainC = Get-Content -Raw (Join-Path $Repo 'fw\main\main.c')
if ($mainC -notmatch '#define FW_VER_MAJOR (\d+)') { throw 'No FW_VER_MAJOR' }; $fwMaj = $Matches[1]
if ($mainC -notmatch '#define FW_VER_MINOR (\d+)') { throw 'No FW_VER_MINOR' }; $fwMin = $Matches[1]
$FirmwareVersion = "$fwMaj.$fwMin"
$Release = $PluginVersion
$FirmwareFile = "siglink-esp32c3-fw$FirmwareVersion.bin"
Write-Host "SigLink release $Release (plugin $PluginVersion, firmware $FirmwareVersion)" -ForegroundColor White

# --- 1. plugin ---
Step 'plugin (Release|x86)'
dotnet build (Join-Path $Repo 'plugin\SigLink\SigLink.csproj') -c Release -p:Platform=x86 -nologo -v:q
if ($LASTEXITCODE -ne 0) { throw 'plugin build failed' }
$Dll = Join-Path $Repo 'plugin\SigLink\bin\x86\Release\SigLink.dll'

# --- 2. firmware ---
$FwBuild = Join-Path $Repo 'fw\build'
$Merged = Join-Path $FwBuild $FirmwareFile
Step 'firmware (ESP-IDF build + merge_bin)'
$skip = if ($SkipFirmwareBuild) { '$true' } else { '$false' }
# Child shell so export.ps1 doesn't leak the IDF environment into this one.
pwsh -NoProfile -Command @"
`$ErrorActionPreference = 'Stop'
`$env:IDF_PATH = '$IdfPath'; `$env:IDF_TOOLS_PATH = '$IdfToolsPath'
. '$IdfPath\export.ps1' *> `$null
Set-Location '$Repo\fw'
if (-not $skip) { idf.py build | Select-Object -Last 3; if (`$LASTEXITCODE) { exit 1 } }
Set-Location '$FwBuild'
python -m esptool --chip esp32c3 merge_bin -o '$Merged' '@flash_args'
exit `$LASTEXITCODE
"@
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $Merged)) { throw 'firmware build/merge failed' }

# --- 3. esptool (pinned, verified) ---
Step "esptool $EsptoolVersion"
New-Item -ItemType Directory -Force $Cache | Out-Null
$zip = Join-Path $Cache $EsptoolZip
if (-not (Test-Path $zip)) {
    Write-Host "   downloading $EsptoolUrl"
    Invoke-WebRequest -Uri $EsptoolUrl -OutFile $zip
}
$h = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLower()
if ($h -ne $EsptoolSha256) { Remove-Item $zip; throw "esptool zip SHA-256 mismatch ($h)" }
$etDir = Join-Path $Cache "esptool-$EsptoolVersion"
if (-not (Test-Path (Join-Path $etDir 'esptool-windows-amd64\esptool.exe'))) {
    Expand-Archive -Force $zip $etDir
}

# --- 4. stage ---
$Stage = Join-Path $Dist "SigLink-$Release"
Step "stage $Stage"
if (Test-Path $Stage) { Remove-Item -Recurse -Force $Stage }
Copy-Item -Recurse (Join-Path $PSScriptRoot 'package') $Stage
New-Item -ItemType Directory -Force "$Stage\plugin", "$Stage\firmware", "$Stage\tools\esptool" | Out-Null
Copy-Item $Dll "$Stage\plugin\"
Copy-Item $Merged "$Stage\firmware\"
foreach ($f in 'esptool.exe', 'LICENSE', 'README.md') {
    Copy-Item (Join-Path $etDir "esptool-windows-amd64\$f") "$Stage\tools\esptool\"
}
$Ascii = [Text.Encoding]::ASCII
$source = @"
esptool $EsptoolVersion, unmodified standalone build by Espressif Systems, GPLv2 (see LICENSE).
Source: https://github.com/espressif/esptool/tree/$EsptoolVersion
Binary: $EsptoolUrl
"@
[IO.File]::WriteAllText("$Stage\tools\esptool\SOURCE.txt", ($source -replace "`r?`n", "`r`n"), $Ascii)

[ordered]@{
    release            = $Release
    pluginVersion      = $PluginVersion
    firmwareVersion    = $FirmwareVersion
    firmwareFile       = $FirmwareFile
    esptoolVersion     = $EsptoolVersion
    sigmaStudioVersion = $SigmaStudioVersion
    built              = (Get-Date).ToString('yyyy-MM-dd HH:mm')
} | ConvertTo-Json | ForEach-Object { [IO.File]::WriteAllText("$Stage\manifest.json", $_, $Ascii) }

function Fill([string]$text) {
    $text.Replace('{RELEASE}', $Release).Replace('{PLUGIN_VERSION}', $PluginVersion).
        Replace('{FIRMWARE_VERSION}', $FirmwareVersion).Replace('{FIRMWARE_FILE}', $FirmwareFile).
        Replace('{ESPTOOL_VERSION}', $EsptoolVersion).Replace('{SIGMASTUDIO_VERSION}', $SigmaStudioVersion)
}
# Windows line endings for Notepad users
$readme = Fill ([IO.File]::ReadAllText("$Stage\README.txt"))
[IO.File]::WriteAllText("$Stage\README.txt", ($readme -replace "`r?`n", "`r`n"), $Ascii)
# User guide (Vietnamese text: UTF-8 without BOM, the page declares charset=utf-8)
$guide = "$Stage\index.html"
$html = Fill ([IO.File]::ReadAllText($guide, [Text.Encoding]::UTF8))
if ($html -match '\{[A-Z_]+\}') { throw "guide: unfilled placeholder $($Matches[0])" }
[IO.File]::WriteAllText($guide, $html, (New-Object Text.UTF8Encoding $false))

$sums = Get-ChildItem -Recurse -File $Stage |
    Where-Object { $_.Name -ne 'SHA256SUMS.txt' } |
    ForEach-Object {
        $rel = $_.FullName.Substring($Stage.Length + 1)
        '{0} *{1}' -f (Get-FileHash -Algorithm SHA256 $_.FullName).Hash.ToLower(), $rel
    }
[IO.File]::WriteAllText("$Stage\SHA256SUMS.txt", (($sums -join "`r`n") + "`r`n"), $Ascii)

# --- 5. zip ---
$Zip = Join-Path $Dist "SigLink-$Release.zip"
Step "zip $Zip"
if (Test-Path $Zip) { Remove-Item $Zip }
Compress-Archive -Path $Stage -DestinationPath $Zip
Get-Item $Zip | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
