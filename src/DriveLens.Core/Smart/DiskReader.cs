using System.Buffers.Binary;
using System.Text;
using DriveLens.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace DriveLens.Core.Smart;

/// <summary>Finds physical disks and reads identity plus health for each.</summary>
public static class DiskReader
{
    private const int MaxDisks = 64;

    public static List<DiskReport> ReadAll()
    {
        var letters = Volumes.MapLettersToDisks();
        var list = new List<DiskReport>();
        for (int number = 0; number < MaxDisks; number++)
        {
            DiskReport? report;
            try
            {
                report = Read(number);
            }
            catch (Exception ex)
            {
                report = new DiskReport { Number = number, Model = "Disk " + number, Note = "Reading this disk failed: " + ex.Message };
            }
            if (report == null) continue;
            if (letters.TryGetValue(number, out var volumes))
            {
                volumes.Sort(StringComparer.OrdinalIgnoreCase);
                report.Volumes.AddRange(volumes);
            }
            list.Add(report);
        }
        return list;
    }

    public static DiskReport? Read(int number)
    {
        string path = @"\\.\PhysicalDrive" + number;
        using var handle = Device.Open(path, 0);
        if (handle.IsInvalid) return null;

        var report = new DiskReport { Number = number };
        ReadDescriptor(handle, report);
        report.SizeBytes = ReadSize(handle);
        report.Media = ReadSeekPenalty(handle) switch
        {
            true => MediaKind.Hdd,
            false => MediaKind.Ssd,
            null => MediaKind.Unknown,
        };
        if (string.IsNullOrWhiteSpace(report.Model)) report.Model = "Disk " + number;

        switch (report.Bus)
        {
            case BusKind.Nvme:
                report.Media = MediaKind.Ssd;
                if (!NvmeSmart.Read(handle, report))
                    report.Note = "This NVMe drive didn't return a health log.";
                break;

            case BusKind.Virtual:
            case BusKind.StorageSpaces:
                report.Media = MediaKind.Unknown;
                report.Note = "Virtual disk. It has no SMART data of its own; check the physical drive it lives on.";
                break;

            case BusKind.Sd:
            case BusKind.Mmc:
                report.Note = "Memory cards don't report SMART data.";
                break;

            default:
                AtaSmart.Read(path, handle, report);
                // USB enclosures holding an NVMe stick sometimes still answer the NVMe query.
                if (report.Source == SmartSource.None && report.Bus == BusKind.Usb && NvmeSmart.Read(handle, report))
                {
                    report.Media = MediaKind.Ssd;
                    report.Note = null;
                    report.NeedsAdmin = false;
                }
                break;
        }

        HealthRules.Evaluate(report);
        return report;
    }

    private static void ReadDescriptor(SafeFileHandle handle, DiskReport report)
    {
        // STORAGE_PROPERTY_QUERY { StorageDeviceProperty, PropertyStandardQuery }
        Span<byte> query = stackalloc byte[12];
        Span<byte> output = stackalloc byte[1024];
        if (!Device.Ioctl(handle, Device.IOCTL_STORAGE_QUERY_PROPERTY, query, output, out int got) || got < 36)
            return;

        output = output[..got];
        report.Removable = output[10] != 0;
        string vendor = ReadAnsi(output, BinaryPrimitives.ReadInt32LittleEndian(output[12..]));
        string product = ReadAnsi(output, BinaryPrimitives.ReadInt32LittleEndian(output[16..]));
        report.Firmware = ReadAnsi(output, BinaryPrimitives.ReadInt32LittleEndian(output[20..]));
        report.Serial = ReadAnsi(output, BinaryPrimitives.ReadInt32LittleEndian(output[24..]));
        report.Bus = MapBus(BinaryPrimitives.ReadInt32LittleEndian(output[28..]));

        report.Model = vendor.Length > 0 && !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase)
            ? (vendor + " " + product).Trim()
            : product;
    }

    private static long ReadSize(SafeFileHandle handle)
    {
        // DISK_GEOMETRY_EX: DISK_GEOMETRY (24 bytes) then DiskSize.
        Span<byte> output = stackalloc byte[256];
        if (Device.Ioctl(handle, Device.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, default, output, out int got) && got >= 32)
            return BinaryPrimitives.ReadInt64LittleEndian(output[24..]);
        return 0;
    }

    internal static bool? ReadSeekPenalty(SafeFileHandle handle)
    {
        // StorageDeviceSeekPenaltyProperty = 7 → DEVICE_SEEK_PENALTY_DESCRIPTOR { Version, Size, IncursSeekPenalty }
        Span<byte> query = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(query, 7);
        Span<byte> output = stackalloc byte[16];
        if (Device.Ioctl(handle, Device.IOCTL_STORAGE_QUERY_PROPERTY, query, output, out int got) && got >= 9)
            return output[8] != 0;
        return null;
    }

    private static string ReadAnsi(ReadOnlySpan<byte> buffer, int offset)
    {
        if (offset <= 0 || offset >= buffer.Length) return "";
        var slice = buffer[offset..];
        int end = slice.IndexOf((byte)0);
        if (end >= 0) slice = slice[..end];
        return CleanText(Encoding.ASCII.GetString(slice));
    }

    /// <summary>Collapses padding and drops control characters from device-supplied strings.</summary>
    internal static string CleanText(string text)
    {
        var sb = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (c <= ' ' || c > '~')
            {
                space = sb.Length > 0;
                continue;
            }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static BusKind MapBus(int busType) => busType switch
    {
        1 => BusKind.Scsi,
        2 or 3 => BusKind.Ata,
        7 => BusKind.Usb,
        8 => BusKind.Raid,
        10 => BusKind.Sas,
        11 => BusKind.Sata,
        12 => BusKind.Sd,
        13 => BusKind.Mmc,
        14 or 15 => BusKind.Virtual,
        16 => BusKind.StorageSpaces,
        17 => BusKind.Nvme,
        0 => BusKind.Unknown,
        _ => BusKind.Other,
    };
}
