using System.Buffers.Binary;
using DriveLens.Core.Interop;
using DriveLens.Core.Smart;

namespace DriveLens.Core.Platform;

public sealed class VolumeInfo
{
    public required string Root { get; init; }          // "C:\"
    public string Label { get; init; } = "";
    public string FileSystem { get; init; } = "";
    public DriveType Type { get; init; }
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }
    public bool IsReady { get; init; }

    /// <summary>True for spinning disks, false for SSDs, null when the device doesn't say.</summary>
    public bool? SeekPenalty { get; init; }

    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public string Letter => Root.TrimEnd('\\');

    public string DisplayName
    {
        get
        {
            string name = Label;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = Type switch
                {
                    DriveType.Network => "Network drive",
                    DriveType.Removable => "Removable drive",
                    DriveType.CDRom => "Optical drive",
                    _ => "Local disk",
                };
            }
            return $"{name} ({Letter})";
        }
    }
}

public static class Volumes
{
    public static List<VolumeInfo> List()
    {
        var list = new List<VolumeInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is DriveType.NoRootDirectory or DriveType.Unknown) continue;
                bool ready = drive.IsReady;
                if (!ready && drive.DriveType is DriveType.CDRom or DriveType.Removable) continue;
                list.Add(new VolumeInfo
                {
                    Root = drive.Name,
                    Type = drive.DriveType,
                    IsReady = ready,
                    Label = ready ? drive.VolumeLabel : "",
                    FileSystem = ready ? drive.DriveFormat : "",
                    TotalBytes = ready ? drive.TotalSize : 0,
                    FreeBytes = ready ? drive.TotalFreeSpace : 0,
                    SeekPenalty = drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable
                        ? QuerySeekPenalty(drive.Name)
                        : null,
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>How many scan threads suit the device behind a path.</summary>
    public static int RecommendedThreads(string path)
    {
        int cores = Environment.ProcessorCount;
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (root == null) return Math.Clamp(cores, 2, 8);
            if (root.StartsWith(@"\\", StringComparison.Ordinal)) return Math.Clamp(cores, 2, 8);
            var drive = new DriveInfo(root);
            if (drive.DriveType == DriveType.Network) return Math.Clamp(cores, 2, 8);
            return QuerySeekPenalty(root) switch
            {
                true => 4,                              // spinning disk: a little queue depth helps, more just thrashes
                false => Math.Clamp(cores, 2, 16),      // SSD
                null => Math.Clamp(cores, 2, 6),
            };
        }
        catch
        {
            return Math.Clamp(cores, 2, 6);
        }
    }

    private static bool? QuerySeekPenalty(string root)
    {
        try
        {
            using var handle = Device.Open(@"\\.\" + root.TrimEnd('\\'), 0);
            if (handle.IsInvalid) return null;
            return DiskReader.ReadSeekPenalty(handle);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Maps physical disk numbers to the drive letters that live on them.</summary>
    public static Dictionary<int, List<string>> MapLettersToDisks()
    {
        var map = new Dictionary<int, List<string>>();
        Span<byte> number = stackalloc byte[12];
        Span<byte> extents = stackalloc byte[8 + 24 * 16];
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
            string letter = drive.Name.TrimEnd('\\');
            try
            {
                using var handle = Device.Open(@"\\.\" + letter, 0);
                if (handle.IsInvalid) continue;

                if (Device.Ioctl(handle, Device.IOCTL_STORAGE_GET_DEVICE_NUMBER, default, number, out int got) && got >= 12)
                {
                    Add(map, (int)BinaryPrimitives.ReadUInt32LittleEndian(number[4..]), letter);
                    continue;
                }

                // Spanned and dynamic volumes report their member disks as extents instead.
                if (Device.Ioctl(handle, Device.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, default, extents, out got) && got >= 8)
                {
                    int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(extents);
                    for (int i = 0; i < count && 8 + i * 24 + 4 <= got; i++)
                        Add(map, (int)BinaryPrimitives.ReadUInt32LittleEndian(extents[(8 + i * 24)..]), letter);
                }
            }
            catch
            {
                // A drive that vanishes mid-enumeration just isn't listed.
            }
        }
        return map;

        static void Add(Dictionary<int, List<string>> map, int disk, string letter)
        {
            if (!map.TryGetValue(disk, out var list)) map[disk] = list = new List<string>();
            if (!list.Contains(letter)) list.Add(letter);
        }
    }
}
