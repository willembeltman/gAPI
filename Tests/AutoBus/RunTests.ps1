param([ValidateSet('Fabric','RabbitMQ','AzureServiceBus','Redis','MultiProvider')][string]$Provider = 'Fabric',[switch]$NoBuild,[string]$ConnectionString)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$logs = Join-Path ([System.IO.Path]::GetTempPath()) ('gapi-autobus-' + $Provider + '-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $logs | Out-Null
$processes = @()
function Build-App([string]$role, [string]$name) {
    $folder = if ($role -eq 'Fabric') { 'Fabric' } else { $Provider }
    $project = Join-Path $root "$folder/$role/$name.csproj"
    if ($NoBuild) { return }
    dotnet build $project --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $name" }
}
function Start-App([string]$role, [string]$name) {
    $folder = if ($role -eq 'Fabric') { 'Fabric' } else { $Provider }
    $working = Join-Path $root "$folder/$role/bin/Debug/net11.0"
    $dll = Join-Path $working "$name.dll"
    $arguments = @(('"' + $dll + '"'))
    if ($role -ne 'Fabric' -and $ConnectionString) { $arguments += ('"--ConnectionStrings:ServiceBusConnection=' + $ConnectionString + '"') }
    $process = Start-Process dotnet -ArgumentList $arguments -WorkingDirectory $working -RedirectStandardOutput (Join-Path $logs "$role.out") -RedirectStandardError (Join-Path $logs "$role.err") -PassThru -WindowStyle Hidden
    $script:processes += $process
    return $process
}
try {
    $serverName = "gAPI.Test.AutoBus.$Provider.Server"
    $clientName = "gAPI.Test.AutoBus.$Provider.Client"
    if ($Provider -eq 'Fabric' -or $ConnectionString -match '^Server=.*;Port=' -or ($Provider -eq 'MultiProvider' -and (-not $ConnectionString -or $ConnectionString -match '^Provider=Fabric;' -or $ConnectionString -notmatch '^Provider='))) {
        Build-App Fabric 'gAPI.Test.AutoBus.Fabric.FabricHost'
        $fabric = Start-App Fabric 'gAPI.Test.AutoBus.Fabric.FabricHost'
    }
    Build-App Server $serverName
    Build-App Client $clientName
    $server = Start-App Server $serverName
    $deadline = (Get-Date).AddSeconds(90)
    while (-not (Select-String -Path (Join-Path $logs 'Server.out') -SimpleMatch 'BUS READY' -Quiet -ErrorAction SilentlyContinue) -or -not (Select-String -Path (Join-Path $logs 'Server.out') -SimpleMatch 'METADATA READY' -Quiet -ErrorAction SilentlyContinue) -or -not (Select-String -Path (Join-Path $logs 'Server.out') -SimpleMatch 'PERSISTENT READY' -Quiet -ErrorAction SilentlyContinue)) {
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
