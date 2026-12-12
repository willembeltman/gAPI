<#
.SYNOPSIS
    Bouwt, packt en publiceert gAPI NuGet packages naar nuget.org.

.DESCRIPTION
    Dit script zoekt automatisch alle projecten met een <PackageId>, packt ze in Release-modus
    naar de map ./artifacts en uploadt ze met de NuGet API key naar nuget.org.

.PARAMETER Version
    Optioneel. Als je een versienummer meegeeft (bijv. "0.0.5-beta"), wordt Directory.Build.props
    eerst automatisch bijgewerkt naar deze nieuwe versie.

.PARAMETER ApiKey
    Optioneel. De NuGet API key. Standaard wordt $env:NUGET_API_KEY of de Windows User Environment Variable gebruikt.

.PARAMETER PackOnly
    Alleen inpakken naar ./artifacts, niet uploaden naar nuget.org. Handig voor lokale controle.

.PARAMETER PushOnly
    Niet opnieuw builden/packen, alleen de bestaande packages in ./artifacts uploaden naar nuget.org.

.PARAMETER Filter
    Optioneel. Filtert projecten op naam of wildcard (bijv. "*ServiceBus*", "*Storage*").

.PARAMETER Exclude
    Optioneel. Sluit projecten uit op patroon (bijv. "*CodeGen*").

.PARAMETER ExcludeCodeGen
    Optioneel. Schakelt het packen/pushen van CodeGen projecten (Backend & Frontend) uit.

.EXAMPLE
    .\publish.ps1
    Publiceert alle packages met de huidige versie en opgeslagen API key.

.EXAMPLE
    .\publish.ps1 -Version "0.0.5-beta"
    Verhoogt eerst de versie naar 0.0.5-beta, packt alles en publiceert.

.EXAMPLE
    .\publish.ps1 -PackOnly
    Bouwt en packt alleen, zodat je de gegenereerde .nupkg bestanden in ./artifacts kunt bekijken.

.EXAMPLE
    .\publish.ps1 -ExcludeCodeGen
    Publiceert alle packages, maar slaat CodeGen over.

.EXAMPLE
    .\publish.ps1 -Filter "*ServiceBus*,*Storage*,*EntityFrameworkDisk*"
    Packt en publiceert alleen de geselecteerde packages.
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$Version,

    [Parameter(Position = 1)]
    [string]$ApiKey = $env:NUGET_API_KEY,

    [switch]$PackOnly,
    [switch]$PushOnly,

    [string[]]$Filter,
    [string[]]$Exclude,
    [switch]$ExcludeCodeGen
)

$ErrorActionPreference = "Stop"
$ScriptRoot = $PSScriptRoot
$PropsFile = Join-Path $ScriptRoot "Directory.Build.props"
$ArtifactsDir = Join-Path $ScriptRoot "artifacts"

Write-Host "========================================" -ForegroundColor DarkCyan
Write-Host "       gAPI NuGet Publisher            " -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor DarkCyan

# 1. Versiebeheer
if ($Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+') {
        Write-Error "Ongeldig versienummer '$Version'! Een versienummer moet beginnen met cijfers, bijv. '0.0.5-beta'."
        exit 1
    }

    Write-Host "[1/4] Versie bijwerken naar '$Version' in Directory.Build.props..." -ForegroundColor Yellow
    if (Test-Path $PropsFile) {
        $propsContent = Get-Content $PropsFile -Raw
        $updatedProps = $propsContent -replace "<Version>.*?</Version>", "<Version>$Version</Version>"
        Set-Content -Path $PropsFile -Value $updatedProps -NoNewline
        Write-Host "      Versie succesvol aangepast naar $Version" -ForegroundColor Green
    } else {
        Write-Error "Bestand $PropsFile niet gevonden!"
        exit 1
    }
}

# Huidige versie uitlezen
$currentVersion = "onbekend"
if (Test-Path $PropsFile) {
    if ((Get-Content $PropsFile -Raw) -match "<Version>(.*?)</Version>") {
        $currentVersion = $matches[1]
    }
}
Write-Host "Actieve versie: $currentVersion" -ForegroundColor Magenta

# 2. API Key controleren (als we gaan pushen)
if (-not $PackOnly) {
    if (-not $ApiKey) {
        # Check ook de User environment variable direct (handig als PowerShell tussendoor niet herstart is)
        $ApiKey = [System.Environment]::GetEnvironmentVariable('NUGET_API_KEY', 'User')
    }

    if (-not $ApiKey) {
        Write-Host "Geen API key gevonden in omgevingsvariabelen." -ForegroundColor Yellow
        $secureKey = Read-Host "Voer je NuGet.org API Key in" -AsSecureString
        $BSTR = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($secureKey)
        $ApiKey = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($BSTR)
    }

    if (-not $ApiKey) {
        Write-Error "Geen API key opgegeven! Afgebroken."
        exit 1
    }
}

# 3. Build & Pack
if (-not $PushOnly) {
    Write-Host "`n[2/4] Oude artifacts opruimen..." -ForegroundColor Cyan
    if (Test-Path $ArtifactsDir) {
        Remove-Item "$ArtifactsDir/*" -Recurse -Force -ErrorAction SilentlyContinue
    } else {
        New-Item -ItemType Directory -Path $ArtifactsDir | Out-Null
    }

    Write-Host "`n[3/4] Packages identificeren en inpakken (Release)..." -ForegroundColor Cyan
    $packageProjects = Get-ChildItem -Path $ScriptRoot -Recurse -Filter "*.csproj" | Where-Object {
        (Get-Content $_.FullName -Raw) -match "<PackageId>"
    }

    if ($ExcludeCodeGen) {
        $packageProjects = $packageProjects | Where-Object { $_.BaseName -notlike "*CodeGen*" }
    }
    if ($Exclude) {
        $excludes = $Exclude -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ }
        foreach ($pattern in $excludes) {
            $packageProjects = $packageProjects | Where-Object { $_.BaseName -notlike $pattern }
        }
    }
    if ($Filter) {
        $filters = $Filter -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ }
        $packageProjects = $packageProjects | Where-Object {
            $name = $_.BaseName
            $matched = $false
            foreach ($pattern in $filters) {
                if ($name -like $pattern) { $matched = $true; break }
            }
            $matched
        }
    }

    Write-Host "Gevonden packages ($($packageProjects.Count)):" -ForegroundColor Gray
    foreach ($proj in $packageProjects) {
        Write-Host "  - $($proj.BaseName)" -ForegroundColor Gray
    }
    Write-Host ""

    if ($packageProjects.Count -eq 0) {
        Write-Warning "Geen packages gevonden die aan de filters voldoen!"
        exit 0
    }

    foreach ($proj in $packageProjects) {
        Write-Host "Packen: $($proj.BaseName)..." -ForegroundColor Yellow
        & dotnet pack $proj.FullName -c Release -o $ArtifactsDir
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Packen van $($proj.BaseName) is mislukt! Afgebroken."
            exit $LASTEXITCODE
        }
    }

    $nupkgs = Get-ChildItem -Path $ArtifactsDir -Filter "*.nupkg"
    Write-Host "`nGegenereerde packages ($($nupkgs.Count)):" -ForegroundColor Green
    foreach ($pkg in $nupkgs) {
        Write-Host "  [OK] $($pkg.Name)" -ForegroundColor Green
    }
}

# 4. Pushen naar nuget.org
if ($PackOnly) {
    Write-Host "`n[-PackOnly actief] Packages staan klaar in ./artifacts. Niet gepusht naar NuGet.org." -ForegroundColor Cyan
} else {
    $packagesToPush = Get-ChildItem -Path $ArtifactsDir -Filter "*.nupkg"
    if ($packagesToPush.Count -eq 0) {
        Write-Error "Geen .nupkg bestanden gevonden in $ArtifactsDir om te pushen!"
        exit 1
    }

    Write-Host "`n[4/4] Pushen naar NuGet.org met --skip-duplicate ($($packagesToPush.Count) packages)..." -ForegroundColor Cyan
    $successCount = 0
    foreach ($pkg in $packagesToPush) {
        Write-Host "Pushen: $($pkg.Name)..." -ForegroundColor Yellow
        & dotnet nuget push $pkg.FullName `
            --api-key $ApiKey `
            --source https://api.nuget.org/v3/index.json `
            --skip-duplicate

        if ($LASTEXITCODE -ne 0) {
            Write-Warning "Fout bij pushen van $($pkg.Name)."
        } else {
            $successCount++
        }
    }

    if ($successCount -eq $packagesToPush.Count) {
        Write-Host "`n========================================================" -ForegroundColor Green
        Write-Host " Alle $($packagesToPush.Count) packages zijn succesvol verwerkt door NuGet.org! " -ForegroundColor Green
        Write-Host " Versie: $currentVersion" -ForegroundColor Green
        Write-Host "========================================================" -ForegroundColor Green
    } else {
        Write-Error "Niet alle packages konden worden gepusht ($successCount/$($packagesToPush.Count) geslaagd)."
        exit 1
    }
}
