# Read local Hardware Agent status. No administrator rights or agent DLL needed.
$ErrorActionPreference = 'Stop'
$pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'HardwareAgent.Status.v1', [System.IO.Pipes.PipeDirection]::In, [System.IO.Pipes.PipeOptions]::Asynchronous, [System.Security.Principal.TokenImpersonationLevel]::Anonymous)
$reader = $null
try {
    $pipe.Connect(2000)
    $reader = New-Object System.IO.StreamReader($pipe, [System.Text.Encoding]::UTF8)
    $pending = $reader.ReadLineAsync()
    if (-not $pending.Wait(2000)) { throw 'Hardware Agent status read timed out.' }
    $json = $pending.GetAwaiter().GetResult()
    if ([string]::IsNullOrWhiteSpace($json)) { throw 'Hardware Agent returned no status.' }
    $json | ConvertFrom-Json
} finally {
    $pipe.Dispose()
    if ($null -ne $reader) { $reader.Dispose() }
}