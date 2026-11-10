using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DriveLens.Core.Interop;

/// <summary>Raw Win32 entry points used by the scanner and the SMART reader.</summary>
internal static unsafe partial class Native
{
    public const uint FILE_LIST_DIRECTORY = 0x0001;
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 0x1;
    public const uint FILE_SHARE_WRITE = 0x2;
    public const uint FILE_SHARE_DELETE = 0x4;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    public const uint FILE_ATTRIBUTE_HIDDEN = 0x2;
    public const uint FILE_ATTRIBUTE_SYSTEM = 0x4;
    public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    public const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;

    public const int ERROR_INVALID_FUNCTION = 1;
    public const int ERROR_FILE_NOT_FOUND = 2;
    public const int ERROR_ACCESS_DENIED = 5;
    public const int ERROR_NO_MORE_FILES = 18;
    public const int ERROR_NOT_SUPPORTED = 50;
    public const int ERROR_INVALID_PARAMETER = 87;

    public const int FileIdBothDirectoryInfo = 10;
    public const int FileFullDirectoryInfo = 14;

    public static readonly nint InvalidHandle = -1;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint CreateFileW(char* fileName, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int GetFileInformationByHandleEx(nint handle, int infoClass, void* buffer, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFileDevice(string fileName, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial int DeviceIoControl(SafeFileHandle handle, uint code, byte* inBuffer, uint inSize,
        byte* outBuffer, uint outSize, out uint returned, nint overlapped);

    // --- token privileges -------------------------------------------------

    public const uint TOKEN_ADJUST_PRIVILEGES = 0x20;
    public const uint TOKEN_QUERY = 0x8;
    public const uint SE_PRIVILEGE_ENABLED = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    public struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [LibraryImport("kernel32.dll")]
    public static partial nint GetCurrentProcess();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    public static partial int OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int LookupPrivilegeValueW(string? systemName, string name, out LUID luid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    public static partial int AdjustTokenPrivileges(nint token, int disableAll, ref TOKEN_PRIVILEGES newState,
        uint bufferLength, nint previousState, nint returnLength);
}

internal static class PathUtil
{
    /// <summary>Adds the \\?\ prefix so paths longer than MAX_PATH and odd names (trailing dots/spaces) work.</summary>
    public static string ToExtended(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return string.Concat(@"\\?\UNC\", path.AsSpan(2));
        return @"\\?\" + path;
    }

    public static string Combine(string directory, string name) =>
        directory.Length > 0 && directory[^1] == '\\' ? directory + name : directory + "\\" + name;
}
