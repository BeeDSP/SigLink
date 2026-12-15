# Registers (or removes) SigLink.dll in SigmaStudio 4.7's add-in list:
#   %APPDATA%\Analog Devices\SigmaStudio 4.7\addins.xml  →  <addin name="SigLink.dll" path="<build dir>" Enabled="True" />
# SigmaStudio loads the DLL straight from the build folder, so a rebuild is picked up on the
# next SigmaStudio start (close SigmaStudio before building: it locks the DLL).
#
#   pwsh plugin/install.ps1                 # register bin\x86\Debug
#   pwsh plugin/install.ps1 -Config Release
#   pwsh plugin/install.ps1 -Uninstall
param(
    [string]$Config = 'Debug',
    [switch]$Uninstall,
    [string]$AddinsXml = (Join-Path $env:APPDATA 'Analog Devices\SigmaStudio 4.7\addins.xml')
)
$ErrorActionPreference = 'Stop'

if (Get-Process SStudio -ErrorAction SilentlyContinue) {
    throw 'Close SigmaStudio first (it rewrites addins.xml when it exits).'
}
if (-not (Test-Path $AddinsXml)) { throw "Not found: $AddinsXml (start SigmaStudio 4.7 once first)" }

$dir = Join-Path $PSScriptRoot "SigLink\bin\x86\$Config"
if (-not $Uninstall -and -not (Test-Path (Join-Path $dir 'SigLink.dll'))) {
    throw "Build first: $dir\SigLink.dll not found"
}

[xml]$doc = Get-Content -Raw $AddinsXml
Copy-Item $AddinsXml "$AddinsXml.bak" -Force

foreach ($n in @($doc.addins.addin | Where-Object { $_.name -eq 'SigLink.dll' })) {
    [void]$doc.addins.RemoveChild($n)
}
if (-not $Uninstall) {
    $e = $doc.CreateElement('addin')
    $e.SetAttribute('name', 'SigLink.dll')
    $e.SetAttribute('path', (Resolve-Path $dir).Path)
    $e.SetAttribute('Enabled', 'True')
    [void]$doc.addins.AppendChild($e)
}
$doc.Save($AddinsXml)
if ($Uninstall) { "SigLink removed from $AddinsXml" } else { "SigLink registered: $dir" }
