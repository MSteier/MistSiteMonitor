<#
.SYNOPSIS
    Builds, tests and packages Mist Site Monitor.

.DESCRIPTION
    1. Runs the automated tests.
    2. Publishes a self-contained Windows x64 build (no separate .NET install needed).
    3. Copies the installer scripts next to the .exe and zips everything into dist\.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$version = "1.0.0"
$publishDir = Join-Path $root "dist\MistSiteMonitor"
$zipPath = Join-Path $root "dist\MistSiteMonitor-$version-win-x64.zip"

Write-Host "== Checking .NET SDK ==" -ForegroundColor Cyan
$sdks = & dotnet --list-sdks
if (-not ($sdks -match "^10\.")) {
    throw ".NET 10 SDK not found. Install it with:  winget install Microsoft.DotNet.SDK.10"
}

if (-not $SkipTests) {
    Write-Host "== Running tests ==" -ForegroundColor Cyan
    & dotnet run --project tests\MistSiteMonitor.Tests -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Tests failed - not packaging." }
}

Write-Host "== Publishing self-contained win-x64 build ==" -ForegroundColor Cyan
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
& dotnet publish src\MistSiteMonitor.App\MistSiteMonitor.App.csproj `
    -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

Write-Host "== Adding installer ==" -ForegroundColor Cyan
Copy-Item installer\install.ps1, installer\uninstall.ps1, installer\Install.cmd, installer\Uninstall.cmd -Destination $publishDir
if (Test-Path docs\MistSiteMonitor-User-Manual.pdf) { Copy-Item docs\MistSiteMonitor-User-Manual.pdf -Destination $publishDir }
Copy-Item README.md -Destination $publishDir

Write-Host "== Zipping ==" -ForegroundColor Cyan
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path "$publishDir\*" -DestinationPath $zipPath

Write-Host ""
Write-Host "Done." -ForegroundColor Green
Write-Host "  App folder : $publishDir"
Write-Host "  Package    : $zipPath"
Write-Host "  Install    : double-click Install.cmd inside the app folder"
