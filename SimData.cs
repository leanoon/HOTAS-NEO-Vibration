using System.Runtime.InteropServices;

namespace NeoHaptics;

internal sealed partial class SimData : IDisposable
{
    private const uint LocalConnection = uint.MaxValue;
    private const uint Float64 = 4;
    private const uint SimFrame = 3;
    private const uint UserAircraft = 0;
    private const int ObjectHeaderBytes = 40;

    private enum Message { None = 0, Exception = 1, Open = 2, Quit = 3, Event = 4, Filename = 6, Data = 8, SystemState = 15 }
    private enum Event { Running = 10, Pause = 11, FlightLoaded = 12, AircraftLoaded = 13, Crash = 14 }
    private enum Request : uint { Flight = 1, Angles = 2, Shaker = 3, Running = 4, Load = 5 }

    private static readonly (string Name, string Unit)[] FlightVariables =
    [
        ("AIRSPEED INDICATED", "knots"), ("GROUND VELOCITY", "knots"), ("SIM ON GROUND", "bool"),
        ("GEAR IS ON GROUND:0", "bool"), ("GEAR IS ON GROUND:1", "bool"), ("GEAR IS ON GROUND:2", "bool"),
        ("IS GEAR RETRACTABLE", "bool"), ("GEAR CENTER POSITION", "percent over 100"),
        ("GEAR LEFT POSITION", "percent over 100"), ("GEAR RIGHT POSITION", "percent over 100"),
        ("TRAILING EDGE FLAPS LEFT PERCENT", "percent over 100"),
        ("TRAILING EDGE FLAPS RIGHT PERCENT", "percent over 100"),
        ("VELOCITY WORLD Y", "feet per second"), ("PLANE TOUCHDOWN NORMAL VELOCITY", "feet per second"),
        ("STALL WARNING", "bool"), ("CAMERA STATE", "enum"), ("IS SLEW ACTIVE", "bool")
    ];

    private readonly Action<string> _log;
    private nint _connection;
    private bool _running;
    private bool _paused = true;
    private bool _crashed;
    private bool _validFlight;
    private bool _cameraInFlight;
    private double _cameraState;
    private bool _slew;
    private double _lastFrameMs = double.NegativeInfinity;
    private double _lastAnglesMs = double.NegativeInfinity;
    private double _lastShakerMs = double.NegativeInfinity;
    private double _lastLoadMs = double.NegativeInfinity;
    private FlightData _flight;
    private double _angleOfAttack;
    private double _stallAngle;
    private double _shaker;
    private double _loadFactor;

    public SimData(Action<string> log) => _log = log;

    public bool IsConnected => _connection != 0;
    private bool QuitReceived { get; set; }
    public int FlightRevision { get; private set; }

    public bool ConsumeQuit()
    {
        bool received = QuitReceived;
        QuitReceived = false;
        return received;
    }

    public static void SetLibraryPath(string path)
    {
        nint dll = NativeModules.LoadVerified(path, NativeModules.SimConnectHash);
        NativeLibrary.SetDllImportResolver(typeof(SimData).Assembly, (name, _, _) =>
            name == "SimConnect.dll" ? dll : 0);
    }

    public bool Connect()
    {
        if (Open(out _connection, "HOTAS NEO Vibration", 0, 0, 0, LocalConnection) < 0)
        {
            _connection = 0;
            return false;
        }
        QuitReceived = false;
        _crashed = false;
        _running = false;
        _paused = true;
        ResetFlight();
        try
        {
            Subscribe(Event.Running, "Sim");
            Subscribe(Event.Pause, "Pause_EX1");
            Subscribe(Event.FlightLoaded, "FlightLoaded");
            Subscribe(Event.AircraftLoaded, "AircraftLoaded");
            Subscribe(Event.Crash, "Crashed");
            Check(RequestSystemState(_connection, (uint)Request.Running, "Sim"), "Sim state");
            RequestVariables(Request.Flight, FlightVariables);
            RequestOptional(Request.Angles, [("INCIDENCE ALPHA", "radians"), ("STALL ALPHA", "radians")]);
            RequestOptional(Request.Shaker, [("STALL PROTECTION SYSTEM YOKE SHAKER INTENSITY", "percent over 100")]);
            RequestOptional(Request.Load, [("G FORCE", "gforce")]);
        }
        catch
        {
            Dispose();
            throw;
        }
        return true;
    }

    public void Poll(double nowMs)
    {
        for (int i = 0; IsConnected && i < 128; i++)
        {
            if (GetNextDispatch(_connection, out nint pointer, out uint size) < 0 || size < 12 || pointer == 0)
            {
                break;
            }
            switch ((Message)Marshal.ReadInt32(pointer, 8))
            {
                case Message.None:
                    return;
                case Message.Open:
                    _log("Connected to MSFS via SimConnect.");
                    break;
                case Message.Quit:
                    QuitReceived = true;
                    ResetFlight();
                    Dispose();
                    break;
                case Message.Event when size >= 24:
                    HandleEvent((Event)Marshal.ReadInt32(pointer, 16), Marshal.ReadInt32(pointer, 20));
                    break;
                case Message.Filename when size >= 20:
                    HandleEvent((Event)Marshal.ReadInt32(pointer, 16), 0);
                    break;
                case Message.SystemState when size >= 20 && Marshal.ReadInt32(pointer, 12) == (int)Request.Running:
                    _running = Marshal.ReadInt32(pointer, 16) != 0;
                    break;
                case Message.Data when size >= ObjectHeaderBytes:
                    ReadData(pointer, size, nowMs);
                    break;
                case Message.Exception when size >= 24:
                    _log($"SimConnect exception {Marshal.ReadInt32(pointer, 12)}, packet " +
                         $"{Marshal.ReadInt32(pointer, 16)}, parameter {Marshal.ReadInt32(pointer, 20)}.");
                    break;
            }
        }
    }

    public bool TryGetFlight(double nowMs, out FlightData data)
    {
        data = _flight with
        {
            AngleOfAttack = nowMs - _lastAnglesMs < 500 ? _angleOfAttack : 0,
            StallAngle = nowMs - _lastAnglesMs < 500 ? _stallAngle : 0,
            Shaker = nowMs - _lastShakerMs < 500 ? _shaker : 0,
            LoadFactor = nowMs - _lastLoadMs < 250 ? _loadFactor : double.NaN
        };
        return IsConnected && _running && !_paused && !_crashed && _validFlight && _cameraInFlight
            && !_slew && nowMs - _lastFrameMs < 500;
    }

    public string DescribeStatus(double nowMs) =>
        $"Connected: {IsConnected}, sim running: {_running}, paused: {_paused}, " +
        $"fresh frames: {nowMs - _lastFrameMs < 500}, camera: {_cameraState}, slew: {_slew}.";

    private void HandleEvent(Event meaning, int value)
    {
        switch (meaning)
        {
            case Event.Running:
                _running = value != 0;
                if (!_running)
                {
                    ResetFlight();
                }
                break;
            case Event.Pause:
                _paused = value != 0;
                if (_paused)
                {
                    ResetFlight();
                }
                break;
            case Event.FlightLoaded:
            case Event.AircraftLoaded:
                _crashed = false;
                ResetFlight();
                break;
            case Event.Crash:
                _crashed = true;
                ResetFlight();
                break;
        }
    }

    private unsafe void ReadData(nint pointer, uint size, double nowMs)
    {
        var request = (Request)Marshal.ReadInt32(pointer, 12);
        int count = Marshal.ReadInt32(pointer, 36);
        if (count < 0 || (uint)count > (size - ObjectHeaderBytes) / sizeof(double))
        {
            return;
        }
        var d = new ReadOnlySpan<double>((void*)(pointer + ObjectHeaderBytes), count);
        switch (request)
        {
            case Request.Flight when count == FlightVariables.Length:
                _validFlight = double.IsFinite(d[0]) && double.IsFinite(d[1]) && double.IsFinite(d[2]);
                _cameraState = d[15];
                _cameraInFlight = _cameraState is >= 2 and <= 10 or 16 or 19;
                _slew = On(d[16]);
                // SDK landing-gear indices: 0 center, 1 left, 2 right.
                GearContacts wheels = (On(d[3]) ? GearContacts.Center : GearContacts.None)
                    | (On(d[4]) ? GearContacts.Left : GearContacts.None)
                    | (On(d[5]) ? GearContacts.Right : GearContacts.None);
                _flight = new(d[0], d[1], On(d[2]), wheels, On(d[6]),
                    MaxPosition(d[7], d[8], d[9]), MaxPosition(d[10], d[11]), d[12], d[13],
                    On(d[14]), 0, 0, 0);
                _lastFrameMs = nowMs;
                break;
            case Request.Angles when count == 2:
                _angleOfAttack = d[0];
                _stallAngle = d[1];
                _lastAnglesMs = nowMs;
                break;
            case Request.Shaker when count == 1:
                _shaker = d[0];
                _lastShakerMs = nowMs;
                break;
            case Request.Load when count == 1:
                _loadFactor = d[0];
                _lastLoadMs = nowMs;
                break;
        }
    }

    private static bool On(double value) => double.IsFinite(value) && value != 0;
    private static double Position(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    private static double MaxPosition(double a, double b, double c = 0) =>
        Math.Max(Position(a), Math.Max(Position(b), Position(c)));

    private void ResetFlight()
    {
        FlightRevision++;
        _validFlight = false;
        _lastFrameMs = double.NegativeInfinity;
        _lastAnglesMs = double.NegativeInfinity;
        _lastShakerMs = double.NegativeInfinity;
        _lastLoadMs = double.NegativeInfinity;
    }

    private void Subscribe(Event meaning, string name) =>
        Check(SubscribeToSystemEvent(_connection, (uint)meaning, name), name);

    private void RequestVariables(Request request, (string Name, string Unit)[] variables)
    {
        foreach ((string name, string unit) in variables)
        {
            Check(AddToDataDefinition(_connection, (uint)request, name, unit, Float64, 0, uint.MaxValue), name);
        }
        Check(RequestDataOnSimObject(_connection, (uint)request, (uint)request, UserAircraft, SimFrame, 0, 0, 0, 0),
            request.ToString());
    }

    private void RequestOptional(Request request, (string Name, string Unit)[] variables)
    {
        try
        {
            RequestVariables(request, variables);
        }
        catch (IOException ex)
        {
            _log($"Optional {request} data is unavailable. {ex.Message}");
        }
    }

    private static void Check(int result, string operation)
    {
        if (result < 0)
        {
            throw new IOException($"SimConnect {operation} returned 0x{result:X8}.");
        }
    }

    public void Dispose()
    {
        if (IsConnected)
        {
            Close(_connection);
            _connection = 0;
        }
    }

    [LibraryImport("SimConnect.dll", EntryPoint = "SimConnect_Open", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(out nint connection, string name, nint hwnd, uint eventNumber, nint eventHandle, uint config);
    [LibraryImport("SimConnect.dll", EntryPoint = "SimConnect_Close")]
    private static partial int Close(nint connection);
    [LibraryImport("SimConnect.dll", EntryPoint = "SimConnect_GetNextDispatch")]
    private static partial int GetNextDispatch(nint connection, out nint message, out uint size);
    [LibraryImport("SimConnect.dll", EntryPoint = "SimConnect_SubscribeToSystemEvent", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SubscribeToSystemEvent(nint connection, uint number, string name);
    [LibraryImport("SimConnect.dll", EntryPoint = "SimConnect_RequestSystemState", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RequestSystemState(nint connection, uint request, string name);
    [LibraryImport("SimConnect.dll", EntryPoint = "SimConnect_AddToDataDefinition", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int AddToDataDefinition(nint connection, uint definition, string name, string unit,
        uint type, float epsilon, uint datum);
    [LibraryImport("SimConnect.dll", EntryPoint = "SimConnect_RequestDataOnSimObject")]
    private static partial int RequestDataOnSimObject(nint connection, uint request, uint definition, uint objectId,
        uint period, uint flags, uint origin, uint interval, uint limit);
}
