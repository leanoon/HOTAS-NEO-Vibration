using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace NeoHaptics;

internal static partial class NativeModules
{
    private const uint SearchSystem32 = 0x00000800;
    internal const string SimConnectHash = "8F386401A990EB5DCE561CD9ECEBF4C3E7565F4501ED48E1785EDF2467FEEE41";
    internal static string ThrustmasterSdkPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Thrustmaster", "TMSDK", "tm_api_lib_x64.dll");
    internal static readonly string[] ThrustmasterHashes =
    [
        "C895C08D484642DEC1CE63F80C71F079AFCD83B8CC779B83D2CDF5A82FFA3ED7",
        "C762925EF08A37826C8BDD7C5CB422468895BD015917E475EB5C4642EC51C551"
    ];

    public static nint LoadVerified(string path, params string[] allowedHashes)
    {
        // Keep the reviewed file open without write/delete sharing until the loader maps it.
        using FileStream file = OpenLocal(path);
        if (!HasAllowedHash(file, allowedHashes))
        {
            throw new InvalidDataException($"Unverified SDK library: {Path.GetFileName(path)}. A new SDK build needs review.");
        }

        // These DLLs import system DLLs and the installed Microsoft VC runtime only.
        // Do not search the working directory or PATH for their dependencies.
        nint handle = LoadLibraryEx(path, 0, SearchSystem32);
        if (handle == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not load {Path.GetFileName(path)} or its system dependencies.");
        }
        return handle;
    }

    public static bool VerifySdkFile(string kind, string path)
    {
        string[] hashes = kind switch
        {
            "simconnect" => [SimConnectHash],
            "thrustmaster" => ThrustmasterHashes,
            _ => throw new ArgumentException("Unknown SDK library type.", nameof(kind))
        };
        using FileStream file = OpenLocal(path);
        return HasAllowedHash(file, hashes);
    }

    private static bool HasAllowedHash(FileStream file, string[] hashes) =>
        hashes.Contains(Convert.ToHexString(SHA256.HashData(file)), StringComparer.Ordinal);

    private static FileStream OpenLocal(string path)
    {
        string? root = Path.GetPathRoot(path);
        if (!Path.IsPathFullyQualified(path) || root is not { Length: 3 } || root[1] != ':'
            || new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
        {
            throw new InvalidDataException("SDK libraries must be on a local drive.");
        }
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint LoadLibraryEx(string fileName, nint file, uint flags);
}
