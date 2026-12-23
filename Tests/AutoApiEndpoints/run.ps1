param([switch]$Fabric, [switch]$Bus, [switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
$configuration = 'Debug'
$project = 'gAPI.Test.AutoApiEndpoints'
$server = if ($Bus) { 'ServerWithBus' } else { 'ServerWithoutBus' }
$projects = @($server, 'Client')
if ($Fabric -or $Bus) { $projects += 'Fabric' }
if ($Bus) { $projects += 'Bus' }

if (-not $SkipBuild) {
    foreach ($name in $projects) {
        dotnet build (Join-Path $PSScriptRoot "$name/$project.$name.csproj") --configuration $configuration --nologo
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $name" }
    }
}

$testPorts = @(18081)
if ($Fabric -or $Bus) { $testPorts += @(18084, 32494, 32696) }
if (Get-NetTCPConnection -LocalPort $testPorts -State Listen -ErrorAction SilentlyContinue) {
    throw 'One of the test ports is already in use. Stop that test setup or use the launch profiles manually.'
}
$logs = Join-Path ([System.IO.Path]::GetTempPath()) ("gapi-autoapi-endpoints-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $logs | Out-Null
$processes = [System.Collections.Generic.List[System.Diagnostics.Process]]::new()

function Start-TestHost($name, [string[]]$arguments) {
    $dll = Join-Path $PSScriptRoot "$name/bin/$configuration/net11.0/$project.$name.dll"
    $p = Start-Process dotnet -ArgumentList (@('"' + $dll + '"') + $arguments) -WorkingDirectory (Join-Path $PSScriptRoot $name) -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs "$name.out") -RedirectStandardError (Join-Path $logs "$name.err")
    $processes.Add($p)
    return $p
}

function Wait-Until($condition, [System.Diagnostics.Process]$process) {
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        if ($process.HasExited) { throw "Host exited: $($process.Id). See $logs" }
        if (& $condition) { return }
        Start-Sleep -Milliseconds 250
    } until ([DateTime]::UtcNow -gt $deadline)
    throw "Host did not become ready. See $logs"
}
function Http-Ready($uri) {
    try { return (Invoke-WebRequest -Uri $uri -TimeoutSec 2 -SkipHttpErrorCheck -ErrorAction Stop).StatusCode -in 200,403 } catch { return $false }
}

try {
    if ($Fabric -or $Bus) {
        $fabricProcess = Start-TestHost 'Fabric'
        Wait-Until { Http-Ready 'http://127.0.0.1:18084/health' } $fabricProcess
    }
    if ($Bus) {
        $busProcess = Start-TestHost 'Bus'
        Wait-Until { (Test-Path (Join-Path $logs 'Bus.out')) -and (Select-String -Path (Join-Path $logs 'Bus.out') -SimpleMatch 'BUS SUBSCRIBED' -Quiet) } $busProcess
    }
    $serverArguments = @('--environment', 'Development')
    if ($Fabric) { $serverArguments += @('--ConnectionStrings:FabricConnection', 'Server=localhost;Port=32494;') }
    $serverProcess = Start-TestHost $server $serverArguments
    Wait-Until { (Test-Path (Join-Path $logs "$server.out")) -and (Select-String -Path (Join-Path $logs "$server.out") -SimpleMatch 'SERVER READY' -Quiet) } $serverProcess
    Push-Location (Join-Path $PSScriptRoot 'Client')
    try {
        dotnet (Join-Path $PSScriptRoot "Client/bin/$configuration/net11.0/$project.Client.dll") --RunBusTests $Bus.ToString() --RunWithFabric $Fabric.ToString()
        if ($LASTEXITCODE -ne 0) { throw "Client test failed. See $logs" }
    } finally { Pop-Location }
} finally {
    foreach ($process in $processes) { if (-not $process.HasExited) { Stop-Process -Id $process.Id -ErrorAction SilentlyContinue; $process.WaitForExit(5000) | Out-Null } }
    Write-Output "Host logs: $logs"
}
