@echo off
setlocal
cd /d "%~dp0"
echo Test: HOTAS NEO only. Two pulses at 25%% and 45%%, then stop.
echo Put a hand on the NEO stick. Close the Thrustmaster test app if it is open.
pause
if exist "%~dp0publish-tray-v2\NeoHaptics.dll" (
    dotnet "%~dp0publish-tray-v2\NeoHaptics.dll" --device-test --config "%~dp0settings.json"
) else (
    echo NeoHaptics.dll was not found. Run Build-NEO.cmd first.
    pause
    exit /b 1
)
echo.
echo Did the stick vibrate twice and stop after each pulse?
pause
