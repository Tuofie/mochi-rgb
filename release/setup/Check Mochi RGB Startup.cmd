@echo off
setlocal
title Mochi RGB startup report
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "%~dp0Check Mochi RGB Startup.ps1"
set "mochi_report_exit=%ERRORLEVEL%"
echo(
if "%mochi_report_exit%"=="0" (
    echo Copy the report above to share it.
) else (
    echo The startup report could not run. See the Windows error above.
)
pause
exit /b %mochi_report_exit%
