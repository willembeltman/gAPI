param([ValidateSet('Fabric','RabbitMQ','AzureServiceBus')][string]$Provider = 'Fabric')
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$logs = Join-Path ([System.IO.Path]::GetTempPath()) ('gapi-autobus-' + $Provider + '-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $logs | Out-Null
$processes = @()
function Build-App([string]$role, [string]$name) {
    $project = Join-Path $root "$Provider/$role/$name.csproj"
    dotnet build $project --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $name" }
}
function Start-App([string]$role, [string]$name) {
    $working = Join-Path $root "$Provider/$role/bin/Debug/net11.0"
    $dll = Join-Path $working "$name.dll"
    $process = Start-Process dotnet -ArgumentList ('"' + $dll + '"') -WorkingDirectory $working -RedirectStandardOutput (Join-Path $logs "$role.out") -RedirectStandardError (Join-Path $logs "$role.err") -PassThru -WindowStyle Hidden
    $script:processes += $process
    return $process
}
try {
    $serverName = "gAPI.Test.AutoBus.$Provider.Server"
    $clientName = "gAPI.Test.AutoBus.$Provider.Client"
    if ($Provider -eq 'Fabric') {
        Build-App Fabric 'gAPI.Test.AutoBus.Fabric.FabricHost'
        $fabric = Start-App Fabric 'gAPI.Test.AutoBus.Fabric.FabricHost'
    }
    Build-App Server $serverName
    Build-App Client $clientName
    $server = Start-App Server $serverName
    $deadline = (Get-Date).AddSeconds(90)
    while (-not (Select-String -Path (Join-Path $logs 'Server.out') -SimpleMatch 'BUS READY' -Quiet -ErrorAction SilentlyContinue) -or -not (Select-String -Path (Join-Path $logs 'Server.out') -SimpleMatch 'METADATA READY' -Quiet -ErrorAction SilentlyContinue)) {
        if ($server.HasExited -or (Get-Date) -ge $deadline) { throw 'Server did not subscribe' }
        Start-Sleep -Milliseconds 250
    }
    $client = Start-App Client $clientName
    if (-not $client.WaitForExit(510000)) { throw 'Client timed out' }
    Get-Content (Join-Path $logs 'Client.out')
    if ($client.ExitCode -ne 0) { throw "Client test failed: $($client.ExitCode)" }
    if (-not (Select-String -Path (Join-Path $logs 'Client.out') -SimpleMatch 'ALL AUTOBUS TESTS PASSED' -Quiet)) { throw 'Client did not report complete test success' }
} catch {
    Get-ChildItem $logs -Filter '*.err' | ForEach-Object { Write-Output $_.Name; Get-Content $_.FullName -Tail 30 }
    Get-ChildItem $logs -Filter '*.out' | ForEach-Object { Write-Output $_.Name; Get-Content $_.FullName -Tail 30 }
    throw
} finally {
    foreach ($process in $processes) { if (-not $process.HasExited) { Stop-Process -Id $process.Id -ErrorAction SilentlyContinue }; $process.Dispose() }
    Write-Output "Test logs: $logs"
}
