using DriveLens.Core.Interop;
using Microsoft.Win32.SafeHandles;

namespace DriveLens.Core.Smart;

/// <summary>Thin wrapper over device handles and DeviceIoControl.</summary>
internal static unsafe class Device
{
    public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    public const uint IOCTL_STORAGE_PREDICT_FAILURE = 0x002D1100;
    public const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
    public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;
    public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
    public const uint SMART_RCV_DRIVE_DATA = 0x0007C088;
    public const uint IOCTL_ATA_PASS_THROUGH = 0x0004D02C;
    public const uint IOCTL_SCSI_PASS_THROUGH = 0x0004D004;

    public const uint ReadWrite = Native.GENERIC_READ | Native.GENERIC_WRITE;

    /// <summary>
    /// Opens a device path such as \\.\PhysicalDrive0. Access 0 is enough for property and
    /// health queries and needs no special rights; ATA pass-through needs <see cref="ReadWrite"/>,
    /// which Windows only grants to administrators.
    /// </summary>
    public static SafeFileHandle Open(string path, uint access) =>
        Native.CreateFileDevice(path, access, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, 0,
            Native.OPEN_EXISTING, 0, 0);

    public static bool Ioctl(SafeFileHandle handle, uint code, ReadOnlySpan<byte> input, Span<byte> output, out int returned)
    {
        fixed (byte* pIn = input)
        fixed (byte* pOut = output)
        {
            bool ok = Native.DeviceIoControl(handle, code, pIn, (uint)input.Length, pOut, (uint)output.Length,
                out uint got, 0) != 0;
            returned = (int)got;
            return ok;
        }
    }
}
