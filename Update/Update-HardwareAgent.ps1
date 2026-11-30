#requires -Version 5.1
[CmdletBinding()]
param([string]$OriginalUserSid = '')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Get-CurrentSid { return [Security.Principal.WindowsIdentity]::GetCurrent().User.Value }
function Test-Administrator {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Quote-Native([string]$Value) {
    if ($Value.Contains('"') -or $Value.Contains("`r") -or $Value.Contains("`n")) { throw 'Invalid command argument.' }
    return '"' + $Value + '"'
}
if (-not $OriginalUserSid) { $OriginalUserSid = Get-CurrentSid }
if (-not (Test-Administrator)) {
    try {
        $arguments = '-NoProfile -ExecutionPolicy Bypass -File ' + (Quote-Native $PSCommandPath) + ' -OriginalUserSid ' + (Quote-Native $OriginalUserSid)
        $child = Start-Process -FilePath "$PSHOME\powershell.exe" -ArgumentList $arguments -Verb RunAs -Wait -PassThru
        exit $child.ExitCode
    } catch { Write-Host ('Update was not started: ' + $_.Exception.Message) -ForegroundColor Red; exit 1 }
}
if ((Get-CurrentSid) -ne $OriginalUserSid) {
    Write-Host 'Confirm UAC using the SAME Windows administrator account. A different account has a different HardwareAgent profile.' -ForegroundColor Red
    exit 1
}

$updateRoot = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd([char[]]'\/')
$destination = [IO.Path]::GetDirectoryName($updateRoot)
$executable = Join-Path $destination 'HardwareAgent.exe'
$payloadExe = Join-Path $updateRoot 'HardwareAgent.exe'
$backup = $null
$lock = $null
$stopped = $false
$copyStarted = $false
$complete = $false
$files = @()

function Assert-NoReparse([string]$Path) {
    if (Test-Path -LiteralPath $Path) {
        $item = Get-Item -LiteralPath $Path -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse points are not supported: $Path" }
    }
}
function Get-TargetProcesses {
    return @(Get-CimInstance Win32_Process -Filter "Name = 'HardwareAgent.exe'" | Where-Object {
        $_.ExecutablePath -and [string]::Equals([IO.Path]::GetFullPath($_.ExecutablePath), $executable, [StringComparison]::OrdinalIgnoreCase)
    })
}
function Start-Target {
    return Start-Process -FilePath $executable -WorkingDirectory $destination -Verb RunAs -PassThru
}
try {
    if ([IO.Path]::GetFileName($updateRoot) -ine 'upd') { throw 'Place this script and new application files in the upd folder directly inside the existing HardwareAgent folder.' }
    Assert-NoReparse $updateRoot
    Assert-NoReparse $destination
    if (-not (Test-Path -LiteralPath $payloadExe -PathType Leaf)) { throw 'upd\HardwareAgent.exe not found. Put the new Portable FILES directly in upd, not inside another Portable folder.' }
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { throw 'The existing HardwareAgent.exe was not found in the parent folder. No processes were stopped.' }
    if (-not (Test-Path -LiteralPath (Join-Path $updateRoot 'Newtonsoft.Json.dll')) -and -not (Test-Path -LiteralPath (Join-Path $destination 'Newtonsoft.Json.dll'))) { throw 'Newtonsoft.Json.dll is missing from both folders.' }
    foreach ($folder in @(Get-ChildItem -LiteralPath $updateRoot -Directory -Force -Recurse)) { Assert-NoReparse $folder.FullName }
    $prefix = $destination.TrimEnd([char[]]'\/') + [IO.Path]::DirectorySeparatorChar
    foreach ($source in @(Get-ChildItem -LiteralPath $updateRoot -File -Force -Recurse)) {
        Assert-NoReparse $source.FullName
        if ($source.Name -in @('default', 'server', 'settings.json', 'settings.json.bak')) { continue }
        $relative = $source.FullName.Substring($updateRoot.Length).TrimStart([char[]]'\/')
        $top = ($relative -split '[\\/]')[0]
        if ($top -in @('x64', 'HWiNFO', 'HWiNFO64')) { continue } # Never replace the user's HWiNFO configuration/license.
        if ($top -in @('upd', '_update-backup', 'HardwareAgent-update.lock')) { throw "Reserved update path: $relative" }
        $target = [IO.Path]::GetFullPath((Join-Path $destination $relative))
        if (-not $target.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Update path leaves the application folder.' }
        $check = $target
        while ($check -and $check.Length -ge $destination.Length) {
            Assert-NoReparse $check
            if ([string]::Equals($check, $destination, [StringComparison]::OrdinalIgnoreCase)) { break }
            $check = [IO.Path]::GetDirectoryName($check)
        }
        if (Test-Path -LiteralPath $target -PathType Container) { throw "A directory conflicts with the update file: $relative" }
        $files += [pscustomobject]@{ Source = $source.FullName; Relative = $relative; Target = $target; Existed = (Test-Path -LiteralPath $target -PathType Leaf) }
    }
    $lockPath = Join-Path $destination 'HardwareAgent-update.lock'
    Assert-NoReparse $lockPath
    Assert-NoReparse (Join-Path $destination '_update-backup')
    $lock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $backup = Join-Path (Join-Path $destination '_update-backup') ((Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Path $backup -Force | Out-Null
    foreach ($file in $files) {
        if ($file.Existed) {
            $saved = Join-Path $backup $file.Relative
            New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($saved)) -Force | Out-Null
            Copy-Item -LiteralPath $file.Target -Destination $saved -Force
        }
    }
    Write-Host 'Closing HardwareAgent from the parent folder. Its active session will end.'
    $targets = @(Get-TargetProcesses)
    if ($targets.Count -gt 0) {
        $stopped = $true
        # Ask the visible window to close. Tray-only/older agents use the path-checked fallback.
        foreach ($target in $targets) {
            $p = Get-Process -Id $target.ProcessId -ErrorAction SilentlyContinue
            if ($p) { $p.CloseMainWindow() | Out-Null; $p.Dispose() }
        }
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do { if (@(Get-TargetProcesses).Count -eq 0) { break }; Start-Sleep -Milliseconds 200 } while ([DateTime]::UtcNow -lt $deadline)
        foreach ($target in @(Get-TargetProcesses)) {
            # Recheck the executable path, so a reused PID or another HardwareAgent copy is not terminated.
            $current = Get-CimInstance Win32_Process -Filter ("ProcessId = " + $target.ProcessId)
            if ($current -and $current.ExecutablePath -and [string]::Equals([IO.Path]::GetFullPath($current.ExecutablePath), $executable, [StringComparison]::OrdinalIgnoreCase)) {
                Stop-Process -Id $target.ProcessId -Force
            }
        }
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        while (@(Get-TargetProcesses).Count -gt 0) {
            if ([DateTime]::UtcNow -gt $deadline) { throw 'The existing HardwareAgent did not exit. Update was cancelled.' }
            Start-Sleep -Milliseconds 200
        }
    }
    $copyStarted = $true
    foreach ($file in $files) {
        New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($file.Target)) -Force | Out-Null
        Copy-Item -LiteralPath $file.Source -Destination $file.Target -Force
    }
    $newProcess = Start-Target
    Start-Sleep -Seconds 2
    if (@(Get-TargetProcesses).Count -eq 0) { throw 'The new HardwareAgent exited immediately. Restoring previous files.' }
    $complete = $true
    Write-Host 'HardwareAgent updated and started as administrator. The server preset was preserved.' -ForegroundColor Green
    Write-Host ('Previous files: ' + $backup)
} catch {
    $message = $_.Exception.Message
    if ($copyStarted -and $backup) {
        try {
            foreach ($target in @(Get-TargetProcesses)) { Stop-Process -Id $target.ProcessId -Force -ErrorAction SilentlyContinue }
            foreach ($file in $files) {
                if ($file.Existed) { Copy-Item -LiteralPath (Join-Path $backup $file.Relative) -Destination $file.Target -Force }
                elseif (Test-Path -LiteralPath $file.Target -PathType Leaf) { Remove-Item -LiteralPath $file.Target -Force }
            }
            Write-Host 'Previous application files restored.' -ForegroundColor Yellow
        } catch { Write-Host ('Rollback needs attention. Backup: ' + $backup + '. ' + $_.Exception.Message) -ForegroundColor Red }
    }
    if ($stopped -and @(Get-TargetProcesses).Count -eq 0) {
        try { $restoredProcess = Start-Target } catch { Write-Host 'Start the previous HardwareAgent manually as administrator.' -ForegroundColor Yellow }
    }
    Write-Host ('Update failed: ' + $message) -ForegroundColor Red
} finally {
    if ($lock) { $lock.Dispose(); Remove-Item -LiteralPath (Join-Path $destination 'HardwareAgent-update.lock') -Force -ErrorAction SilentlyContinue }
}
if ($complete) { exit 0 } else { exit 1 }