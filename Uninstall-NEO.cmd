@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0App\Setup-NEO.ps1" -Mode Uninstall
set "NEO_RESULT=%errorlevel%"
pause >nul
exit /b %NEO_RESULT%
