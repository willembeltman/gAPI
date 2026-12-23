param([ValidateSet('Local/NoBus','Local/Bus','Fabric/NoBus','Fabric/Bus')][string[]]$Scenario = @('Local/NoBus','Local/Bus','Fabric/NoBus','Fabric/Bus'))
$ErrorActionPreference = 'Stop'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DOTNET_ENVIRONMENT = 'Development'
$logs = Join-Path $env:TEMP ('AutoWss-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $logs | Out-Null
function Start-Application([string]$Name,[string[]]$Arguments,[string]$LogPrefix) {
    $dll = Join-Path $PSScriptRoot "gAPI.Test.AutoWss.$Name/bin/Debug/net11.0/gAPI.Test.AutoWss.$Name.dll"
    Start-Process dotnet -ArgumentList (@($dll) + $Arguments) -WorkingDirectory (Split-Path $dll) -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs "$LogPrefix-$Name.out") -RedirectStandardError (Join-Path $logs "$LogPrefix-$Name.err")
}
function Wait-Health([string]$Url,$Process) {
    $deadline=(Get-Date).AddSeconds(30)
    while((Get-Date) -lt $deadline) {
        if($Process.HasExited) { throw "Process $($Process.Id) exited" }
        try { if((Invoke-WebRequest -Uri $Url -TimeoutSec 3 -NoProxy -Headers @{"X-SessionId"="endpoint-readiness"}).StatusCode -eq 200){return} } catch {}
        Start-Sleep -Milliseconds 100
    }
    throw "Readiness timeout: $Url"
}
foreach($item in $Scenario) {
    $withFabric=$item.StartsWith('Fabric/'); $withBus=$item.EndsWith('/Bus'); $prefix=$item.Replace('/','-'); $processes=@()
    try {
        if($withFabric -or $withBus) {
            $fabric=Start-Application 'Fabric' @() $prefix; $processes+=$fabric
            Wait-Health 'http://127.0.0.1:18083/test/health' $fabric
        }
        if($withBus) {
            $bus=Start-Application 'Bus' @() $prefix; $processes+=$bus
            $deadline=(Get-Date).AddSeconds(25)
            while(-not (Select-String -LiteralPath (Join-Path $logs "$prefix-Bus.out") -Pattern 'BUS READY' -Quiet -ErrorAction SilentlyContinue)) {
                if($bus.HasExited -or (Get-Date) -gt $deadline){throw 'Bus registration not ready'}
                Start-Sleep -Milliseconds 100
            }
        }
        $serverName=if($withBus){'ServerWithBus'}else{'Server'}
        $serverArgs=if($withFabric){@('--ConnectionStrings:FabricConnection=Server=localhost;Port=33494;')}else{@()}
        $server=Start-Application $serverName $serverArgs $prefix; $processes+=$server
        Wait-Health 'http://127.0.0.1:18082/test/health' $server
        $client=Start-Application 'Client' @("--ExpectedTopology=$item") $prefix; $processes+=$client
        if(-not $client.WaitForExit(150000)){throw 'Client test exceeded deadline'}
        Get-Content -LiteralPath (Join-Path $logs "$prefix-Client.out") -Tail 10
        if($client.ExitCode -ne 0){Get-Content -LiteralPath (Join-Path $logs "$prefix-Client.err") -Tail 30; throw "$item failed, logs: $logs"}
        Write-Host "Successfully tested $item with independent processes"
    } finally {
        foreach($process in $processes){if(-not $process.HasExited){Stop-Process -Id $process.Id; $process.WaitForExit()}}
    }
}
Write-Host "Logs: $logs"
