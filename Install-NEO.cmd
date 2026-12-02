@echo off
setlocal
powershell.exe -NoLogo -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0App\Setup-NEO.ps1" -Mode Install
set "NEO_RESULT=%errorlevel%"
pause >nul
exit /b %NEO_RESULT%
