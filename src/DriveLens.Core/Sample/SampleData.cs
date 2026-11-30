using DriveLens.Core.Platform;
using DriveLens.Core.Scan;
using DriveLens.Core.Smart;

namespace DriveLens.Core.Sample;

/// <summary>
/// Made-up drives, folders and SMART readings, shown in place of the real machine when the
/// app is started with <c>--demo</c>. It exists for screenshots and for showing the app to
/// someone without putting your own folders on screen. Nothing in here reads the disk.
/// </summary>
public static class SampleData
{
    /// <summary>Set once at startup. While true every screen shows sample data.</summary>
    public static bool Enabled { get; set; }

    public static List<VolumeInfo> Volumes() => SampleDrives.Volumes();

    /// <summary>A finished scan of the sample drive whose root is <paramref name="rootPath"/>.</summary>
    public static ScanSession Scan(string rootPath) => SampleDrives.Scan(rootPath);

    public static List<DiskReport> Disks() => SampleDisks.Build();

    /// <summary>The files directly inside a sample folder, made up the same way every time.</summary>
    internal static List<FileEntry> FilesIn(DirNode folder) => SampleDrives.FilesIn(folder);
}
