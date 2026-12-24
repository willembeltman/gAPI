# Verifies the actual packed .NET template, not copies of the source projects.
# Default: full AutoAPI/Fabric/WASM and anonymous WSS without any brokers.
# Matrix: build all protocol / bus / backplane combinations sequentially.
[CmdletBinding()]
param([switch]$Matrix, [string]$PackageSource)

$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$repository = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$artifacts = Join-Path $repository 'artifacts'
$work = Join-Path $artifacts ('template-tests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -Force | Out-Null
$hive = Join-Path $work 'hive'
$solution = Join-Path $work 'solution'
# Optionally consume an unpublished, locally packed release without changing the user's NuGet settings.
if ($PackageSource) {
    $source = (Resolve-Path -LiteralPath $PackageSource).Path
    $escaped = [Security.SecurityElement]::Escape($source)
    [IO.File]::WriteAllText((Join-Path $work 'NuGet.Config'),
        "<configuration><packageSources><clear/><add key='release' value='$escaped'/><add key='nuget.org' value='https://api.nuget.org/v3/index.json'/></packageSources></configuration>")
}

function Invoke-Dotnet {
    param([string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed." }
}

function Remove-TestSolution {
    if (Test-Path -LiteralPath $solution) {
        $resolved = (Resolve-Path -LiteralPath $solution).Path
        if ($resolved -ne (Join-Path $work 'solution')) { throw 'Unexpected test directory.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

function Test-Variant {
    param([string]$Label, [string[]]$Options, [bool]$RunTests)
    Remove-TestSolution
    Write-Host "Testing $Label"
    Invoke-Dotnet (@('new', 'gapi', '-n', 'TemplateVerification', '-o', $solution, '--debug:custom-hive', $hive) + $Options)
    $sln = Join-Path $solution 'TemplateVerification.slnx'
    if ($RunTests) {
        # The default and minimal scenarios also exercise the real CRUD generator entry points.
        $backend = Join-Path $solution 'TemplateVerification.Generators.Backend\TemplateVerification.Generators.Backend.csproj'
        Invoke-Dotnet @('run', '--project', $backend)
        $frontend = Join-Path $solution 'TemplateVerification.Generators.Frontend\TemplateVerification.Generators.Frontend.csproj'
        if (Test-Path -LiteralPath $frontend) {
            Invoke-Dotnet @('run', '--project', $frontend)
        }
    }
    Invoke-Dotnet @('build', $sln, '--nologo')
    if ($RunTests) {
        Invoke-Dotnet @('test', (Join-Path $solution 'TemplateVerification.Tests\TemplateVerification.Tests.csproj'), '--no-build', '--nologo')
    }
    Remove-TestSolution
}

try {
    Invoke-Dotnet @('pack', (Join-Path $PSScriptRoot 'gAPI.Templates.csproj'), '-c', 'Release', '-o', $work, '--nologo')
    $packages = @(Get-ChildItem -LiteralPath $work -Filter 'gAPI.Templates.*.nupkg')
    if ($packages.Count -ne 1) { throw 'Expected exactly one template package.' }
    $package = $packages[0]
    Invoke-Dotnet @('new', 'install', $package.FullName, '--debug:custom-hive', $hive)
    Test-Variant 'AutoAPI / default Fabric and WASM' @() $true
    Test-Variant 'AutoWSS / anonymous backend only' @('--protocol','wss','--bus','None','--backplane','None','--wasm','false','--maui','false','--auth','false','--aspire','false') $true
    if ($Matrix) {
        foreach ($protocol in @('api','wss')) {
            foreach ($bus in @('None','Fabric','RabbitMQ','Redis','AzureServiceBus')) {
                foreach ($backplane in @('None','Fabric','RabbitMQ','Redis','AzureServiceBus')) {
                    Test-Variant "$protocol / $bus / $backplane" @('--protocol',$protocol,'--bus',$bus,'--backplane',$backplane,'--wasm','false','--maui','false','--aspire','false') $false
                }
            }
        }
    }
} finally {
    # Never delete arbitrary directories; the only recursive cleanup is our GUID-named work root.
    if (Test-Path -LiteralPath $work) {
        $resolved = (Resolve-Path -LiteralPath $work).Path
        if ($resolved -ne $work -or (Split-Path $resolved -Parent) -ne $artifacts) { throw 'Unexpected work directory.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}