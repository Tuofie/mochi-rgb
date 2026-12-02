@echo off
rem Installs Mochi RGB for this Windows user (one administrator prompt for the startup tasks).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup\install.ps1"
pause
