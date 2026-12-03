<#
.SYNOPSIS
    Builds, tests and (optionally) packages AdvancedSID locally.

.DESCRIPTION
    1. Runs the unit tests (unless -SkipTests).
    2. Publishes a single, self-contained EXE to .\publish\AdvancedSID.exe
       (no .NET install needed on the machine that runs it).
    3. With -Package, also creates .\dist\AdvancedSID-<version>-win-x64.zip
       (EXE + README) and a matching .sha256 checksum file.

    Needs the .NET 10 SDK (or newer): https://dotnet.microsoft.com/download/dotnet/10.0
    Build output (publish\, dist\, bin\, obj\) is ignored by Git.

.PARAMETER Configuration
    Build configuration. Default: Release.

.PARAMETER Version
    Version to stamp into the EXE, e.g. 1.2.3. Default: <Version> from
    src\AdvancedSID\AdvancedSID.csproj.

.PARAMETER SkipTests
    Skip the unit tests.

.PARAMETER Package
    Also create the versioned ZIP and checksum in .\dist.

.EXAMPLE
    .\build.ps1
    .\build.ps1 -Package
    .\build.ps1 -Package -Version 1.2.3
#>
param(
    [string]$Configuration = 'Release',
    [string]$Version,
    [switch]$SkipTests,
    [switch]$Package
)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'The .NET SDK is not installed. Get the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0'
    }

    $sdks = @(& dotnet --list-sdks)
    if (-not ($sdks | Where-Object { [int]($_ -split '\.')[0] -ge 10 })) {
        throw "AdvancedSID needs the .NET 10 SDK or newer. Installed SDKs:`n$($sdks -join "`n")`nGet it from https://dotnet.microsoft.com/download/dotnet/10.0"
    }

    $projectFile = 'src\AdvancedSID\AdvancedSID.csproj'
    if (-not $Version) {
        [xml]$proj = Get-Content $projectFile
        $Version = @($proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
    }

    $Version = $Version -replace '^[vV]', ''
    if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
        throw "'$Version' is not a version like 1.2.3."
    }

    Write-Host "AdvancedSID $Version ($Configuration)" -ForegroundColor Cyan

    if (-not $SkipTests) {
        Write-Host "`n== Running tests" -ForegroundColor Cyan
        dotnet test tests\AdvancedSID.Core.Tests -c $Configuration "-p:Version=$Version"
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed (use -SkipTests to build anyway).' }
    }

    Write-Host "`n== Publishing EXE" -ForegroundColor Cyan
    if (Test-Path publish) { Remove-Item publish -Recurse -Force }
    dotnet publish $projectFile -c $Configuration -r win-x64 -o publish "-p:Version=$Version"
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

    $exe = Resolve-Path 'publish\AdvancedSID.exe'
    Write-Host "`nBuilt: $exe" -ForegroundColor Green

    if ($Package) {
        Write-Host "`n== Packaging" -ForegroundColor Cyan
        New-Item -ItemType Directory -Path dist -Force | Out-Null
        $zip = Join-Path (Resolve-Path dist) "AdvancedSID-$Version-win-x64.zip"
        if (Test-Path $zip) { Remove-Item $zip -Force }
        Compress-Archive -Path $exe, 'README.md' -DestinationPath $zip

        $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        Set-Content -Path "$zip.sha256" -Value "$hash  $(Split-Path $zip -Leaf)" -Encoding ascii

        Write-Host "Package:  $zip" -ForegroundColor Green
        Write-Host "SHA256:   $hash" -ForegroundColor Green
    }
}
finally {
    Pop-Location
}
