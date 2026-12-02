@echo off
setlocal
cd /d "%~dp0"
set "NEO_EXE=%~dp0App\NeoHaptics.exe"
if exist "%NEO_EXE%" (
    powershell.exe -NoLogo -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0App\Setup-NEO.ps1" -Mode Prepare
    if errorlevel 1 (
        pause >nul
        exit /b 1
    )
) else (
    set "NEO_EXE=%~dp0publish-tray-v2\NeoHaptics.exe"
)
if not exist "%NEO_EXE%" (
    echo NeoHaptics.exe was not found. Extract the full ZIP or run Build-NEO.cmd from the source folder.
    pause
    exit /b 1
)
if not exist "%~dp0settings.json" (
    echo settings.json was not found. Copy your previous settings.json here or configure settings.example.json.
    pause
    exit /b 1
)
start "" "%NEO_EXE%" --tray --config "%~dp0settings.json"
