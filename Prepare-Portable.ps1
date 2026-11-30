param([string]$BuildFolder = "$PSScriptRoot\Agent\bin\x64\Release\net48", [string]$Destination = "$PSScriptRoot\portable")
$ErrorActionPreference = 'Stop'
if (-not (Test-Path "$BuildFolder\HardwareAgent.exe")) { throw 'Build Release | x64 first. HardwareAgent.exe was not found.' }
if (Test-Path $Destination) { throw 'Destination already exists. Choose a new empty destination to avoid mixing versions.' }
New-Item -ItemType Directory -Path $Destination | Out-Null
Copy-Item "$BuildFolder\*" $Destination -Recurse -Force
$smart = @("${env:ProgramFiles}\smartmontools\bin", "${env:ProgramFiles(x86)}\smartmontools\bin") | Where-Object { Test-Path "$_\smartctl.exe" } | Select-Object -First 1
if ($smart) {
    Copy-Item "$smart\smartctl.exe" $Destination -Force
    Get-ChildItem $smart -Filter '*.dll' | Copy-Item -Destination $Destination -Force
    $database = Get-ChildItem (Split-Path $smart) -Filter 'drivedb.h' -Recurse | Select-Object -First 1
    if ($database) { Copy-Item $database.FullName $Destination -Force }
} else { Write-Warning 'smartmontools was not found. Put smartctl.exe next to HardwareAgent.exe or install smartmontools on the target PC.' }
Copy-Item "$PSScriptRoot\DEPENDENCIES.txt" $Destination
Write-Host "Portable folder: $Destination"