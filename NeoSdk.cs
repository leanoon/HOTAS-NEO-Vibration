using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace NeoHaptics;

// The 2.71 driver exports one dispatcher. Keep its call format isolated from the device lifecycle.
internal sealed unsafe partial class NeoSdk : IDisposable
{
    private const int FrameSize = 56;
    private const uint FrameSignature = 0x47503258;
    private const uint DriverVersion = 0x271;
    private readonly nint _module;
    private readonly delegate* unmanaged<uint, void*, int> _talk;
    private bool _disposed;

    private enum Command : uint { Initialize = 3, Exit, Update, Count, Info, Open, Close, Status, SetProperties = 12 }

    public NeoSdk(nint ownerWindow, bool specificFeatures = true)
    {
        _module = NativeModules.LoadVerified(NativeModules.ThrustmasterSdkPath, NativeModules.ThrustmasterHashes);
        try
        {
            _talk = (delegate* unmanaged<uint, void*, int>)NativeLibrary.GetExport(_module, "talk");
            // Version range, feature flags, and the optional owning window. Other fields are reserved.
            Span<byte> options = stackalloc byte[56];
            options.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(options, 0x221);
            BinaryPrimitives.WriteUInt32LittleEndian(options[4..], 0x224);
            BinaryPrimitives.WriteUInt32LittleEndian(options[8..], 0x224);
            BinaryPrimitives.WriteUInt32LittleEndian(options[12..], specificFeatures ? 0x800U : 0U);
            BinaryPrimitives.WriteUInt64LittleEndian(options[32..], (ulong)ownerWindow);
            Span<byte> reply = stackalloc byte[24];
            reply.Clear();
            fixed (byte* input = options, output = reply)
            {
                int status = Request(Command.Initialize, input, (uint)options.Length, output, (uint)reply.Length);
                if (status != 0)
                {
                    throw new IOException($"Thrustmaster SDK initialization returned {status}.");
                }
            }
            if (BinaryPrimitives.ReadUInt32LittleEndian(reply) != DriverVersion)
            {
                Request(Command.Exit);
                throw new InvalidDataException("The Thrustmaster driver reported an unsupported SDK version.");
            }
        }
        catch
        {
            NativeLibrary.Free(_module);
            throw;
        }
    }

    public int Update(out uint events)
    {
        uint flags = 0;
        return ReadUInt32(Command.Update, out events, &flags, sizeof(uint));
    }

    public int Count(out uint count) => ReadUInt32(Command.Count, out count);
    public int Open(uint index, out uint handle) => ReadUInt32(Command.Open, out handle, &index, sizeof(uint));
    public int Close(uint handle) => Request(Command.Close, &handle, sizeof(uint));
    public int Status(uint handle) => Request(Command.Status, &handle, sizeof(uint));

    public int Info(uint device, Span<byte> buffer)
    {
        uint* input = stackalloc uint[2] { device, (uint)buffer.Length };
        fixed (byte* output = buffer)
        {
            return Request(Command.Info, input, 2 * sizeof(uint), output, (uint)buffer.Length);
        }
    }

    public int SetProperties(uint handle, uint property, void* values)
    {
        SetPropertyRequest input = new() { Handle = handle, Property = property, Values = values };
        return Request(Command.SetProperties, &input, (uint)sizeof(SetPropertyRequest));
    }

    private int ReadUInt32(Command command, out uint value, void* input = null, uint inputSize = 0)
    {
        uint response = 0;
        int status = Request(command, input, inputSize, &response, sizeof(uint));
        value = response;
        return status;
    }

    private int Request(Command command, void* input = null, uint inputSize = 0, void* output = null, uint outputSize = 0)
    {
        Span<byte> packet = stackalloc byte[FrameSize];
        ulong source = (ulong)input;
        ulong destination = (ulong)output;
        uint checksum = unchecked(0U - (uint)source - (uint)(source >> 32) - (uint)destination - (uint)(destination >> 32));
        nint caller = 0;
        CaptureStackBackTrace(2, 1, &caller, null);

        fixed (byte* address = packet)
        {
            int code = 0;
            // The driver's clock validation can fail if the thread is preempted at a boundary.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ushort firstKey = (ushort)Random.Shared.Next(527, 32768);
                ushort secondKey = (ushort)Random.Shared.Next(527, 32768);
                BinaryPrimitives.WriteUInt16LittleEndian(packet, firstKey);
                BinaryPrimitives.WriteUInt16LittleEndian(packet[2..], secondKey);
                BinaryPrimitives.WriteUInt32LittleEndian(packet[4..], FrameSignature);
                BinaryPrimitives.WriteUInt32LittleEndian(packet[8..], (uint)command);
                BinaryPrimitives.WriteInt64LittleEndian(packet[12..], Stopwatch.GetTimestamp());
                BinaryPrimitives.WriteUInt64LittleEndian(packet[20..], destination);
                BinaryPrimitives.WriteUInt64LittleEndian(packet[28..], source);
                BinaryPrimitives.WriteUInt64LittleEndian(packet[36..], (ulong)caller);
                BinaryPrimitives.WriteUInt32LittleEndian(packet[44..], outputSize);
                BinaryPrimitives.WriteUInt32LittleEndian(packet[48..], inputSize);
                BinaryPrimitives.WriteUInt32LittleEndian(packet[52..], checksum);
                EncodePacket(packet, firstKey, secondKey);
                code = _talk(CreateTag((ulong)address, DateTime.UtcNow), address);
                if (!IsFrameRejected(code))
                {
                    return code;
                }
            }
            return code;
        }
    }

    internal static bool IsFrameRejected(int code) => code is -14 or -15 or -16;

    internal static void EncodePacket(Span<byte> data, ushort firstKey, ushort secondKey)
    {
        ReadOnlySpan<uint> digits = [1, 3, 7, 9];
        uint first = 10U * ((uint)firstKey >> 2) + digits[firstKey & 3];
        uint second = 10U * ((uint)secondKey >> 2) + digits[secondKey & 3];
        uint mask = first;
        int exponent = 5 + (firstKey + secondKey) % 15;
        for (int i = 0; i < exponent; i++)
        {
            mask = unchecked(mask * second);
        }
        for (int offset = 4; offset < FrameSize; offset += 2)
        {
            // Leave the timestamp and return address intact while advancing the mask.
            if (offset is < 12 or (>= 20 and < 36) or >= 44)
            {
                ushort word = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
                BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], (ushort)(word ^ (mask >> 6)));
            }
            mask = unchecked(mask * second);
        }

        int tail = data[^1];
        int step = 6 + tail % 7;
        int stride = step + 1 + ((tail >> 3) & 1);
        Span<int> positions = stackalloc int[4] { 0, step, step + stride, 3 * stride };
        for (int i = 0; i < positions.Length; i++)
        {
            int offset = 4 + (step + 4 * (tail >> 4) + positions[i]) % 51;
            (data[i], data[offset]) = (data[offset], data[i]);
        }
    }

    internal static uint CreateTag(ulong address, DateTime utc)
    {
        uint sum = 0;
        for (ulong remaining = address; remaining != 0; remaining >>= 8)
        {
            sum += (byte)remaining;
        }
        uint check = unchecked(0U - sum) & 255;
        int ones = BitOperations.PopCount(address);
        // Use the current whole second. The driver's optional round-up crosses some minute
        // boundaries incorrectly, which can reject every request during that half-second.
        uint flags = (uint)(0x80 | Math.Min(ones, 64 - ones));
        uint seconds = (uint)((utc.Hour % 18) * 3600 + utc.Minute * 60 + utc.Second);
        return ((flags ^ check) << 24) | (check << 16) | (((seconds & 255) ^ check) << 8) | ((seconds >> 8) ^ check);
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
            Request(Command.Exit);
        }
        finally
        {
            NativeLibrary.Free(_module);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SetPropertyRequest
    {
        public uint Handle;
        public uint Property;
        public void* Values;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "RtlCaptureStackBackTrace")]
    private static partial ushort CaptureStackBackTrace(uint skip, uint count, nint* frames, uint* hash);
}
