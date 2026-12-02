using System.Diagnostics;
using System.Text.Json;

namespace NeoHaptics;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--verify-sdk-file", string kind, string sdkPath])
        {
            try
            {
                return NativeModules.VerifySdkFile(kind, sdkPath) ? 0 : 1;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return 1;
            }
        }

        string path = Path.GetFullPath(Option(args, "--config") ?? Path.Combine(AppContext.BaseDirectory, "settings.json"));
        string logDirectory = Path.Combine(Path.GetDirectoryName(path)!, "logs");
        Directory.CreateDirectory(logDirectory);
        bool monitor = args.Contains("--monitor");
        bool selfTest = args.Contains("--self-test");
        bool deviceTest = args.Contains("--device-test");
        bool deviceProbe = args.Contains("--probe-device");
        bool tray = args.Contains("--tray") || (!monitor && !selfTest && !deviceTest && !deviceProbe && !args.Contains("--console"));
        UiText text = new("system");
        int seconds = int.TryParse(Option(args, "--seconds"), out int duration) && duration > 0 ? duration : 0;
        string logName = selfTest ? "self-test.log" : deviceTest || deviceProbe ? "device-test.log" : monitor ? "telemetry.log" : "neo-haptics.log";
        string logPath = Path.Combine(logDirectory, logName);
        using var file = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        using var writer = new StreamWriter(file) { AutoFlush = true };
        void Log(string message)
        {
            string line = $"{DateTimeOffset.Now:O}  {message}";
            lock (writer)
            {
                writer.WriteLine(line);
            }
            if (!tray)
            {
                Console.WriteLine(line);
            }
        }

        try
        {
            string json = File.ReadAllText(path);
            Settings settings = Settings.Parse(json);
            text = new(settings.UiLanguage);
            if (selfTest)
            {
                SelfTest.Run(settings, json, Log);
                return 0;
            }

            bool ownsDevice = false;
            using var unique = monitor ? null : new Mutex(true, @"Local\HotasNeoHaptics", out ownsDevice);
            if (!monitor && !ownsDevice)
            {
                Log("Another NEO vibration process is already running.");
                if (tray)
                {
                    MessageBox.Show(text.Duplicate, text.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return 1;
            }
            if (tray)
            {
                ApplicationConfiguration.Initialize();
                using var context = new TrayApp(path, settings, json, Log);
                Application.Run(context);
                return 0;
            }
            using var stop = new CancellationTokenSource();
            ConsoleCancelEventHandler cancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                stop.Cancel();
            };
            Console.CancelKeyPress += cancel;
            try
            {
                return deviceTest || deviceProbe
                    ? DeviceDiagnostic(Log, stop.Token, deviceTest, args.Contains("--open"), !args.Contains("--all-features"))
                    : Run(path, settings, json, monitor, seconds, Log, stop.Token);
            }
            finally
            {
                Console.CancelKeyPress -= cancel;
            }
        }
        catch (Exception ex)
        {
            Log(ex.ToString());
            if (tray)
            {
                MessageBox.Show($"{text.StartupError}\n\n{ex.Message}",
                    text.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return 1;
        }
    }

    internal static int Run(string path, Settings settings, string previousJson, bool monitor,
        int seconds, Action<string> log, CancellationToken stop, nint ownerWindow = 0,
        Action<TrayStatus>? reportStatus = null, VibrationPreview? preview = null)
    {
        log(monitor ? "Starting telemetry monitor with no device access." : "Starting HOTAS NEO vibration.");
        SimData.SetLibraryPath(settings.SimConnectDllPath);
        using var sim = new SimData(log);
        using NeoDevice? device = monitor ? null : new(log, ownerWindow);
        var effects = new Effects();
        Stopwatch clock = Stopwatch.StartNew();
        double nextConnect = 0;
        double nextConfig = 0;
        double nextDiagnostic = 0;
        double nextProcessCheck = 0;
        double? missingSince = null;
        bool observedSimulatorProcess = false;
        bool wasActive = false;
        bool sawFlight = false;
        bool readErrorLogged = false;
        int lastRevision = -1;
        TrayStatus? lastStatus = null;
        GearContacts previousTouchdown = GearContacts.None;

        while (!stop.IsCancellationRequested && (seconds <= 0 || clock.Elapsed.TotalSeconds < seconds))
        {
            double now = clock.Elapsed.TotalMilliseconds;
            if (reportStatus is not null && now >= nextProcessCheck)
            {
                nextProcessCheck = now + 1000;
                if (SimulatorProcessIsRunning())
                {
                    observedSimulatorProcess = true;
                    missingSince = null;
                }
                else if (observedSimulatorProcess)
                {
                    missingSince ??= now;
                    if (now - missingSince >= 1500)
                    {
                        log("MSFS process closed. Clearing vibration.");
                        break;
                    }
                }
            }
            if (now >= nextConfig)
            {
                nextConfig = now + 750;
                try
                {
                    string json = File.ReadAllText(path);
                    readErrorLogged = false;
                    if (json != previousJson)
                    {
                        previousJson = json;
                        try
                        {
                            Settings updated = Settings.Parse(json);
                            if (updated.SimConnectDllPath != settings.SimConnectDllPath)
                            {
                                log("Restart the program to apply changes to the SimConnect DLL path.");
                            }
                            settings = updated with { SimConnectDllPath = settings.SimConnectDllPath };
                            log("Reloaded vibration settings.");
                        }
                        catch (Exception ex) when (ex is JsonException or InvalidDataException)
                        {
                            log($"Settings rejected. Keeping the last valid configuration. {ex.Message}");
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (!readErrorLogged)
                    {
                        log($"Could not read settings. Keeping the last valid configuration. {ex.Message}");
                        readErrorLogged = true;
                    }
                }
            }

            if (!sim.IsConnected && now >= nextConnect && preview?.Read(Environment.TickCount64).Enabled != true)
            {
                nextConnect = now + 2000;
                sim.Connect();
            }
            sim.Poll(now);
            if (sim.ConsumeQuit())
            {
                log("MSFS requested shutdown. Clearing vibration.");
                break;
            }

            bool active = sim.TryGetFlight(now, out FlightData flight);
            (bool testing, int testPercent) = preview?.Read(Environment.TickCount64) ?? default;
            bool flightEffects = active && !testing;
            if (active != wasActive)
            {
                log(active ? "Receiving live flight data." : "Live flight data stopped. Flight effects are idle.");
                wasActive = active;
            }
            if (!flightEffects || sim.FlightRevision != lastRevision)
            {
                effects.Reset();
                lastRevision = sim.FlightRevision;
            }
            EffectLevels levels = flightEffects
                ? effects.Evaluate(flight, settings, now, monitor || device?.IsReady == true)
                : default;
            if (levels.TouchdownWheel != previousTouchdown && levels.TouchdownWheel != GearContacts.None)
            {
                log(FormattableString.Invariant($"Touchdown {levels.TouchdownWheel}: {levels.Touchdown:F1}% before global limit."));
            }
            previousTouchdown = levels.TouchdownWheel;
            sawFlight |= active;
            double output = testing ? testPercent : levels.Output;
            if (device is not null)
            {
                if (output == 0)
                {
                    device.SetPercent(0);
                }
                device.Update(now);
                (bool stillTesting, int currentPercent) = preview?.Read(Environment.TickCount64) ?? default;
                output = stillTesting ? currentPercent : testing ? 0 : levels.Output;
                testing = stillTesting;
                device.SetPercent(output);
            }
            if (reportStatus is not null)
            {
                var status = new TrayStatus(sim.IsConnected, active, device?.IsOpen == true, device?.IsReady == true,
                    device?.IsReady == true ? (int)Math.Round(output) : 0, Testing: testing);
                if (status != lastStatus)
                {
                    lastStatus = status;
                    reportStatus(status);
                }
            }
            if (monitor && now >= nextDiagnostic)
            {
                nextDiagnostic = now + 1000;
                log(active ? FormattableString.Invariant(
                    $"IAS {flight.AirspeedKnots:F1} kn, GS {flight.GroundSpeedKnots:F1} kn, ground {flight.OnGround}, wheels {flight.Wheels}, gear {flight.GearExtension:F2}, flaps {flight.FlapExtension:F2}, stall {flight.StallWarning} | gear {levels.Gear:F1}, touchdown {levels.Touchdown:F1}, flaps {levels.Flaps:F1}, roll {levels.Roll:F1}, stall {levels.Stall:F1}, output {levels.Output:F1}%")
                    : $"Waiting for a live flight. {sim.DescribeStatus(now)}");
            }
            stop.WaitHandle.WaitOne(20);
        }

        device?.SetPercent(0);
        log("Stopped.");
        return monitor && !sawFlight ? 2 : 0;
    }

    private static int DeviceDiagnostic(Action<string> log, CancellationToken stop, bool pulse, bool open, bool specificFeatures)
    {
        using var device = new NeoDevice(log, specificFeatures: specificFeatures);
        Stopwatch clock = Stopwatch.StartNew();
        if (!pulse && !open)
        {
            while (clock.Elapsed.TotalSeconds < 15 && !stop.IsCancellationRequested)
            {
                if (device.DetectCompatibleDevice())
                {
                    log("Detected a vibration-capable HOTAS NEO 044F:2800. No vibration command was sent.");
                    return 0;
                }
                stop.WaitHandle.WaitOne(100);
            }
            log("No vibration-capable HOTAS NEO was detected.");
            return 2;
        }
        while (!device.IsReady && clock.Elapsed.TotalSeconds < 15 && !stop.IsCancellationRequested)
        {
            device.Update(clock.Elapsed.TotalMilliseconds);
            stop.WaitHandle.WaitOne(20);
        }
        if (!device.IsReady || stop.IsCancellationRequested)
        {
            log("Could not open the NEO for the vibration test.");
            return 2;
        }

        if (!pulse)
        {
            log("HOTAS NEO opened and ready. No vibration pulse was sent.");
            return 0;
        }

        log("Sending 25% and 45% vibration with a zero-output interval.");
        foreach ((int strength, int milliseconds) in new[] { (25, 450), (45, 600) })
        {
            device.SetPercent(strength);
            bool cancelled = stop.WaitHandle.WaitOne(milliseconds);
            device.SetPercent(0);
            if (cancelled || !device.IsOpen)
            {
                return 2;
            }
            if (stop.WaitHandle.WaitOne(700))
            {
                return 2;
            }
        }
        log("Test commands completed. Vibration and stopping can be checked on the stick.");
        return 0;
    }

    private static string? Option(string[] args, string option)
    {
        int i = Array.IndexOf(args, option);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static bool SimulatorProcessIsRunning()
    {
        Process[] processes = Process.GetProcessesByName("FlightSimulator2024");
        foreach (Process process in processes)
        {
            process.Dispose();
        }
        return processes.Length > 0;
    }
}
