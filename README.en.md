# HOTAS NEO Vibration for MSFS 2024

[简体中文](README.md)

HOTAS-NEO-Vibration is a Windows tray app that adds five vibration effects to the Thrustmaster T.Flight HOTAS NEO in Microsoft Flight Simulator 2024. It uses the official Thrustmaster PC driver directly, so players can run it without installing ACE COMBAT 8.

## Requirements

- Windows x64 and Microsoft Flight Simulator 2024. The portable package includes the .NET 10 Desktop Runtime.
- A T.Flight HOTAS NEO with its official PC driver. The original NEO has been tested on hardware. The T.Flight HOTAS NEO X is expected to work in NEO mode on PC and still needs a hardware test. [NEO driver](https://support.thrustmaster.com/en/product/t-flight-hotas-neo-en/) · [NEO X driver](https://support.thrustmaster.com/en/product/t-flight-hotas-neo-x-en/)
- 64-bit SimConnect. The bundled variant checks and uses the packaged DLL first, even if you already have the SDK installed. It looks for a compatible local copy if the bundled file is missing or fails verification. [MSFS 2024 SDK download instructions](https://docs.flightsimulator.com/msfs2024/flighting/msfs-2024-sdk-introduction/)

## Extract, try, and install

1. Download the Windows x64 portable ZIP from [GitHub Releases](https://github.com/leanoon/HOTAS-NEO-Vibration/releases/latest) and extract it to a folder of your choice. An ASCII-only path such as `D:\Games\HOTAS-NEO` is recommended.
2. Double-click `Start-NEO.cmd` to try the app immediately. A preset `settings.json` is already in the top-level folder. The launcher checks the driver and looks for SimConnect. If needed, it prompts you to select the DLL.
3. To start the app with the simulator, double-click `Install-NEO.cmd`. It registers this app with MSFS 2024 and takes effect the next time the simulator launches. If setup cannot find the MSFS profile, start and exit the simulator once.
4. Double-click `Uninstall-NEO.cmd` to remove the startup entry. The files and your tuning remain available for manual use. If you move to a new folder, copy your old `settings.json` to its top level and run the installer from the new location.

The executable and DLLs are in the `App` subfolder. Use the tray icon to open settings or choose **Exit and stop vibration**. The app can start before MSFS and wait for flight data. It clears vibration and exits when the simulator closes.

## Preview and tuning

The tray interface can use English, Simplified Chinese, or the system language. Enable **Preview** to try the selected strength in a pulse of about 0.7 seconds. Flight effects are paused and their controls are locked during preview. Turn off Preview or close the settings window to stop the test.

Strength changes are saved automatically to the top-level `settings.json`. You can also edit that file directly. Each effect's sustained strength limit ranges from 0 to 100 percent. Set an effect to zero to turn it off. **Reset defaults** restores the settings below and keeps the language and SimConnect path.

| Effect | Setting | Default limit |
| --- | --- | ---: |
| Gear wind | `gearWind` | 22% |
| Touchdown | `touchdown` | 100% |
| Flap wind | `flapWind` | 18% |
| Ground roll | `groundRoll` | 40% |
| Stall buffet | `stall` | 70% |

The master limit defaults to 100%. Gear and flap wind add together. Touchdown and stall have priority and reduce background vibration while active. The main wheels and center wheel produce separate touchdown pulses, with strength estimated from sink rate and the change in aircraft load factor near contact. Ground roll starts at two knots and reaches full strength at 40 knots by default.

`gearWind.impactPercent` defaults to 80% and sets the peak for gear extension and stowage. On extension, the 100 ms peak drops to 16% by default, then blends into the live gear wind over 500 ms. `gearWind.extensionFallMilliseconds` controls the time from peak to 16%. When the gear is fully stowed, the impact ends immediately after its 100 ms peak. With flap wind alone, reaching 18% or a lower configured limit can trigger a 27% motor-start pulse lasting 200 ms. These brief effects respect the master limit.

## Build from source

Install the .NET 10 SDK for x64. Copy [`settings.example.json`](settings.example.json) to `settings.json`, set the absolute path to your SimConnect DLL, and run [`Build-NEO.cmd`](Build-NEO.cmd). Use `Start-NEO.cmd` to launch or run the software self-test below.

```powershell
dotnet .\publish-tray-v2\NeoHaptics.dll --self-test --config .\settings.json
```

Run [`Build-Package.ps1`](Build-Package.ps1) to produce the standard Windows x64 portable ZIP in `artifacts`. Use `-SimConnectDllPath` with the verified native DLL from the Microsoft SDK to produce a separate `-portable-simconnect.zip` with the [SimConnect third-party notice](SimConnect-NOTICE.txt). The app checks the SHA-256 hashes of both native libraries. Logs are written to `logs` next to the active settings file.

From the source checkout, `Test-NEO.cmd` plays two short test pulses. To capture flight data without accessing the stick, replace `--self-test` in the command above with `--monitor --seconds 30`. The Thrustmaster SDK may trigger a Windows Firewall prompt. You can dismiss it for local use.

Project source is available under the [MIT License](LICENSE). License notices for the bundled .NET runtime are in `App/Third-Party`.
