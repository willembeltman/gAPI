param(
    [ValidateSet('Fabric','Redis','RabbitMQ','AzureServiceBus')]
    [string[]]$Provider = @('Fabric','Redis','RabbitMQ','AzureServiceBus'),
    [ValidateSet('AutoApi','AutoWss')]
    [string[]]$Protocol = @('AutoApi','AutoWss'),
    [string]$RedisConnection = $env:GAPI_TEST_REDIS,
    [string]$RabbitMQConnection = $env:GAPI_TEST_RABBITMQ,
    [string]$AzureServiceBusConnection = $env:GAPI_TEST_AZURE_SERVICE_BUS,
    [switch]$SkipBuild,
    [switch]$SkipBaseline,
    [switch]$WithFabricAutoBus,
    [switch]$TraceBackplane
)
$ErrorActionPreference = 'Stop'
if ($WithFabricAutoBus -and ($Protocol -contains 'AutoWss' -or $Provider -contains 'Fabric')) {
    throw 'The mixed test uses AutoApi with a non-Fabric backplane, and an independent Fabric AutoBus.'
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$logs = Join-Path ([System.IO.Path]::GetTempPath()) ('gapi-backplane-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $logs | Out-Null
$connections = @{
    Redis = $RedisConnection
    RabbitMQ = $RabbitMQConnection
    AzureServiceBus = $AzureServiceBusConnection
}
foreach ($kind in $Provider) {
    if ($kind -ne 'Fabric' -and [string]::IsNullOrWhiteSpace($connections[$kind])) {
        throw "Provide an isolated broker connection string for $kind. See README.md."
    }
}

# Dynamically select unused loopback ports. If any listener wins a race and consumes
# one of the ports, the corresponding server will fail readiness rather than reusing it.
$ports = [System.Collections.Generic.HashSet[int]]::new()
function Get-TestPort {
    do {
        $listener = [System.Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
        $listener.Start()
        $port = $listener.LocalEndpoint.Port
        $listener.Stop()
    } until ($ports.Add($port))
    return $port
}
function Get-Project([string]$protocolName, [string]$component) {
    $projectName = if ($protocolName -eq 'AutoApi') { 'gAPI.Test.AutoApiEndpoints' } else { 'gAPI.Test.AutoWss' }
    $folder = if ($protocolName -eq 'AutoApi') {
        "Tests\AutoApiEndpoints\$component"
    } else {
        "Tests\AutoWss\$projectName.$component"
    }
    return Join-Path $root "$folder\$projectName.$component.csproj"
}
function Get-Dll([string]$project) {
    $dir = Split-Path $project
    $name = [System.IO.Path]::GetFileNameWithoutExtension($project)
    return Join-Path $dir "bin\Debug\net11.0\$name.dll"
}

if (-not $SkipBuild) {
    foreach ($transport in $Protocol) {
        $components = @($(if ($WithFabricAutoBus) { 'BackplaneServerWithBus' } else { 'BackplaneServer' }), 'BackplaneClient')
        if (-not $SkipBaseline) { $components += 'Client' }
        if ($Provider -contains 'Fabric' -or $WithFabricAutoBus) { $components += 'Fabric' }
        if ($WithFabricAutoBus) { $components += 'Bus' }
        foreach ($component in $components) {
            dotnet build (Get-Project $transport $component) --configuration Debug --nologo
            if ($LASTEXITCODE -ne 0) { throw "Build failed: $transport/$component" }
        }
    }
}

$dbName = 'gapi-bp-db-' + [guid]::NewGuid().ToString('N').Substring(0,12)
$dbPassword = [guid]::NewGuid().ToString('N') + '!Local'
$dbStarted = $false
$processes = [System.Collections.Generic.List[System.Diagnostics.Process]]::new()
function Start-TestHost([string]$dll, [string]$prefix, [hashtable]$settings, [string]$workingDirectory = '') {
    if (-not (Test-Path -LiteralPath $dll)) { throw "Missing built test host: $dll" }
    $environment = @{
        ASPNETCORE_ENVIRONMENT = 'Development'
        DOTNET_ENVIRONMENT = 'Development'
    }
    foreach ($entry in $settings.GetEnumerator()) { $environment[$entry.Key] = $entry.Value }
    if ([string]::IsNullOrEmpty($workingDirectory)) { $workingDirectory = Split-Path $dll }
    $p = Start-Process dotnet -ArgumentList ('"' + $dll + '"') -WorkingDirectory $workingDirectory -Environment $environment -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs "$prefix.out") -RedirectStandardError (Join-Path $logs "$prefix.err")
    $processes.Add($p)
    return $p
}
function Stop-TestHost([System.Diagnostics.Process]$process) {
    if (-not $process.HasExited) { Stop-Process -Id $process.Id -ErrorAction SilentlyContinue; $process.WaitForExit(5000) | Out-Null }
}
function Show-HostLog([string]$prefix) {
    Write-Output "Logs: $prefix"
    Get-Content -LiteralPath (Join-Path $logs "$prefix.out") -Tail 30 -ErrorAction SilentlyContinue
    Get-Content -LiteralPath (Join-Path $logs "$prefix.err") -Tail 30 -ErrorAction SilentlyContinue
}
function Wait-Output([System.Diagnostics.Process]$process, [string]$prefix, [string]$marker, [int]$seconds = 60) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        if (Select-String -LiteralPath (Join-Path $logs "$prefix.out") -SimpleMatch $marker -Quiet -ErrorAction SilentlyContinue) { return }
        if ($process.HasExited) { Show-HostLog $prefix; throw "$prefix exited before $marker (code $($process.ExitCode)). Logs: $logs" }
        Start-Sleep -Milliseconds 100
    } until ([DateTime]::UtcNow -gt $deadline)
    Show-HostLog $prefix
    throw "$prefix timed out waiting for $marker. Logs: $logs"
}
function Assert-Exit([System.Diagnostics.Process]$process, [string]$prefix, [int]$seconds = 180) {
    if (-not $process.WaitForExit($seconds * 1000)) { Show-HostLog $prefix; throw "$prefix timed out. Logs: $logs" }
    Show-HostLog $prefix
    if ($process.ExitCode -ne 0) { throw "$prefix failed ($($process.ExitCode)). Logs: $logs" }
}

try {
    # Never use the user's databases. This exact disposable container and credential are local.
    docker run --detach --rm --name $dbName --env "POSTGRES_PASSWORD=$dbPassword" --publish "127.0.0.1::5432" postgres:18 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not start isolated PostgreSQL test container.' }
    $dbStarted = $true
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        docker exec $dbName pg_isready -h 127.0.0.1 -U postgres 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) { break }
        Start-Sleep -Milliseconds 200
    } until ([DateTime]::UtcNow -gt $deadline)
    if ($LASTEXITCODE -ne 0) { throw 'Test database did not start.' }
    $dbPort = [int]((docker port $dbName 5432/tcp | Select-Object -First 1).Split(':')[-1])
    foreach ($kind in $Provider) {
        foreach ($transport in $Protocol) {
            $scenario = "$kind-$transport" + $(if ($WithFabricAutoBus) { "-WithFabricAutoBus" } else { "" })
            $runId = [guid]::NewGuid().ToString('N')
            $cluster = 'gapi-bp-' + $runId.Substring(0,12)
            $database = 'gapi_bp_' + $runId.Substring(0,20)
            docker exec $dbName createdb -U postgres $database
            if ($LASTEXITCODE -ne 0) { throw 'Could not create fresh test database.' }
            $db = "Host=127.0.0.1;Port=$dbPort;Database=$database;Username=postgres;Password=$dbPassword"
            $portA = Get-TestPort
            $portB = Get-TestPort
            $urlA = "http://127.0.0.1:$portA"
            $urlB = "http://127.0.0.1:$portB"
            $baseSettings = @{
                'Backplane__Provider' = $kind
                'Backplane__Cluster' = $cluster
                'Backplane__Connection' = $connections[$kind]
                'UseMemoryDatabase' = 'false'
                'ConnectionStrings__DefaultConnection' = $db
                'MaxBinaryItemBytes' = '67108864'
                'Logging__LogLevel__Default' = 'Warning'
                'Logging__LogLevel__gAPI' = $(if ($TraceBackplane) { 'Trace' } else { 'Information' })
            }
            if ($kind -eq 'Fabric' -or $WithFabricAutoBus) {
                $portF = Get-TestPort
                $portBus = Get-TestPort
                $portHttp = Get-TestPort
                $fabricPrefix = "$scenario-Fabric"
                $fabricSettings = @{
                    'Urls' = "http://127.0.0.1:$portHttp"
                    'Port' = "$portF"
                    'BusPort' = "$portBus"
                    'FabricListenAddress' = '127.0.0.1'
                    'PersistentBusDatabasePath' = (Join-Path $logs "$scenario-fabric.sqlite")
                }
                $fabric = Start-TestHost (Get-Dll (Get-Project $transport 'Fabric')) $fabricPrefix $fabricSettings $logs
                $deadline = [DateTime]::UtcNow.AddSeconds(30)
                $ready = $false
                do {
                    if ($fabric.HasExited) { throw "$fabricPrefix exited." }
                    try {
                        $route = if ($transport -eq 'AutoApi') { '/health' } else { '/test/health' }
                        $ready = (Invoke-WebRequest -Uri "http://127.0.0.1:$portHttp$route" -TimeoutSec 2 -ErrorAction Stop).StatusCode -eq 200
                    } catch {}
                    if (-not $ready) { Start-Sleep -Milliseconds 150 }
                } until ($ready -or [DateTime]::UtcNow -gt $deadline)
                if (-not $ready) { Show-HostLog $fabricPrefix; throw 'Fabric readiness timed out.' }
                if ($kind -eq 'Fabric') { $baseSettings['ConnectionStrings__FabricConnection'] = "Server=localhost;Port=$portF;" }
                if ($WithFabricAutoBus) {
                    $busConnection = "Server=localhost;Port=$portBus;"
                    $baseSettings['ConnectionStrings__ServiceBusConnection'] = $busConnection
                    $bus = Start-TestHost (Get-Dll (Get-Project $transport 'Bus')) "$scenario-Bus" @{ 'ConnectionStrings__ServiceBusConnection' = $busConnection }
                    Wait-Output $bus "$scenario-Bus" 'BUS SUBSCRIBED'
                }
            }
            $settingsA = $baseSettings.Clone()
            $settingsA['Urls'] = $urlA
            $settingsA['FrontendUrl'] = $urlA
            $settingsB = $baseSettings.Clone()
            $settingsB['Urls'] = $urlB
            $settingsB['FrontendUrl'] = $urlB
            $serverComponent = if ($WithFabricAutoBus) { 'BackplaneServerWithBus' } else { 'BackplaneServer' }
            $serverDll = Get-Dll (Get-Project $transport $serverComponent)
            $serverA = Start-TestHost $serverDll "$scenario-A" $settingsA
            Wait-Output $serverA "$scenario-A" 'SERVER READY'
            # Avoid racing authentication schema initialization.
            $serverB = Start-TestHost $serverDll "$scenario-B" $settingsB
            Wait-Output $serverB "$scenario-B" 'SERVER READY'
            $clientDll = Get-Dll (Get-Project $transport 'BackplaneClient')
            if (-not $SkipBaseline) {
                $baselineSettings = @{
                    ApiBackendUrl = $urlA
                    WssBackendUrl = "ws://127.0.0.1:$portA"
                    RunWithFabric = 'true'
                    RunBusTests = $WithFabricAutoBus.ToString()
                    ExpectedTopology = "$kind/NoBus"
                    MaxBinaryItemBytes = '67108864'
                }
                $baseline = Start-TestHost (Get-Dll (Get-Project $transport 'Client')) "$scenario-Baseline" $baselineSettings
                Assert-Exit $baseline "$scenario-Baseline" 240
            }
            $observerSettings = @{
                'ApiBackendUrl' = $urlB
                'WssBackendUrl' = "ws://127.0.0.1:$portB"
                'Probe__ServerA' = $urlA
                'Probe__ServerB' = $urlB
                'Probe__Role' = 'Observer'
                'Probe__RunId' = $runId
                'Logging__LogLevel__Default' = 'Warning'
                'Logging__LogLevel__gAPI' = $(if ($TraceBackplane) { 'Trace' } else { 'Warning' })
            }
            $observer = Start-TestHost $clientDll "$scenario-Observer" $observerSettings
            Wait-Output $observer "$scenario-Observer" 'OBSERVER READY'
            $probeSettings = $observerSettings.Clone()
            $probeSettings['Probe__Role'] = 'Probe'
            $probeSettings['ApiBackendUrl'] = if ($transport -eq 'AutoApi') { $urlA } else { $urlB }
            $probeSettings['WssBackendUrl'] = "ws://127.0.0.1:$portA"
            $probe = Start-TestHost $clientDll "$scenario-Probe" $probeSettings
            Wait-Output $probe "$scenario-Probe" 'RECONNECT REQUESTED' 150
            Stop-TestHost $serverA
            $serverA = Start-TestHost $serverDll "$scenario-A-Restart" $settingsA
            Wait-Output $serverA "$scenario-A-Restart" 'SERVER READY'
            Assert-Exit $probe "$scenario-Probe" 100
            Assert-Exit $observer "$scenario-Observer" 25
            Stop-TestHost $serverA
            Stop-TestHost $serverB
            if ($WithFabricAutoBus) { Stop-TestHost $bus }
            if ($kind -eq 'Fabric' -or $WithFabricAutoBus) { Stop-TestHost $fabric }
            $checks = if ($SkipBaseline) { "cross-backend checks" } else { "complete baseline + cross-backend checks" }
            Write-Output "PASS $scenario (separate real processes, $checks)"
        }
    }
}
finally {
    foreach ($process in $processes) { Stop-TestHost $process }
    if ($dbStarted) { docker stop $dbName | Out-Null }
    Write-Output "Host logs: $logs"
}
