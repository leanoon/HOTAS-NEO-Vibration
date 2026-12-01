using System.Runtime.InteropServices;

namespace NeoHaptics;

internal sealed unsafe partial class NeoDevice : IDisposable
{
    private const uint StandardDeviceMode = 0;
    private const uint RumbleProperty = 0x03003000;
    private const int InfoSize = 0x648;
    private const int DevicePathOffset = 0x210;
    private const int RumbleCapabilitiesOffset = 0x628;
    private const int RumbleCapabilityMask = 0xF0;
    private const int SdkPropertySuccessCode = 0;
    // The verified 2.71 native builds store new values and then return -2.
    private const int SdkRumbleFallthroughCode = -2;
    private const int WarmupMilliseconds = 3000;

    private readonly Action<string> _log;
    private readonly nint _nativeLibrary;
    private readonly nint _bridge;
    private readonly ExitApi _exit;
    private readonly UpdateApi _update;
    private readonly CountApi _count;
    private readonly InfoApi _info;
    private readonly OpenApi _open;
    private readonly DeviceApi _close;
    private readonly DeviceApi _status;
    private readonly SetApi _set;
    private uint _device;
    private ushort? _lastCommand;
    private double _nextSearchMs;
    private double _nextStatusMs;
    private double _nextDeviceNoticeMs = 3000;
    private double _readyAtMs;
    private bool _ready;
    private bool _disposed;

    public NeoDevice(string bridgePath, Action<string> log, nint ownerWindow = 0)
    {
        _log = log;
        string directory = Path.GetDirectoryName(bridgePath)!;
        string installedLibrary = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Thrustmaster", "TMSDK", "tm_api_lib_x64.dll");
        string nativePath = File.Exists(installedLibrary) ? installedLibrary : Path.Combine(directory, "tm_api_lib_x64.dll");
        _nativeLibrary = NativeModules.LoadVerified(nativePath, NativeModules.ThrustmasterHashes);
        try
        {
            _bridge = NativeModules.LoadVerified(bridgePath, NativeModules.ThrustmasterBridgeHash);
            _exit = Bind<ExitApi>("tm_api_exit");
            _update = Bind<UpdateApi>("tm_api_update");
            _count = Bind<CountApi>("tm_api_get_device_count");
            _info = Bind<InfoApi>("tm_api_get_device_info");
            _open = Bind<OpenApi>("tm_api_open_device");
            _close = Bind<DeviceApi>("tm_api_close_device");
            _status = Bind<DeviceApi>("tm_api_get_device_status");
            _set = Bind<SetApi>("tm_api_set_properties");
            InitOptions options = new() { Size = 12, Window = ownerWindow != 0 ? ownerWindow : GetConsoleWindow() };
            int result = Bind<InitApi>("tm_api_init")(StandardDeviceMode, (nint)(&options));
            if (result != 0)
            {
                throw new IOException($"Thrustmaster SDK initialization returned {result}.");
            }
        }
        catch
        {
            if (_bridge != 0)
            {
                NativeLibrary.Free(_bridge);
            }
            NativeLibrary.Free(_nativeLibrary);
            throw;
        }
    }

    public bool IsOpen => _device != 0;
    public bool IsReady => IsOpen && _ready;

    public void Update(double nowMs)
    {
        int update = _update(0, out uint events);
        if (IsOpen)
        {
            // The vendor SDK reports removals through Update, and a device handle may expire.
            if ((events & 2) != 0 || nowMs >= _nextStatusMs)
            {
                _nextStatusMs = nowMs + 500;
                if (_status(_device) < 0)
                {
                    Release();
                    _log("NEO disconnected. Waiting for it to return.");
                }
            }
            if (IsOpen && !_ready && nowMs >= _readyAtMs)
            {
                _ready = true;
                _log("HOTAS NEO vibration is ready.");
            }
            return;
        }

        if (nowMs < _nextSearchMs)
        {
            return;
        }
        _nextSearchMs = nowMs + 250;
        int countStatus = _count(out uint count);
        bool report = nowMs >= _nextDeviceNoticeMs;
        if (report)
        {
            _nextDeviceNoticeMs = nowMs + 8000;
        }
        if (countStatus != 0)
        {
            if (report)
            {
                _log($"Waiting for the Thrustmaster device list (update {update}, enumeration {countStatus}).");
            }
            return;
        }

        Span<byte> info = stackalloc byte[InfoSize];
        for (uint index = 0; index < count; index++)
        {
            if (!IsNeo(index, info))
            {
                continue;
            }
            int openStatus = _open(index, out uint handle);
            if (openStatus != 0 || handle == 0)
            {
                if (report)
                {
                    _log($"Found the NEO, but the Thrustmaster SDK could not open it (result {openStatus}).");
                }
                return;
            }
            if (!IsNeo(handle, info))
            {
                _close(handle);
                if (report)
                {
                    _log("Found the NEO, but its vibration capabilities could not be verified. Retrying.");
                }
                return;
            }
            _device = handle;
            _nextStatusMs = nowMs + 500;
            _readyAtMs = nowMs + WarmupMilliseconds;
            _ready = false;
            _lastCommand = null;
            SetPercent(0);
            if (IsOpen)
            {
                _log("Opened T.Flight HOTAS NEO 044F:2800. Waiting for USB vibration initialization.");
            }
            return;
        }
        if (report)
        {
            _log($"Waiting for HOTAS NEO 044F:2800. Thrustmaster SDK sees {count} device(s).");
        }
    }

    public void SetPercent(double percent)
    {
        if (!IsOpen || (!_ready && percent > 0))
        {
            return;
        }
        ushort value = (ushort)Math.Round(Math.Clamp(percent, 0, 100) * (ushort.MaxValue / 100.0));
        if (_lastCommand == value)
        {
            return;
        }
        int result = Write(_device, value);
        if (result is SdkPropertySuccessCode or SdkRumbleFallthroughCode)
        {
            _lastCommand = value;
            return;
        }
        _log($"NEO vibration command returned {result}. Releasing the device and retrying.");
        Release();
    }

    private bool IsNeo(uint id, Span<byte> info)
    {
        info.Clear();
        BitConverter.TryWriteBytes(info, InfoSize);
        fixed (byte* buffer = info)
        {
            if (_info(id, buffer) != 0 || (info[RumbleCapabilitiesOffset] & RumbleCapabilityMask) == 0)
            {
                return false;
            }
            ReadOnlySpan<char> path = new(buffer + DevicePathOffset, 260);
            return info[..DevicePathOffset].IndexOf(new byte[] { 0x4F, 0x04, 0x00, 0x28 }) >= 0
                && path.Contains("vid_044f&pid_2800", StringComparison.OrdinalIgnoreCase);
        }
    }

    private int Write(uint device, ushort value)
    {
        RumbleValues values = new() { Size = 12, One = value, Two = value, Three = value, Four = value };
        PropertyArguments args = new() { Size = 56, Flags = 0x10, Values = &values, ValuesSize = 12 };
        return _set(device, RumbleProperty, &args);
    }

    private void Release()
    {
        if (IsOpen)
        {
            Write(_device, 0);
            Thread.Sleep(60);
            _close(_device);
            _device = 0;
            _ready = false;
            _lastCommand = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Release();
        _exit();
        NativeLibrary.Free(_bridge);
        NativeLibrary.Free(_nativeLibrary);
    }

    private T Bind<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_bridge, name));

    [StructLayout(LayoutKind.Explicit, Size = 56)]
    private struct PropertyArguments
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(44)] public RumbleValues* Values;
        [FieldOffset(52)] public uint ValuesSize;
    }

    [StructLayout(LayoutKind.Explicit, Size = 12)]
    private struct InitOptions
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public nint Window;
    }

    [StructLayout(LayoutKind.Sequential, Size = 12)]
    private struct RumbleValues
    {
        public uint Size;
        public ushort One, Two, Three, Four;
    }

    private delegate int InitApi(uint flags, nint options);
    private delegate int ExitApi();
    private delegate int UpdateApi(uint flags, out uint events);
    private delegate int CountApi(out uint count);
    private delegate int InfoApi(uint device, byte* info);
    private delegate int OpenApi(uint index, out uint device);
    private delegate int DeviceApi(uint device);
    private delegate int SetApi(uint device, uint property, PropertyArguments* arguments);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetConsoleWindow();
}
