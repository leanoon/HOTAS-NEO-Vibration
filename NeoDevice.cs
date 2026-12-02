using System.Runtime.InteropServices;

namespace NeoHaptics;

internal sealed unsafe partial class NeoDevice : IDisposable
{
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
    private readonly NeoSdk _sdk;
    private uint _device;
    private ushort? _lastCommand;
    private double _nextSearchMs;
    private double _nextStatusMs;
    private double _nextDeviceNoticeMs = 3000;
    private double _readyAtMs;
    private bool _ready;
    private bool _disposed;

    public NeoDevice(Action<string> log, nint ownerWindow = 0, bool specificFeatures = true)
    {
        _log = log;
        _sdk = new NeoSdk(ownerWindow != 0 ? ownerWindow : GetConsoleWindow(), specificFeatures);
        _log("Connected directly to the installed Thrustmaster SDK.");
    }

    public bool IsOpen => _device != 0;
    public bool IsReady => IsOpen && _ready;

    public void Update(double nowMs)
    {
        int update = _sdk.Update(out uint events);
        if (IsOpen)
        {
            // The vendor SDK reports removals through Update, and a device handle may expire.
            if ((events & 2) != 0 || nowMs >= _nextStatusMs)
            {
                _nextStatusMs = nowMs + 500;
                int status = _sdk.Status(_device);
                if (status < 0 && !NeoSdk.IsFrameRejected(status))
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
        int countStatus = _sdk.Count(out uint count);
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

        if (FindCompatibleDevice(count) is uint index)
        {
            int openStatus = _sdk.Open(index, out uint handle);
            if (openStatus != 0 || handle == 0)
            {
                if (report)
                {
                    _log($"Found the NEO, but the Thrustmaster SDK could not open it (result {openStatus}).");
                }
                return;
            }
            if (!IsNeo(handle, stackalloc byte[InfoSize]))
            {
                _sdk.Close(handle);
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

    public bool DetectCompatibleDevice()
    {
        _sdk.Update(out _);
        return _sdk.Count(out uint count) == 0 && FindCompatibleDevice(count) is not null;
    }

    private uint? FindCompatibleDevice(uint count)
    {
        Span<byte> info = stackalloc byte[InfoSize];
        for (uint index = 0; index < count; index++)
        {
            if (IsNeo(index, info))
            {
                return index;
            }
        }
        return null;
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
        if (NeoSdk.IsFrameRejected(result))
        {
            return;
        }
        _log($"NEO vibration command returned {result}. Releasing the device and retrying.");
        Release();
    }

    private bool IsNeo(uint id, Span<byte> info)
    {
        info.Clear();
        BitConverter.TryWriteBytes(info, InfoSize);
        if (_sdk.Info(id, info) != 0 || (info[RumbleCapabilitiesOffset] & RumbleCapabilityMask) == 0)
        {
            return false;
        }
        ReadOnlySpan<char> path = MemoryMarshal.Cast<byte, char>(info.Slice(DevicePathOffset, 520));
        return info[..DevicePathOffset].IndexOf((ReadOnlySpan<byte>)[0x4F, 0x04, 0x00, 0x28]) >= 0
            && path.Contains("vid_044f&pid_2800", StringComparison.OrdinalIgnoreCase);
    }

    private int Write(uint device, ushort value)
    {
        RumbleValues values = new() { Size = 12, One = value, Two = value, Three = value, Four = value };
        PropertyArguments args = new() { Size = 56, Flags = 0x10, Values = &values, ValuesSize = 12 };
        return _sdk.SetProperties(device, RumbleProperty, &args);
    }

    private void Release()
    {
        if (IsOpen)
        {
            Write(_device, 0);
            Thread.Sleep(60);
            _sdk.Close(_device);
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
        try
        {
            Release();
        }
        finally
        {
            _sdk.Dispose();
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 56)]
    private struct PropertyArguments
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(44)] public RumbleValues* Values;
        [FieldOffset(52)] public uint ValuesSize;
    }

    [StructLayout(LayoutKind.Sequential, Size = 12)]
    private struct RumbleValues
    {
        public uint Size;
        public ushort One, Two, Three, Four;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetConsoleWindow();
}
