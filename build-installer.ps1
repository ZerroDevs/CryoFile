#Requires -Version 5.1
<#
.SYNOPSIS
    Publishes Full Offline and/or Lite CryoFile builds and packages Inno Setup installers & portable zips.
.DESCRIPTION
    Reads VERSION, runs dotnet publish for Full (self-contained) and/or Lite (framework-dependent)
    into publish\win-x64 and publish\win-x64-lite, compiles Installer\CryoFile.iss,
    and packages release\CryoFile-*.zip with SHA-256 checksums.
#>
[CmdletBinding()]
param(
    [ValidateSet('All', 'Full', 'Lite')]
    [string]$Variant = 'All'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = $PSScriptRoot
$versionFile = Join-Path $repoRoot 'VERSION'
$projectFile = Join-Path $repoRoot 'CryoFile.csproj'
$issPath = Join-Path $repoRoot 'Installer\CryoFile.iss'

Write-Host 'CryoFile release build' -ForegroundColor Cyan

if (-not (Test-Path -LiteralPath $versionFile -PathType Leaf)) {
    throw "VERSION file not found: $versionFile"
}

$Version = (Get-Content -LiteralPath $versionFile -Raw).Trim()
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "VERSION must contain exactly three numeric parts, for example 1.2.0."
}

if (-not (Test-Path -LiteralPath $projectFile -PathType Leaf)) {
    throw "Project file not found: $projectFile"
}
if (-not (Test-Path -LiteralPath $issPath -PathType Leaf)) {
    throw "Inno Setup script not found: $issPath"
}

Write-Host "Version: $Version | Variant: $Variant"

function Find-Iscc {
    $candidates = @()
    $programFilesX86 = ${env:ProgramFiles(x86)}
    if (-not [string]::IsNullOrWhiteSpace($programFilesX86)) {
        $candidates += Join-Path $programFilesX86 'Inno Setup 6\ISCC.exe'
    }
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $candidates += Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return $candidate
        }
    }

    $command = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    return $null
}

$iscc = Find-Iscc
if (-not $iscc) {
    throw 'Inno Setup 6 (ISCC.exe) is not installed. Install Inno Setup 6.3+ and rerun.'
}

Write-Host "Using Inno Setup compiler: $iscc"
$releaseDir = Join-Path $repoRoot 'release'
New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

function Invoke-CryoFilePackage {
    param(
        [string]$BuildVariant,
        [bool]$SelfContained,
        [string]$PublishFolder,
        [string]$SetupBaseName,
        [string]$ZipName
    )

    if (Test-Path -LiteralPath $PublishFolder) {
        Remove-Item -LiteralPath $PublishFolder -Recurse -Force
    }

    Write-Host "Publishing $BuildVariant win-x64 build (self-contained=$($SelfContained.ToString().ToLowerInvariant()))..."
    & dotnet publish $projectFile -c Release -r win-x64 --self-contained ($SelfContained.ToString().ToLowerInvariant()) -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version" -o $PublishFolder
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish ($BuildVariant) failed with exit code $LASTEXITCODE."
    }

    $publishedExe = Join-Path $PublishFolder 'CryoFile.exe'
    if (-not (Test-Path -LiteralPath $publishedExe -PathType Leaf)) {
        throw "Published application not found: $publishedExe"
    }

    Write-Host "Compiling $BuildVariant installer..."
    & $iscc "/DAppVersion=$Version" "/DVariant=$BuildVariant" $issPath
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup compilation ($BuildVariant) failed with exit code $LASTEXITCODE."
    }

    $outputExe = Join-Path $repoRoot "Installer\Output\$SetupBaseName.exe"
    if (-not (Test-Path -LiteralPath $outputExe -PathType Leaf)) {
        throw "Installer was not created: $outputExe"
    }

    $sizeMb = [math]::Round((Get-Item -LiteralPath $outputExe).Length / 1MB, 2)
    Write-Host "Installer created: $outputExe ($sizeMb MB)" -ForegroundColor Green

    $setupHash = (Get-FileHash -LiteralPath $outputExe -Algorithm SHA256).Hash.ToLowerInvariant()
    "$setupHash  $(Split-Path -Leaf $outputExe)" | Set-Content -LiteralPath "$outputExe.sha256" -Encoding ascii

    $portableZip = Join-Path $releaseDir $ZipName
    Write-Host "Creating $BuildVariant portable zip..."
    Compress-Archive -Path (Join-Path $PublishFolder '*') -DestinationPath $portableZip -Force

    $zipHash = (Get-FileHash -LiteralPath $portableZip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$zipHash  $(Split-Path -Leaf $portableZip)" | Set-Content -LiteralPath "$portableZip.sha256" -Encoding ascii

    $zipSizeMb = [math]::Round((Get-Item -LiteralPath $portableZip).Length / 1MB, 2)
    Write-Host "Portable zip created: $portableZip ($zipSizeMb MB)" -ForegroundColor Green
}

if ($Variant -eq 'All' -or $Variant -eq 'Full') {
    Invoke-CryoFilePackage -BuildVariant 'Full' -SelfContained $true -PublishFolder (Join-Path $repoRoot 'publish\win-x64') -SetupBaseName "CryoFile-Setup-$Version" -ZipName "CryoFile-$Version-win-x64.zip"
}

if ($Variant -eq 'All' -or $Variant -eq 'Lite') {
    Invoke-CryoFilePackage -BuildVariant 'Lite' -SelfContained $false -PublishFolder (Join-Path $repoRoot 'publish\win-x64-lite') -SetupBaseName "CryoFile-Lite-Setup-$Version" -ZipName "CryoFile-Lite-$Version-win-x64.zip"
}
