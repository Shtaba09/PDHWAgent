$ErrorActionPreference = 'Stop'
Unregister-ScheduledTask -TaskName 'Hardware Agent' -Confirm:$false
Write-Host 'Autostart removed. Configuration and history were preserved.'