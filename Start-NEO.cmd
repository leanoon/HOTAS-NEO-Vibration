@echo off
setlocal
cd /d "%~dp0"
if not exist "%~dp0publish-tray-v2\NeoHaptics.exe" (
    echo NeoHaptics.exe was not found. Run Build-NEO.cmd first.
    pause
    exit /b 1
)
start "" "%~dp0publish-tray-v2\NeoHaptics.exe" --tray --config "%~dp0settings.json"
