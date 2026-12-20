<#
.SYNOPSIS
    Removes Mist Site Monitor for the current user.

.DESCRIPTION
    Removes the program files, shortcuts and the "start with Windows" entry.
    Settings and logs are kept unless -RemoveSettings is given.
    The saved API key is kept unless -RemoveApiKey is given.
#>
[CmdletBinding()]
param(
    [switch]$RemoveSettings,
    [switch]$RemoveApiKey
)

$ErrorActionPreference = "Continue"

Get-Process -Name "MistSiteMonitor" -ErrorAction SilentlyContinue | ForEach-Object { $_.Kill() }
Start-Sleep -Seconds 1

$installDir = Join-Path $env:LOCALAPPDATA "Programs\MistSiteMonitor"
Remove-Item (Join-Path ([Environment]::GetFolderPath("Desktop")) "Mist Site Monitor.lnk") -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath("Programs")) "Mist Technologies\Mist Site Monitor.lnk") -ErrorAction SilentlyContinue
Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "MistSiteMonitor" -ErrorAction SilentlyContinue

if ($RemoveSettings) {
    Remove-Item (Join-Path $env:APPDATA "MistTechnologies\MistSiteMonitor") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $env:LOCALAPPDATA "MistTechnologies\MistSiteMonitor") -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Settings and logs removed."
}

if ($RemoveApiKey) {
    cmdkey /delete:"MistTechnologies/MistSiteMonitor/UptimeRobotApiKey" | Out-Null
    Write-Host "Saved API key removed from Windows Credential Manager."
}

# The script may live inside the install folder, so delete that last.
Remove-Item $installDir -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Mist Site Monitor has been uninstalled." -ForegroundColor Green
