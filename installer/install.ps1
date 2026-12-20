<#
.SYNOPSIS
    Installs Mist Site Monitor for the current Windows user (no administrator rights needed).

.DESCRIPTION
    - Copies MistSiteMonitor.exe to %LOCALAPPDATA%\Programs\MistSiteMonitor
    - Creates a Desktop shortcut and a Start Menu shortcut
    - Optionally registers the app to start with Windows (-StartWithWindows)
      (this can also be turned on later in the app's Settings)
#>
[CmdletBinding()]
param(
    [switch]$StartWithWindows,
    [switch]$NoLaunch
)

$ErrorActionPreference = "Stop"
$source = Join-Path $PSScriptRoot "MistSiteMonitor.exe"
if (-not (Test-Path $source)) { throw "MistSiteMonitor.exe was not found next to this script." }

$installDir = Join-Path $env:LOCALAPPDATA "Programs\MistSiteMonitor"
$target = Join-Path $installDir "MistSiteMonitor.exe"

# Close a running copy so the file can be replaced (upgrade).
Get-Process -Name "MistSiteMonitor" -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "Closing the running copy of Mist Site Monitor..."
    $_.CloseMainWindow() | Out-Null
    Start-Sleep -Seconds 2
    if (-not $_.HasExited) { $_.Kill() }
}

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item $source $target -Force
foreach ($extra in @("README.md", "MistSiteMonitor-User-Manual.pdf", "uninstall.ps1", "Uninstall.cmd")) {
    $p = Join-Path $PSScriptRoot $extra
    if (Test-Path $p) { Copy-Item $p $installDir -Force }
}

function New-Shortcut([string]$path, [string]$exe) {
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($path)
    $link.TargetPath = $exe
    $link.WorkingDirectory = Split-Path $exe
    $link.IconLocation = "$exe,0"
    $link.Description = "Mist Site Monitor - Mist Technologies"
    $link.Save()
}

$desktop = [Environment]::GetFolderPath("Desktop")
$startMenu = Join-Path ([Environment]::GetFolderPath("Programs")) "Mist Technologies"
New-Item -ItemType Directory -Force -Path $startMenu | Out-Null
New-Shortcut (Join-Path $desktop "Mist Site Monitor.lnk") $target
New-Shortcut (Join-Path $startMenu "Mist Site Monitor.lnk") $target

if ($StartWithWindows) {
    $run = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
    Set-ItemProperty -Path $run -Name "MistSiteMonitor" -Value "`"$target`" --startup"
    Write-Host "Registered to start with Windows."
}

Write-Host ""
Write-Host "Mist Site Monitor installed to $installDir" -ForegroundColor Green
Write-Host "Shortcuts created on the Desktop and in Start > Mist Technologies."

if (-not $NoLaunch) { Start-Process $target }
