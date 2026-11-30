param([string]$AgentExe, [switch]$Remove)
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run PowerShell as Administrator.' }
if ($Remove) {
    $existing = Get-ScheduledTask -TaskName 'Hardware Agent' -ErrorAction SilentlyContinue
    if ($null -ne $existing) { Unregister-ScheduledTask -TaskName 'Hardware Agent' -Confirm:$false }
    Write-Host 'Hardware Agent autostart removed. No running applications were stopped.'
    exit 0
}
if ([string]::IsNullOrWhiteSpace($AgentExe)) { throw 'Specify -AgentExe with the full HardwareAgent.exe path.' }
$path = (Resolve-Path -LiteralPath $AgentExe).Path
if ([IO.Path]::GetExtension($path) -ne '.exe') { throw 'AgentExe must be an EXE file.' }
$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute $path -WorkingDirectory (Split-Path $path)
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask -TaskName 'Hardware Agent' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Write-Host 'Autostart at logon configured. Monitoring requires this user to be logged in.'