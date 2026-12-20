@echo off
rem Double-click to uninstall Mist Site Monitor (keeps settings and the saved API key).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
pause
