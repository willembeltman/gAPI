[CmdletBinding()]
param(
    [string]$Registry = '',
    [ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9_.-]*$')]
    [string]$Tag = 'local',
    [switch]$Push
)
$ErrorActionPreference = 'Stop'
if ($Push -and [string]::IsNullOrWhiteSpace($Registry)) {
    throw 'Set -Registry explicitly before using -Push.'
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$prefix = if ($Registry) { $Registry.TrimEnd('/') + '/' } else { '' }
$projects = [ordered]@{
    'gapi-api' = 'GapiStarter.Api'
    'gapi-storage' = 'GapiStarter.Storage.Api'
    'gapi-fabric' = 'GapiStarter.Fabric'
    'gapi-weather' = 'GapiStarter.Microservice.Weather'
    'gapi-frontend' = 'GapiStarter.App.Blazor.WebAssembly'
}
foreach ($entry in $projects.GetEnumerator()) {
    $dockerfile = Join-Path (Join-Path $root $entry.Value) 'Dockerfile'
    if (!(Test-Path -LiteralPath $dockerfile)) { continue }
    $image = "$prefix$($entry.Key):$Tag"
    docker build -f $dockerfile -t $image $root
    if ($LASTEXITCODE -ne 0) { throw "Image build failed: $image" }
    if ($Push) {
        docker push $image
        if ($LASTEXITCODE -ne 0) { throw "Image push failed: $image" }
    }
    Write-Host "Image: $image"
}
