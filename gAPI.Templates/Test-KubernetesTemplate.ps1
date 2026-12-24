# Validate generated Kubernetes resources locally, without contacting any cluster.
[CmdletBinding()]
param([switch]$Matrix, [string]$PackagePath)
$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$artifacts = Join-Path $repository 'artifacts'
$work = Join-Path $artifacts ('template-kubernetes-tests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -Force | Out-Null
$hive = Join-Path $work 'hive'
$solution = Join-Path $work 'solution'
$source = if ($PackagePath) {
    (Resolve-Path -LiteralPath $PackagePath).Path
} else {
    Join-Path $PSScriptRoot 'content\GapiStarter'
}
function Remove-TestSolution {
    if (Test-Path -LiteralPath $solution) {
        $resolved = (Resolve-Path -LiteralPath $solution).Path
        if ($resolved -ne (Join-Path $work 'solution')) { throw 'Unexpected test directory.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
function Invoke-Dotnet {
    param([string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed." }
}
function Assert-Equal {
    param($Actual, $Expected, [string]$Label)
    if ($Actual -ne $Expected) {
        throw "$Label expected '$Expected', got '$Actual'."
    }
}
function Test-Variant {
    param([string]$Bus, [string]$Backplane, [bool]$Wasm, [string]$DeploymentMode, [string]$Protocol = 'api')
    $Kubernetes = $DeploymentMode -eq 'Kubernetes'
    $Docker = $DeploymentMode -ne 'None'
    Remove-TestSolution
    $hasBus = $Bus -ne 'None'
    $hasFabric = $Bus -eq 'Fabric' -or $Backplane -eq 'Fabric'
    Write-Host "Testing $Protocol / $Bus / $Backplane / WASM=$Wasm / Deployment=$DeploymentMode"
    Invoke-Dotnet @('new','gapi','-n','KubeVerification','-o',$solution,
        '--debug:custom-hive',$hive,'--protocol',$Protocol,'--bus',$Bus,'--backplane',$Backplane,
        '--wasm',"$Wasm".ToLowerInvariant(),'--maui','false','--aspire','false',
        '--deployment',$DeploymentMode,'--no-update-check')
    $deployment = Join-Path $solution 'Kubernetes'
    Assert-Equal (Test-Path -LiteralPath $deployment) $Kubernetes 'Kubernetes folder'
    Assert-Equal (Test-Path -LiteralPath (Join-Path $solution '.dockerignore')) $Docker '.dockerignore'
    $expectedDockerfiles = if (!$Docker) { 0 } else {
        2 + [int]$hasBus + [int]$hasFabric + [int]$Wasm
    }
    $dockerfiles = @(Get-ChildItem -LiteralPath $solution -Filter 'Dockerfile' -Recurse -File)
    Assert-Equal $dockerfiles.Count $expectedDockerfiles 'Dockerfile count'
    Assert-Equal (Test-Path -LiteralPath (Join-Path $solution 'Docker/Build-Images.ps1')) $Docker 'Docker image build script'
    foreach ($dockerfile in $dockerfiles) {
        $text = Get-Content -LiteralPath $dockerfile.FullName -Raw
        if ($text -match 'GapiStarter') { throw 'Dockerfile has unrendered names.' }
        $project = Split-Path $dockerfile.DirectoryName -Leaf
        if (!(Test-Path -LiteralPath (Join-Path $dockerfile.DirectoryName "$project.csproj"))) {
            throw "Dockerfile's host project missing: $project"
        }
    }
    if (!$Kubernetes) { return }
    foreach ($manifest in (Get-ChildItem -LiteralPath $deployment -Filter '*.yaml' -File)) {
        $text = Get-Content -LiteralPath $manifest.FullName -Raw
        if ($text -match '(?m)^\s*#(?:if|elseif|else|endif)\b') { throw "Unrendered template condition in $($manifest.FullName): $text" }
    }
    Assert-Equal (Test-Path -LiteralPath (Join-Path $deployment 'fabric.yaml')) $hasFabric 'Fabric manifest'
    Assert-Equal (Test-Path -LiteralPath (Join-Path $deployment 'weather.yaml')) $hasBus 'Weather manifest'
    Assert-Equal (Test-Path -LiteralPath (Join-Path $deployment 'frontend.yaml')) $Wasm 'Frontend manifest'
    $rendered = (& kubectl kustomize $deployment) -join "`n"
    if ($LASTEXITCODE -ne 0) { throw 'kubectl kustomize failed.' }
    $api = Get-Content -LiteralPath (Join-Path $deployment 'api.yaml') -Raw
    $storage = Get-Content -LiteralPath (Join-Path $deployment 'storage.yaml') -Raw
    $expectedFrontend = if ($Wasm) { 'https://app.gapi.example.test' } else { 'IsApp_SoNoCors' }
    Assert-Equal ($api -match ('name: FrontendUrl\s+value: "' + [regex]::Escape($expectedFrontend) + '"')) $true 'Frontend origin'
    if ($hasBus -and $Bus -ne 'Fabric') {
        Assert-Equal ($api -match ('name: ServiceBusProvider\s+value: ' + $Bus + '\b')) $true 'Selected AutoBus provider'
        Assert-Equal ($storage -match ('name: ServiceBusProvider\s+value: ' + $Bus + '\b')) $true 'Selected storage AutoBus provider'
    }
    if ($Backplane -ne 'None' -and $Backplane -ne 'Fabric') {
        Assert-Equal ($api -match ('name: BackplaneProvider\s+value: ' + $Backplane + '\b')) $true 'Selected backplane provider'
    }
    Assert-Equal ($api -match 'name: ConnectionStrings__ServiceBusConnection\b') $hasBus 'API bus config'
    Assert-Equal ($storage -match 'name: ConnectionStrings__ServiceBusConnection\b') $hasBus 'Storage bus config'
    Assert-Equal ($api -match 'name: ConnectionStrings__BackplaneConnection\b') ($Backplane -ne 'None') 'API backplane config'
    Assert-Equal ($api -match 'key: serviceBusConnection\b') ($hasBus -and $Bus -ne 'Fabric') 'API external bus secret'
    Assert-Equal ($storage -match 'key: serviceBusConnection\b') ($hasBus -and $Bus -ne 'Fabric') 'Storage external bus secret'
    Assert-Equal ($api -match 'key: backplaneConnection\b') ($Backplane -ne 'None' -and $Backplane -ne 'Fabric') 'API external backplane secret'
    Assert-Equal ($api -match 'Provider=Fabric;Server=gapi-fabric;Port=18758;') ($Bus -eq 'Fabric') 'API Fabric bus'
    Assert-Equal ($api -match 'Provider=Fabric;Server=gapi-fabric;Port=18757;') ($Backplane -eq 'Fabric') 'API Fabric backplane'
    Assert-Equal ($rendered -match 'kind: PersistentVolumeClaim') $true 'Persistent data'
    Assert-Equal ($rendered -match 'name: gapi-postgres-data\b') $true 'PostgreSQL PVC'
    Assert-Equal ($rendered -match 'name: gapi-storage-data\b') $true 'Storage PVC'
    Assert-Equal ($rendered -match 'name: gapi-fabric-data\b') $hasFabric 'Fabric PVC'
    Assert-Equal ($rendered -match 'host: app.gapi.example.test') $Wasm 'WASM Ingress'
    Assert-Equal ($rendered -match 'secretName: gapi-ingress-tls') $true 'TLS Secret'
    Assert-Equal ($rendered -match 'key: connectionString') $true 'Database Secret'
}
try {
    Invoke-Dotnet @('new','install',$source,'--debug:custom-hive',$hive)
    Test-Variant 'Fabric' 'Fabric' $true 'None' # Deployment is opt-in.
    Test-Variant 'Fabric' 'Fabric' $true 'Docker'
    Test-Variant 'Fabric' 'Fabric' $true 'Kubernetes'
    Test-Variant 'None' 'None' $false 'Docker' 'wss'
    Test-Variant 'None' 'None' $false 'Kubernetes' 'wss'
    Test-Variant 'RabbitMQ' 'Redis' $true 'Kubernetes'
    Test-Variant 'AzureServiceBus' 'Fabric' $false 'Kubernetes' 'wss'
    if ($Matrix) {
        foreach ($bus in @('None','Fabric','RabbitMQ','Redis','AzureServiceBus')) {
            foreach ($backplane in @('None','Fabric','RabbitMQ','Redis','AzureServiceBus')) {
                Test-Variant $bus $backplane $false 'Kubernetes' 'wss'
            }
        }
    }
    Write-Host 'Kubernetes template rendering and offline Kustomize validation passed.'
} finally {
    # Never delete arbitrary directories; the only recursive cleanup is our GUID-named work root.
    if (Test-Path -LiteralPath $work) {
        $resolved = (Resolve-Path -LiteralPath $work).Path
        if ($resolved -ne $work -or (Split-Path $resolved -Parent) -ne $artifacts) { throw 'Unexpected work directory.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
