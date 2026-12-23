$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$work=Join-Path $root ("artifacts\auth-persistence-test-"+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -Force | Out-Null
try {
    foreach ($protocol in @('Api','Wss')) {
        foreach ($project in @('Server','Client')) {
            $csproj=Join-Path $PSScriptRoot "$project\gAPI.Test.NativeAuthentication.$project.csproj"
            dotnet build $csproj -p:Protocol=$protocol -v quiet
            if ($LASTEXITCODE -ne 0) { throw "$protocol $project build failed" }
        }
        $serverDll=Join-Path $PSScriptRoot 'Server\bin\Debug\net11.0\gAPI.Test.NativeAuthentication.Server.dll'
        $clientDll=Join-Path $PSScriptRoot 'Client\bin\Debug\net11.0\gAPI.Test.NativeAuthentication.Client.dll'
        dotnet $clientDll handler-tests
        if ($LASTEXITCODE -ne 0) { throw 'Handler tests failed' }
        $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $listener.Start()
        $port=$listener.LocalEndpoint.Port
        $listener.Stop()
        $url="http://127.0.0.1:$port"
        $env:ASPNETCORE_ENVIRONMENT='Development'
        $env:DOTNET_ENVIRONMENT='Development'
        $env:ASPNETCORE_URLS=$url
        $env:Urls=$url
        $env:FrontendUrl=$url
        $env:UseMemoryDatabase='true'
        $env:ConnectionStrings__DefaultConnection="NativePersistence-$([guid]::NewGuid())"
        $env:ApiBackendUrl=$url
        $env:WssBackendUrl="ws://127.0.0.1:$port"
        $env:TestStoreDirectory=Join-Path $work $protocol
        New-Item -ItemType Directory -Path $env:TestStoreDirectory | Out-Null
        $stdout=Join-Path $work "$protocol-server.log"
        $stderr=Join-Path $work "$protocol-server.err"
        $server=Start-Process dotnet -ArgumentList @('"' + $serverDll + '"') -WorkingDirectory (Split-Path $serverDll) -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
        try {
            $ready=$false
            for($i=0;$i -lt 60;$i++) {
                if ($server.HasExited) { throw 'Server exited' }
                try { $ready=(Invoke-WebRequest "$url/health" -TimeoutSec 2).StatusCode -eq 200 } catch {}
                if($ready) { break }
                Start-Sleep -Milliseconds 250
            }
            if (!$ready) { throw "$protocol server readiness failed" }
            foreach($phase in @('register','verify','expire-server-token','expired','login','verify','logout','anonymous')) {
                $env:TestPhase=$phase
                dotnet $clientDll
                if ($LASTEXITCODE -ne 0) { throw "$protocol $phase failed" }
            }
            Write-Host "PASS $protocol cross-process auth persistence"
        } catch {
            Write-Host "Server error output:"
            Get-Content $stderr -Tail 15
            throw
        } finally {
            if (!$server.HasExited) { Stop-Process -Id $server.Id -Force }
        }
    }
} finally {
    $resolved=(Resolve-Path -LiteralPath $work).Path
    $prefix=(Join-Path $root 'artifacts\auth-persistence-test-')
    if ($resolved.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}