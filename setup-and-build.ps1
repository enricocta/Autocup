<#
.SYNOPSIS
    Automates GitHub open-source repository creation, pushes v1.0.0 to trigger MSIX builds,
    runs core unit tests, and builds & launches Autocup locally on Windows.
#>
[CmdletBinding()]
param(
    [string]$RepoName = "Autocup",
    [switch]$Private,
    [switch]$SkipGitHub,
    [switch]$SkipLaunch
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

Write-Host "=== 1. Checking Prerequisites ===" -ForegroundColor Cyan
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET SDK was not found. Install .NET 11 SDK from https://dotnet.microsoft.com/download"
}

$arch = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "ARM64" } else { "x64" }
$rid = "win-$($arch.ToLower())"

Write-Host "=== 2. Running Core Unit Tests ===" -ForegroundColor Cyan
dotnet test tests/Autocup.Core.Tests/Autocup.Core.Tests.csproj --configuration Release

if (-not $SkipGitHub) {
    Write-Host "=== 3. Integrating with GitHub ===" -ForegroundColor Cyan
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
        throw "Git was not found. Install Git for Windows first."
    }
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        Write-Warning "GitHub CLI (gh) not found. Install via 'winget install GitHub.cli' or push manually."
    } else {
        $authOk = $true
        try { gh auth status 2>$null | Out-Null } catch { $authOk = $false }
        if (-not $authOk) {
            Write-Host "Opening secure GitHub browser login..." -ForegroundColor Yellow
            gh auth login --web --git-protocol https
        }

        if (-not (Test-Path ".git")) {
            git init
            git branch -M main
        }

        git add .
        $hasChanges = git status --porcelain
        if ($hasChanges) {
            git commit -m "Initial open-source release of Autocup"
        }

        $visibility = if ($Private) { "--private" } else { "--public" }
        $hasOrigin = $true
        try { git remote get-url origin 2>$null | Out-Null } catch { $hasOrigin = $false }

        if (-not $hasOrigin) {
            gh repo create $RepoName $visibility --source=. --remote=origin --push
        } else {
            git push -u origin main
        }

        $existingTag = git tag -l "v1.0.0"
        if (-not $existingTag) {
            git tag v1.0.0
            git push origin v1.0.0
            Write-Host "Pushed tag v1.0.0! GitHub Actions is now building signed x64 & ARM64 .msix installers." -ForegroundColor Green
        }
    }
}

Write-Host "=== 4. Building Autocup Locally ($arch) for Immediate Testing ===" -ForegroundColor Cyan
$localOut = Join-Path $PSScriptRoot "artifacts\local-$rid"
dotnet publish src/Autocup.App/Autocup.App.csproj `
    --configuration Release `
    -p:Platform=$arch `
    -p:RuntimeIdentifier=$rid `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    --output $localOut

$exePath = Join-Path $localOut "Autocup.App.exe"
Write-Host "Build succeeded! Output: $exePath" -ForegroundColor Green

if (-not $SkipLaunch -and (Test-Path $exePath)) {
    Write-Host "Launching Autocup..." -ForegroundColor Cyan
    Start-Process -FilePath $exePath
}
