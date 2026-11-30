using System.Runtime.CompilerServices;
using DriveLens.Core.Platform;
using DriveLens.Core.Scan;

namespace DriveLens.Core.Sample;

/// <summary>
/// The three sample drives: what they are called, how full they are, and the folder trees a
/// scan of each one returns. The trees are described top-down below and turned into the same
/// <see cref="DirNode"/> structure a real scan builds.
/// </summary>
internal static class SampleDrives
{
    private const double GiB = 1024d * 1024 * 1024;

    private sealed record Drive(string Root, string Label, string FileSystem, double TotalGiB, bool Spinning,
        double UnseenGiB, Func<Folder> Tree);

    private static readonly Drive[] Drives =
    [
        new(@"C:\", "Windows", "NTFS", 930.6, false, 4.8, SystemDrive),
        new(@"D:\", "Media", "NTFS", 1863.0, true, 0.6, MediaDrive),
        new(@"E:\", "Backup", "exFAT", 3726.0, true, 0.2, BackupDrive),
    ];

    private static readonly Dictionary<string, long> UsedBytes = new();
    private static readonly ConditionalWeakTable<DirNode, FilePlan> Plans = new();

    public static List<VolumeInfo> Volumes()
    {
        var list = new List<VolumeInfo>();
        foreach (var drive in Drives)
        {
            long used;
            lock (UsedBytes)
            {
                if (!UsedBytes.TryGetValue(drive.Root, out used))
                    UsedBytes[drive.Root] = used = Build(drive).Root.Allocated + (long)(drive.UnseenGiB * GiB);
            }
            long total = (long)(drive.TotalGiB * GiB);
            list.Add(new VolumeInfo
            {
                Root = drive.Root,
                Label = drive.Label,
                FileSystem = drive.FileSystem,
                Type = DriveType.Fixed,
                TotalBytes = total,
                FreeBytes = Math.Max(0, total - used),
                IsReady = true,
                SeekPenalty = drive.Spinning,
            });
        }
        return list;
    }

    public static ScanSession Scan(string rootPath)
    {
        Drive drive = Drives.FirstOrDefault(d => rootPath.StartsWith(d.Root[..2], StringComparison.OrdinalIgnoreCase))
                      ?? Drives[0];
        return Build(drive);
    }

    public static List<FileEntry> FilesIn(DirNode folder)
    {
        var list = new List<FileEntry>();
        if (!Plans.TryGetValue(folder, out FilePlan? plan)) return list;
        for (int i = 0; i < plan.Total; i++)
        {
            SampleFile file = plan.At(i, folder, withName: true);
            list.Add(new FileEntry
            {
                Folder = folder,
                Name = file.Name!,
                Size = file.Size,
                Allocated = file.Allocated,
                LastWrite = file.LastWrite,
            });
        }
        return list;
    }

    // --- turning a description into a scanned tree ---------------------------------------------

    private static ScanSession Build(Drive drive)
    {
        var builder = new Builder();
        DirNode root = builder.Make(drive.Tree(), null, "");
        return ScanSession.FromTree(root, builder.LargestFiles(), builder.ExtensionTotals(), builder.Unreadable);
    }

    private sealed class Builder
    {
        private readonly Dictionary<string, ExtensionStat> _extensions = new(StringComparer.OrdinalIgnoreCase);
        private readonly PriorityQueue<(DirNode Folder, int Index), long> _largest = new();

        public long Unreadable { get; private set; }

        public DirNode Make(Folder spec, DirNode? parent, string parentPath)
        {
            string path = parent == null ? spec.Name
                : parentPath.EndsWith('\\') ? parentPath + spec.Name
                : parentPath + "\\" + spec.Name;
            ulong seed = Names.Hash(path);
            var rng = new Rng(seed);

            var node = new DirNode(spec.Name, parent)
            {
                Flags = spec.Flags,
                LastWrite = SampleClock.Now - (long)((20 + rng.Unit() * 900) * SampleClock.TicksPerDay),
            };

            if (node.IsLink)
            {
                node.Flags |= NodeFlags.Scanned;
                return node;
            }
            if (node.IsUnreadable)
            {
                node.Opaque = 1;
                Unreadable++;
                return node;
            }

            if (spec.Files > 0 || spec.Named.Length > 0)
            {
                var plan = new FilePlan
                {
                    Profile = spec.Files > 0 ? spec.Profile : null,
                    Seed = seed,
                    Count = spec.Profile == null ? 0 : spec.Files,
                    Bytes = (long)(spec.GiB * GiB),
                    Named = spec.Named.Select(f => (f.Name, (long)(f.GiB * GiB))).ToArray(),
                };
                plan.Prepare();
                Plans.Add(node, plan);
                AddFiles(node, plan);
            }

            var children = new DirNode[spec.Kids.Count];
            for (int i = 0; i < children.Length; i++) children[i] = Make(spec.Kids[i], node, path);
            node.Children = children.Length == 0 ? DirNode.NoChildren : children;
            node.Flags |= NodeFlags.Scanned;

            node.Size = node.OwnSize;
            node.Allocated = node.OwnAllocated;
            node.Files = node.OwnFiles;
            node.Dirs = children.Length;
            foreach (DirNode child in children)
            {
                node.Size += child.Size;
                node.Allocated += child.Allocated;
                node.Files += child.Files;
                node.Dirs += child.Dirs;
                node.Opaque += child.Opaque + (child.IsLink ? 1 : 0);
                if (child.Files > 0 && child.LastWrite > node.LastWrite) node.LastWrite = child.LastWrite;
            }
            return node;
        }

        private void AddFiles(DirNode node, FilePlan plan)
        {
            long newest = 0;
            for (int i = 0; i < plan.Total; i++)
            {
                SampleFile file = plan.At(i, node, withName: false);
                node.OwnSize += file.Size;
                node.OwnAllocated += file.Allocated;
                if (file.LastWrite > newest) newest = file.LastWrite;

                if (!_extensions.TryGetValue(file.Extension, out ExtensionStat? stat))
                {
                    stat = new ExtensionStat { Extension = file.Extension, Category = FileTypes.Categorize(file.Extension) };
                    _extensions[file.Extension] = stat;
                }
                stat.Count++;
                stat.Size += file.Size;
                stat.Allocated += file.Allocated;

                if (file.Size <= 0) continue;
                if (_largest.Count < ScanSession.LargestFileCount) _largest.Enqueue((node, i), file.Size);
                else if (_largest.TryPeek(out _, out long smallest) && file.Size > smallest) _largest.EnqueueDequeue((node, i), file.Size);
            }
            node.OwnFiles = plan.Total;
            if (newest > 0) node.LastWrite = newest;
        }

        public List<FileEntry> LargestFiles()
        {
            var files = new List<FileEntry>(_largest.Count);
            foreach (var ((folder, index), _) in _largest.UnorderedItems)
            {
                if (!Plans.TryGetValue(folder, out FilePlan? plan)) continue;
                SampleFile file = plan.At(index, folder, withName: true);
                files.Add(new FileEntry
                {
                    Folder = folder,
                    Name = file.Name!,
                    Size = file.Size,
                    Allocated = file.Allocated,
                    LastWrite = file.LastWrite,
                });
            }
            files.Sort(static (a, b) => b.Size.CompareTo(a.Size));
            return files;
        }

        public List<ExtensionStat> ExtensionTotals()
        {
            var list = _extensions.Values.ToList();
            list.Sort(static (a, b) => b.Size.CompareTo(a.Size));
            return list;
        }
    }

    // --- a small vocabulary for describing folders ---------------------------------------------

    private sealed class Folder
    {
        public string Name = "";
        public Profile? Profile;
        public int Files;
        public double GiB;
        public (string Name, double GiB)[] Named = [];
        public NodeFlags Flags;
        public readonly List<Folder> Kids = [];

        public Folder Hidden()
        {
            Flags |= NodeFlags.Hidden;
            return this;
        }

        public Folder OsOwned()
        {
            Flags |= NodeFlags.System;
            return this;
        }

        /// <summary>Files listed by name, on top of any made up from the profile.</summary>
        public Folder With(params (string Name, double GiB)[] files)
        {
            Named = files;
            return this;
        }

        public Folder Add(params Folder[] more)
        {
            Kids.AddRange(more);
            return this;
        }

        /// <summary>Shares this folder's own files out, unevenly, among <paramref name="count"/> new subfolders.</summary>
        public Folder Into(int count, Func<int, string> name, ulong seed, Func<Folder, Folder>? shape = null)
        {
            var rng = new Rng(seed ^ Names.Hash(Name));
            var weights = new double[count];
            double sum = 0;
            for (int i = 0; i < count; i++) sum += weights[i] = Math.Exp(1.1 * rng.Gauss());

            for (int i = 0; i < count; i++)
            {
                double share = weights[i] / sum;
                var kid = new Folder
                {
                    Name = name(i),
                    Profile = Profile,
                    Files = Math.Max(1, (int)Math.Round(Files * share)),
                    GiB = GiB * share,
                };
                Kids.Add(shape != null ? shape(kid) : kid);
            }
            Files = 0;
            GiB = 0;
            return this;
        }

        /// <summary>Moves the given shares of this folder's own files into named subfolders; the rest stays put.</summary>
        public Folder Parts(params (string Name, double FileShare, double SizeShare, Profile? Profile, Func<Folder, Folder>? Shape)[] parts)
        {
            int files = Files;
            double gib = GiB;
            foreach (var part in parts)
            {
                var kid = new Folder
                {
                    Name = part.Name,
                    Profile = part.Profile ?? Profile,
                    Files = Math.Max(1, (int)(files * part.FileShare)),
                    GiB = gib * part.SizeShare,
                };
                Kids.Add(part.Shape != null ? part.Shape(kid) : kid);
                Files -= kid.Files;
                GiB -= kid.GiB;
            }
            if (Files < 0) Files = 0;
            if (GiB < 0) GiB = 0;
            return this;
        }
    }

    private static Folder Dir(string name, params Folder[] kids) => new Folder { Name = name }.Add(kids);

    private static Folder Dir(string name, Profile profile, int files, double gib, params Folder[] kids) =>
        new Folder { Name = name, Profile = profile, Files = files, GiB = gib }.Add(kids);

    /// <summary>A junction: listed, never followed.</summary>
    private static Folder Link(string name) => new() { Name = name, Flags = NodeFlags.Link };

    /// <summary>A folder Windows won't let a standard account open.</summary>
    private static Folder Denied(string name) => new() { Name = name, Flags = NodeFlags.AccessDenied };

    // --- C: -------------------------------------------------------------------------------------

    private static Folder SystemDrive() =>
        Dir(@"C:\",
            Dir("Users",
                Dir("Alex", Kinds.Docs, 4, 0.001,
                    Dir("Videos", Kinds.Video, 9, 6.6,
                        Dir("Holiday 2025", Kinds.Video, 46, 38.3),
                        Dir("Drone footage", Kinds.Video, 31, 27.7),
                        Dir("Screen recordings", Kinds.Video, 88, 15.9),
                        Dir("Exports", Kinds.Video, 12, 11.2),
                        Dir("Captures")),
                    Dir("Pictures", Kinds.Photos, 64, 0.5,
                        Events(2023, 9, 2300, 9.2),
                        Events(2024, 11, 3400, 14.5),
                        Events(2025, 12, 4800, 21.8),
                        Events(2026, 8, 2900, 13.4),
                        Dir("Screenshots", Kinds.Screens, 640, 1.1),
                        Dir("Camera Roll"),
                        Dir("Saved Pictures")),
                    Dir("Documents", Kinds.Docs, 85, 0.4,
                        Dir("Work", Kinds.Docs, 1100, 2.1).Into(6, i => WorkFolders[i], 11),
                        Dir("Personal", Kinds.Docs, 140, 0.9),
                        Dir("Scans", Kinds.Scans, 310, 2.7,
                            Dir("Old")),
                        Dir("Virtual Machines",
                            Dir("dev-box").With(("dev-box.vhdx", 46.2), ("dev-box.vmrs", 2.1), ("dev-box.vmcx", 0.0001)),
                            Dir("ubuntu-server").With(("ubuntu-server.vhdx", 18.6), ("ubuntu-24.04-live-server-amd64.iso", 2.6))),
                        Dir("Outlook Files").With(("Outlook.ost", 7.9), ("Archive.pst", 3.2)),
                        Dir("Custom Office Templates")),
                    Dir("Downloads", Kinds.Downloads, 214, 24.6,
                        Dir("Installers", Kinds.Downloads, 41, 7.3),
                        Dir("Old")),
                    Dir("Music", Kinds.Music, 6, 0.04,
                        Dir("Library", Kinds.Music, 410, 11.6).Into(24, Album, 21),
                        Dir("Playlists")),
                    Dir("Desktop", Kinds.Docs, 23, 0.3,
                        Dir("Old shortcuts")),
                    Dir("source",
                        Dir("repos", Kinds.Code, 74_000, 14.8).Into(9, i => Repos[i], 31, Repo)),
                    Dir("AppData",
                        Dir("Local", Kinds.Cache, 40, 0.1,
                            Dir("Packages", Kinds.Cache, 14_000, 9.2).Into(64, StorePackage, 41, p => p.Parts(
                                ("LocalCache", 0.5, 0.6, null, null),
                                ("LocalState", 0.3, 0.3, null, null),
                                ("AC", 0.1, 0.05, null, null))),
                            Dir("Temp", Kinds.Cache, 2100, 6.4),
                            Dir("Programs", Kinds.App, 9000, 4.9).Into(8, i => LocalPrograms[i], 43, InstalledApp),
                            Dir("Browser",
                                Dir("User Data", Kinds.Cache, 30, 0.02,
                                    Dir("Default", Kinds.Cache, 420, 1.3,
                                        Dir("Cache",
                                            Dir("Cache_Data", Kinds.Cache, 16_000, 5.3)),
                                        Dir("Code Cache", Kinds.Cache, 5200, 0.9),
                                        Dir("Extensions", Kinds.Code, 3100, 0.6).Into(14, i => Names.Hex(i, 5) + Names.Hex(i, 9), 47)))),
                            Dir("CrashDumps", Kinds.Dumps, 6, 3.1),
                            Dir("D3DSCache", Kinds.Cache, 180, 0.7)),
                        Dir("LocalLow", Kinds.Cache, 300, 0.4),
                        Dir("Roaming", Kinds.Cache, 11_000, 3.7).Into(26, i => RoamingApps[i], 49)).Hidden(),
                    Dir("Saved Games"),
                    Dir("Contacts"),
                    Dir("Favorites"),
                    Dir("Links"),
                    Link("Application Data").Hidden(),
                    Link("Local Settings").Hidden()),
                Dir("Public",
                    Dir("Documents"),
                    Dir("Downloads"),
                    Dir("Music"),
                    Dir("Pictures"),
                    Dir("Videos"),
                    Dir("Desktop", Kinds.Docs, 3, 0.00001)),
                Dir("Default", Kinds.Cache, 12, 0.002,
                    Dir("AppData", Kinds.Cache, 60, 0.01).Hidden()).Hidden(),
                Link("All Users").Hidden(),
                Link("Default User").Hidden()),
            Dir("Games",
                Game("Starfall Odyssey", 68.4),
                Game("Iron Harbor", 41.2),
                Game("Lantern Road", 27.5),
                Game("Circuit Breakers", 16.9),
                Game("Tidewater Tactics", 9.8),
                Game("Paper Kingdoms", 4.6),
                Dir("Shader cache", Kinds.Cache, 5200, 3.4)),
            Dir("Program Files", Kinds.App, 52_000, 38.4).Into(24, i => ProgramFiles[i], 71, InstalledApp),
            Dir("Program Files (x86)", Kinds.App, 19_000, 9.7).Into(14, i => ProgramFiles86[i], 73, InstalledApp),
            Dir("ProgramData", Kinds.Cache, 22_000, 12.6).Into(18, i => ProgramData[i], 75)
                .Add(Dir("Package Cache", Kinds.Installers, 140, 6.8))
                .Hidden(),
            Dir("Windows", Kinds.Sys, 64, 0.3,
                Dir("WinSxS", Kinds.Sys, 62_000, 9.8).Into(11_000, Component, 81)
                    .Add(Dir("Backup", Kinds.Sys, 900, 0.4), Dir("Temp")),
                Dir("System32", Kinds.Sys, 4800, 3.9,
                    Dir("DriverStore",
                        Dir("FileRepository", Kinds.Driver, 9000, 4.6).Into(900, DriverPackage, 83)),
                    Dir("drivers", Kinds.Driver, 480, 0.5),
                    Dir("config", Kinds.Cache, 30, 0.4),
                    Dir("en-US", Kinds.Sys, 900, 0.1),
                    Dir("LogFiles", Kinds.Logs, 600, 0.7).Into(14, i => LogFolders[i], 85),
                    Dir("spool",
                        Dir("PRINTERS"),
                        Dir("drivers", Kinds.Driver, 60, 0.08)),
                    Dir("wbem", Kinds.Sys, 1400, 0.3),
                    Dir("winevt",
                        Dir("Logs", Kinds.Logs, 380, 0.5))),
                Dir("SysWOW64", Kinds.Sys, 2900, 1.3),
                Dir("Installer", Kinds.Installers, 310, 8.4).Hidden().OsOwned(),
                Dir("SoftwareDistribution",
                    Dir("Download", Kinds.Cache, 1900, 5.2).Into(40, i => Names.Hex(i, 3) + Names.Hex(i, 8), 86),
                    Dir("DataStore", Kinds.Cache, 6, 0.6)),
                Dir("Microsoft.NET", Kinds.Sys, 5200, 1.8).Into(6, i => DotNetFolders[i], 87),
                Dir("assembly", Kinds.Sys, 2400, 0.9).Into(5, i => AssemblyFolders[i], 88),
                Dir("Fonts", Kinds.Fonts, 420, 0.5),
                Dir("Logs", Kinds.Logs, 800, 1.4).Into(16, i => WindowsLogFolders[i], 89),
                Dir("Temp", Kinds.Cache, 260, 0.9),
                Dir("servicing", Kinds.Sys, 30, 0.01,
                    Dir("Packages", Kinds.Sys, 14_000, 1.1),
                    Dir("LCU", Kinds.Sys, 9000, 2.9).Into(3, i => $"Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.{2314 + i * 290}.1.{8 + i}", 90)),
                Dir("SystemApps", Kinds.App, 5000, 1.6).Into(38, StorePackage, 91, InstalledApp),
                Dir("Prefetch", Kinds.Cache, 240, 0.05),
                Denied("CSC").Hidden().OsOwned()),
            Dir("$Recycle.Bin", Kinds.Cache, 14, 2.3).Hidden().OsOwned(),
            Denied("System Volume Information").Hidden().OsOwned(),
            Denied("Recovery").Hidden().OsOwned(),
            Link("Documents and Settings").Hidden().OsOwned(),
            Dir("PerfLogs"))
        .With(("pagefile.sys", 16.0), ("hiberfil.sys", 12.7), ("swapfile.sys", 0.25));

    private static Folder Events(int year, int count, int files, double gib) =>
        Dir(year.ToString(), Kinds.Photos, files, gib)
            .Into(count, i => $"{year}-{1 + i * 12 / count:00} {EventNames[(i * 5 + year) % EventNames.Length]}", (ulong)year);

    private static Folder Game(string name, double gib) =>
        Dir(name, Kinds.App, 14, gib * 0.004,
            Dir("Content",
                Dir("Paks", Kinds.Game, Math.Max(6, (int)(gib / 1.9)), gib * 0.86),
                Dir("Movies", Kinds.Video, 9, gib * 0.05),
                Dir("Localization", Kinds.App, 420, gib * 0.01).Into(12, i => Languages[i], 61)),
            Dir("Engine", Kinds.App, 1400, gib * 0.05).Into(18, i => EngineFolders[i], 63),
            Dir("Binaries",
                Dir("Win64", Kinds.App, 96, gib * 0.026)));

    private static Folder InstalledApp(Folder app) => app.Parts(
        ("bin", 0.35, 0.5, null, null),
        ("resources", 0.4, 0.3, null, null),
        ("locales", 0.1, 0.03, null, null));

    private static Folder Repo(Folder repo) => repo.Parts(
        ("node_modules", 0.80, 0.55, null, modules => modules.Into(
            Math.Clamp(modules.Files / 22, 12, 420), i => Names.Pair(PackageA, PackageB, i, 0), 33,
            package => package.Parts(("lib", 0.45, 0.4, null, null), ("dist", 0.35, 0.45, null, null)))),
        ("src", 0.08, 0.03, null, src => src.Into(7, i => SourceFolders[i], 35)),
        ("bin", 0.03, 0.22, Kinds.App, null),
        ("obj", 0.03, 0.12, Kinds.App, null),
        (".git", 0.05, 0.07, Kinds.Cache, git => git.Parts(("objects", 0.9, 0.95, null, null))));

    private static string Album(int i) => Names.Pair(Artists, Albums, i, 0);

    private static string StorePackage(int i) =>
        $"{Publishers[i % Publishers.Length]}.{StoreApps[(i / Publishers.Length + i) % StoreApps.Length]}_{Names.Hex(i, 13)}{Names.Hex(i, 29)[..5]}";

    private static string Component(int i) =>
        $"amd64_microsoft-windows-{ComponentA[i % ComponentA.Length]}-{ComponentB[i / ComponentA.Length % ComponentB.Length]}" +
        $"_31bf3856ad364e35_10.0.26100.{1 + i * 37 % 4300}_none_{Names.Hex(i, 17)}{Names.Hex(i, 91)}";

    private static string DriverPackage(int i) =>
        $"{DriverA[i % DriverA.Length]}{DriverB[i / DriverA.Length % DriverB.Length]}{i % 97}.inf_amd64_{Names.Hex(i, 7)}{Names.Hex(i, 23)}";

    // --- D: -------------------------------------------------------------------------------------

    private static Folder MediaDrive() =>
        Dir(@"D:\",
            Dir("Films", Kinds.Films, 164, 612.0),
            Dir("Series", Kinds.Episodes, 1380, 438.0).Into(14, i => Shows[i], 101,
                show => show.Into(1 + (int)(Names.Hash(show.Name) % 5), s => $"Season {s + 1}", 103)),
            Dir("Music", Kinds.Music, 5200, 96.0).Into(46, Album, 105),
            Dir("Photo archive",
                [.. Enumerable.Range(2014, 9).Select(year => Events(year, 6 + year % 5, 1800 + year % 7 * 300, 9.0 + year % 4 * 3.1))]),
            Dir("Recordings", Kinds.Video, 210, 96.0),
            Dir("Virtual Machines",
                Dir("test-lab").With(("test-lab.vhdx", 84.0), ("test-lab-data.vhdx", 31.5)),
                Dir("Templates").With(("windows-server-2025.vhdx", 22.4), ("debian-12.vhdx", 6.1))),
            Dir("Software", Kinds.Downloads, 380, 58.0),
            Dir("$RECYCLE.BIN", Kinds.Cache, 9, 4.2).Hidden().OsOwned(),
            Denied("System Volume Information").Hidden().OsOwned());

    // --- E: -------------------------------------------------------------------------------------

    private static Folder BackupDrive() =>
        Dir(@"E:\",
            Dir("Backups",
                Dir("Desktop", Kinds.Backup, 620, 1320.0).Into(26, Week, 111),
                Dir("Laptop", Kinds.Backup, 410, 640.0).Into(18, Week, 113),
                Dir("Old PC", Kinds.Backup, 90, 180.0).Into(4, i => $"{2021 + i}-12-31", 115)),
            Dir("Disk images")
                .With(("desktop-2026-06.vhdx", 412.0), ("laptop-2025-12.vhdx", 233.0), ("old-pc-final.vhdx", 118.0)),
            Dir("Photo archive",
                [.. Enumerable.Range(2008, 14).Select(year => Events(year, 5 + year % 6, 1500 + year % 5 * 400, 10.0 + year % 3 * 3.5))]),
            Dir("Media copy", Kinds.Films, 120, 300.0),
            Dir("Documents archive", Kinds.Docs, 8400, 38.0).Into(12, i => $"{2014 + i}", 117));

    private static string Week(int i) => SampleClock.Today.AddDays(-7 * i - 3).ToString("yyyy-MM-dd");

    // --- names ----------------------------------------------------------------------------------

    private static readonly string[] WorkFolders = ["Reports", "Invoices", "Contracts", "Presentations", "Meeting notes", "Archive"];

    private static readonly string[] Repos =
    [
        "storefront-web", "inventory-api", "mobile-app", "design-system", "data-pipeline", "docs-site",
        "billing-service", "admin-dashboard", "playground",
    ];

    private static readonly string[] SourceFolders = ["components", "pages", "services", "models", "utils", "styles", "tests"];

    private static readonly string[] PackageA =
    [
        "is", "get", "to", "has", "make", "safe", "fast", "tiny", "deep", "flat", "array", "object", "string",
        "path", "color", "date", "stream", "buffer", "event", "async", "lazy", "json", "yaml", "glob", "ansi", "url",
    ];

    private static readonly string[] PackageB =
    [
        "-utils", "-core", "-parse", "-stream", "-map", "-set", "-equal", "-merge", "-clone", "-each", "-regex",
        "-escape", "-wrap", "-width", "-styles", "-plain", "-number", "-type", "-fn", "-js",
    ];

    private static readonly string[] LocalPrograms =
    [
        "Contoso Notes", "Fabrikam Chat", "Northwind Sync", "Tailspin Launcher", "Code Editor", "Python",
        "Litware Capture", "Proseware Reader",
    ];

    private static readonly string[] RoamingApps =
    [
        "Contoso", "Fabrikam", "Northwind", "Tailspin", "Litware", "Proseware", "Woodgrove", "Adventure Works",
        "Code Editor", "npm", "NuGet", "Python", "Git", "Terminal", "Media Player", "Photo Studio", "Audio Suite",
        "Backup", "Sync", "Mail", "Calendar", "Notes", "Reader", "Launcher", "Capture", "Fonts",
    ];

    private static readonly string[] ProgramFiles =
    [
        "Common Files", "dotnet", "Git", "nodejs", "PowerShell", "7-Zip", "Windows Defender", "Windows NT",
        "Windows Mail", "Windows Photo Viewer", "Internet Explorer", "Contoso Photo Studio", "Fabrikam Audio Suite",
        "Northwind Backup", "Tailspin VPN", "Litware PDF", "Woodgrove Sync", "Proseware Office", "Python313",
        "Docker", "Adventure Works Render", "Media Player", "Code Editor", "Hardware Monitor",
    ];

    private static readonly string[] ProgramFiles86 =
    [
        "Common Files", "Microsoft.NET", "Windows Defender", "Windows NT", "Internet Explorer", "Contoso Scanner",
        "Fabrikam Printer Tools", "Northwind Legacy", "Tailspin Launcher", "Litware Codec Pack", "Game Launcher",
        "Reference Assemblies", "MSBuild", "Updater",
    ];

    private static readonly string[] ProgramData =
    [
        "Microsoft", "Packages", "Contoso", "Fabrikam", "Northwind", "Tailspin", "Litware", "Proseware", "Docker",
        "Git", "Python", "USOShared", "regid.1991-06.com.microsoft", "ssh", "Hardware Monitor", "Game Launcher",
        "Updater", "Media Player",
    ];

    private static readonly string[] LogFolders =
    [
        "WMI", "Firewall", "Scm", "SQM", "Srt", "Sum", "HTTPERR", "setupcln", "Fax", "AIT", "CloudFiles", "MoSetup",
        "Networking", "WUDF",
    ];

    private static readonly string[] WindowsLogFolders =
    [
        "CBS", "DISM", "WindowsUpdate", "MoSetup", "NetSetup", "SIH", "waasmedic", "DPX", "MeasuredBoot",
        "SystemRestore", "WinREAgent", "HomeGroup", "Dosvc", "PBR", "SettingSync", "Telephony",
    ];

    private static readonly string[] DotNetFolders = ["Framework", "Framework64", "assembly", "authman", "Diagnostics", "Shared"];

    private static readonly string[] AssemblyFolders = ["GAC", "GAC_32", "GAC_64", "GAC_MSIL", "NativeImages_v4.0.30319_64"];

    private static readonly string[] Languages =
    [
        "en", "fr", "de", "es", "it", "pt-BR", "pl", "ru", "ja", "ko", "zh-Hans", "zh-Hant",
    ];

    private static readonly string[] EngineFolders =
    [
        "Shaders", "Plugins", "Config", "Content", "Extras", "Fonts", "Icons", "Slate", "Internationalization",
        "Redist", "ThirdParty", "Audio", "Physics", "Animation", "Rendering", "Networking", "Platform", "Tools",
    ];

    private static readonly string[] EventNames =
    [
        "Birthday", "Hiking", "Beach", "City break", "Wedding", "Garden", "Christmas", "New Year", "Road trip",
        "Camping", "Family visit", "Museum", "Snow day", "Festival", "Lake house", "Cycling",
    ];

    private static readonly string[] Artists =
    [
        "Amber Coast", "Velvet Static", "Quiet Harbor", "Neon Orchard", "Slow Tide", "Copper Sky", "Paper Lanterns",
        "Northern Rooms", "Glass Garden", "Low Sun",
    ];

    private static readonly string[] Albums =
    [
        " - First Light", " - Night Drive", " - Small Hours", " - Field Notes", " - Open Water", " - Live Sessions",
    ];

    private static readonly string[] Shows =
    [
        "Harbor Street", "Signal Lost", "Paper Cities", "The Long Road", "Northern Lights", "Glass Garden",
        "Night Shift", "Second Summer", "Cold Harbor", "The Orchard", "Low Tide", "Station Nine", "Open Water",
        "Quiet Hours",
    ];

    private static readonly string[] Publishers =
    [
        "Contoso", "Fabrikam", "Northwind", "Tailspin", "Litware", "Proseware", "Woodgrove", "AdventureWorks",
    ];

    private static readonly string[] StoreApps =
    [
        "Notes", "Mail", "Photos", "Calendar", "Weather", "Maps", "Music", "Camera", "Clock", "Calculator",
        "Terminal", "Paint", "Recorder", "Store", "Reader", "Widgets", "Feedback",
    ];

    private static readonly string[] ComponentA =
    [
        "shell", "network", "audio", "video", "storage", "printing", "security", "update", "input", "display",
        "bluetooth", "wlan", "usb", "power", "fonts", "search", "media", "sensors", "backup", "appmodel", "kernel",
        "directx", "speech", "ime", "smartcard", "biometrics", "virtualization", "deployment", "diagnostics",
    ];

    private static readonly string[] ComponentB =
    [
        "core", "client", "service", "provider", "driver", "ui", "api", "runtime", "host", "extension", "resources",
        "manifest", "common", "legacy", "onecore", "events", "adm", "mof", "library",
    ];

    private static readonly string[] DriverA =
    [
        "net", "usb", "hid", "aud", "disp", "stor", "bth", "prn", "cam", "wlan", "nvme", "acpi", "mouse", "kbd", "tpm", "gfx",
    ];

    private static readonly string[] DriverB = ["wtw", "xhc", "i2c", "hda", "kmd", "ahci", "le", "ms", "uvc", "ax", "port", "ec"];
}
