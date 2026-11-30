using DriveLens.Core.Scan;

namespace DriveLens.Core.Sample;

/// <summary>A small repeatable random source, so the sample data is the same on every run.</summary>
internal struct Rng
{
    private ulong _state;

    public Rng(ulong seed) => _state = seed * 0x9E3779B97F4A7C15UL + 0x632BE59BD9B4E019UL;

    public ulong Next()
    {
        ulong z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>0 up to, but not including, 1.</summary>
    public double Unit() => (Next() >> 11) * (1.0 / (1UL << 53));

    /// <summary>A bell-curve value centred on 0.</summary>
    public double Gauss()
    {
        double u = 1.0 - Unit();
        double v = Unit();
        return Math.Sqrt(-2.0 * Math.Log(u)) * Math.Cos(2.0 * Math.PI * v);
    }
}

internal static class SampleClock
{
    public const long TicksPerDay = 864_000_000_000L;

    public static readonly DateTime Today = DateTime.UtcNow.Date;

    /// <summary>"Now" as a Windows FILETIME, fixed for the life of the process.</summary>
    public static readonly long Now = DateTime.UtcNow.ToFileTimeUtc();
}

/// <summary>Names a file from its position in the folder; the extension is added afterwards.</summary>
internal delegate string Namer(int index, DirNode folder);

/// <summary>
/// One sort of file a folder can hold: how common it is, and how big it tends to be next to
/// the other sorts in the same folder.
/// </summary>
internal sealed record Kind(string Extension, double Weight, double Scale, Namer Name);

/// <summary>The mix of files found in one sort of folder.</summary>
internal sealed class Profile
{
    private readonly Kind[] _kinds;
    private readonly double[] _upTo;

    /// <param name="spread">How uneven file sizes are: 0.3 is "all much the same", 1.5 is "a few giants".</param>
    /// <param name="ageDays">How far back the oldest files go.</param>
    public Profile(double spread, int ageDays, params Kind[] kinds)
    {
        Spread = spread;
        AgeDays = ageDays;
        _kinds = kinds;
        _upTo = new double[kinds.Length];
        double total = 0;
        for (int i = 0; i < kinds.Length; i++) _upTo[i] = total += kinds[i].Weight;
    }

    public double Spread { get; }
    public int AgeDays { get; }

    public Kind Pick(ref Rng rng)
    {
        double x = rng.Unit() * _upTo[^1];
        for (int i = 0; i < _upTo.Length; i++)
        {
            if (x < _upTo[i]) return _kinds[i];
        }
        return _kinds[^1];
    }
}

internal readonly record struct SampleFile(string? Name, string Extension, long Size, long Allocated, long LastWrite);

/// <summary>
/// Everything needed to produce the files of one sample folder. Any single file can be worked
/// out from its index alone, so nothing is stored per file.
/// </summary>
internal sealed class FilePlan
{
    private const long Cluster = 4096;

    public required Profile? Profile { get; init; }
    public required ulong Seed { get; init; }

    /// <summary>Files made up from the profile.</summary>
    public required int Count { get; init; }

    /// <summary>What those files should add up to, give or take rounding.</summary>
    public required long Bytes { get; init; }

    /// <summary>Files listed by name, ahead of the made-up ones.</summary>
    public (string Name, long Size)[] Named { get; init; } = [];

    private double _weightSum;

    public int Total => Named.Length + Count;

    public void Prepare()
    {
        double sum = 0;
        for (int i = 0; i < Count; i++) sum += Weigh(i, out _, out _);
        _weightSum = sum;
    }

    public SampleFile At(int index, DirNode folder, bool withName)
    {
        if (index < Named.Length)
        {
            var (name, size) = Named[index];
            string extension = Path.GetExtension(name).ToLowerInvariant();
            long written = SampleClock.Now - (index * 5L + 1) * (SampleClock.TicksPerDay / 24);
            return new SampleFile(name, extension, size, RoundUp(size), written);
        }

        int i = index - Named.Length;
        double weight = Weigh(i, out Kind kind, out Rng rng);
        long bytes = _weightSum > 0 ? (long)(Bytes * (weight / _weightSum)) : 0;

        // Most files are recent, with a long tail of older ones.
        double age = rng.Unit();
        age *= age;
        long lastWrite = SampleClock.Now
                         - (long)(age * Profile!.AgeDays * SampleClock.TicksPerDay)
                         - (long)(rng.Unit() * SampleClock.TicksPerDay);

        return new SampleFile(withName ? kind.Name(i, folder) + kind.Extension : null,
            kind.Extension, bytes, RoundUp(bytes), lastWrite);
    }

    private double Weigh(int i, out Kind kind, out Rng rng)
    {
        rng = new Rng(Seed ^ ((ulong)i + 1) * 0xD6E8FEB86659FD93UL);
        kind = Profile!.Pick(ref rng);
        return kind.Scale * Math.Exp(Profile.Spread * rng.Gauss());
    }

    private static long RoundUp(long size) => size <= 0 ? 0 : (size + Cluster - 1) / Cluster * Cluster;
}

internal static class Names
{
    public static ulong Hash(string text)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in text)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    /// <summary>A small number that differs from folder to folder, so their file names differ too.</summary>
    public static int Salt(DirNode folder) => (int)(Hash(folder.Name) % 9973);

    /// <summary>
    /// Joins one word from each list. Every index gives a different pair until the lists run
    /// out, after which a counter is added.
    /// </summary>
    public static string Pair(string[] first, string[] second, int index, int salt)
    {
        int total = first.Length * second.Length;
        int j = (int)(((long)index * 7919 + salt) % total);
        string text = first[j % first.Length] + second[j / first.Length];
        int round = index / total;
        return round == 0 ? text : $"{text} ({round + 1})";
    }

    /// <summary>Eight hex digits, different for every index.</summary>
    public static string Hex(int index, int salt) =>
        unchecked((uint)index * 2654435761u + (uint)salt * 40503u + 0x5bd1e995u).ToString("x8");

    public static readonly string[] SysA =
    [
        "win", "ms", "sys", "net", "dx", "usb", "hid", "wlan", "bth", "gfx", "aud", "vid", "stor", "prn", "sec",
        "crypt", "shell", "app", "ui", "core", "dev", "pwr", "loc", "time", "font", "ime", "media", "sensor",
    ];

    public static readonly string[] SysB =
    [
        "api", "core", "svc", "host", "ext", "res", "mgr", "cfg", "util", "base", "proxy", "ux", "drv", "cpl",
        "eng", "lib", "mon", "prov", "sync", "task", "data", "plat",
    ];

    public static readonly string[] AppA =
    [
        "app", "main", "render", "plugin", "update", "helper", "launcher", "crash", "locale", "theme", "codec",
        "script", "asset", "shader", "font", "icon", "sound", "model", "layout", "runtime", "bridge", "vendor",
    ];

    public static readonly string[] AppB =
    [
        "", "_core", "_x64", "_res", "_gpu", "_ui", "_host", "_v2", "_min", "_data", "_en", "_api", "_ext", "_rt",
    ];

    public static readonly string[] CodeA =
    [
        "index", "main", "app", "utils", "config", "api", "router", "model", "view", "store", "service", "helpers",
        "types", "client", "server", "auth", "cache", "db", "logger", "schema", "parser", "render", "state", "hooks",
    ];

    public static readonly string[] CodeB = ["", ".test", ".spec", ".min", ".generated", "-old", ".d", ".mock", "2"];

    public static readonly string[] DocA =
    [
        "Invoice", "Report", "Budget", "Meeting notes", "Proposal", "Contract", "Timesheet", "Plan", "Summary",
        "Letter", "Checklist", "Agenda", "Receipt", "Statement", "Schedule", "Minutes", "Handbook", "Quote",
    ];

    public static readonly string[] DeckA =
    [
        "Presentation", "Pitch deck", "Roadmap", "Training", "Workshop", "Kickoff", "Quarterly review", "Town hall",
    ];

    public static readonly string[] DocB =
    [
        " 2024-11", " 2025-01", " 2025-03", " 2025-06", " 2025-09", " 2026-01", " 2026-04", " 2026-09", " Q1", " Q2",
        " Q3", " Q4", " v2", " v3", " final", " draft", " (signed)", " - copy", " notes", " review",
    ];

    public static readonly string[] SongA =
    [
        "Midnight", "Paper", "Golden", "Northern", "Summer", "Static", "Glass", "Silver", "Quiet", "Electric",
        "Hollow", "Velvet", "Open", "Slow", "Bright", "Distant",
    ];

    public static readonly string[] SongB =
    [
        " River", " Lights", " Echo", " Signal", " Harbor", " Rooms", " Highway", " Morning", " Machines", " Weather",
        " Letters", " Skyline", " Garden", " Tide",
    ];

    public static readonly string[] FilmA =
    [
        "The Last", "Midnight", "Paper", "Northern", "Silent", "Golden", "Broken", "Distant", "Electric", "Winter",
        "Crimson", "Hidden", "Second", "Wild", "Empty", "Lost",
    ];

    public static readonly string[] FilmB =
    [
        " Harbor", " Signal", " Orchard", " Lights", " Garden", " Tide", " Road", " Station", " Kingdom", " Letters",
        " Engine", " Coast", " Summer", " Frontier",
    ];

    public static readonly string[] ToolA =
    [
        "photo-editor", "media-player", "backup-tool", "driver-pack", "notes-app", "screen-recorder", "pdf-reader",
        "font-pack", "sync-client", "disk-utility", "vpn-client", "audio-tools", "model-viewer", "sdk-tools",
        "benchmark", "firmware-update",
    ];

    public static readonly string[] ToolB =
    [
        "-setup-1.4.2", "-2.0.1-x64", "-installer", "-win64-3.11", "-latest", "-portable-5.2", "-7.1.0", "-setup",
    ];

    public static readonly string[] ImageA = ["wallpaper", "diagram", "logo", "banner", "mockup", "chart", "floorplan", "map"];
    public static readonly string[] ImageB = ["-01", "-02", "-final", "-4k", "-dark", "-v2", "-print", "-small"];

    public static readonly string[] Isos =
    [
        "ubuntu-24.04.1-desktop-amd64", "debian-12.8.0-amd64-netinst", "fedora-workstation-41-x86_64",
        "windows-11-recovery", "linuxmint-22-cinnamon-64bit", "memtest-usb", "rescue-disk-2026.03",
        "openwrt-23.05-x86-64",
    ];

    public static readonly string[] FontA =
    [
        "arial", "calibri", "cambria", "consola", "georgia", "tahoma", "verdana", "times", "cour", "segoeui",
        "trebuc", "comic", "impact", "lucida", "palatino", "candara", "corbel", "constan", "bahnschrift", "gadugi",
    ];

    public static readonly string[] FontB = ["", "b", "i", "z", "l", "sb", "bd", "bi", "-light", "-semibold", "-black"];

    public static readonly string[] LogA =
    [
        "setupact", "setuperr", "cbs", "dism", "update", "install", "diagnostic", "service", "boot", "shutdown",
        "network", "power", "storage", "driver", "session", "telemetry",
    ];

    public static readonly string[] LogB = ["", "_1", "_2", "_old", ".001", ".002", "-2026-10", "-2026-11", "-prev", ".bak"];

    public static string Wrapped(string[] list, int index, int salt)
    {
        string text = list[(index + salt) % list.Length];
        int round = index / list.Length;
        return round == 0 ? text : $"{text} ({round + 1})";
    }

    /// <summary>The season number at the end of a folder name such as "Season 3".</summary>
    public static int Trailing(string text)
    {
        int end = text.Length, start = end;
        while (start > 0 && char.IsAsciiDigit(text[start - 1])) start--;
        return start < end && int.TryParse(text.AsSpan(start, end - start), out int n) ? n : 1;
    }
}

/// <summary>The sorts of folder the sample drives are made of.</summary>
internal static class Kinds
{
    private static int Photo(int i, DirNode f) => 1000 + (Names.Salt(f) * 7 + i) % 9000;

    public static readonly Profile Video = new(0.7, 900,
        new Kind(".mp4", 6, 1.0, static (i, f) => $"{f.Name} {i + 1:00}"),
        new Kind(".mkv", 2, 2.2, static (i, f) => $"{f.Name} {i + 1:00}"),
        new Kind(".mov", 1, 1.6, static (i, f) => $"{f.Name} {i + 1:00}"));

    public static readonly Profile Films = new(0.45, 3000,
        new Kind(".mkv", 5, 1.0, static (i, f) => $"{Names.Pair(Names.FilmA, Names.FilmB, i, Names.Salt(f))} ({1984 + (i * 7 + Names.Salt(f)) % 42})"),
        new Kind(".mp4", 3, 0.6, static (i, f) => $"{Names.Pair(Names.FilmA, Names.FilmB, i, Names.Salt(f))} ({1984 + (i * 7 + Names.Salt(f)) % 42})"));

    public static readonly Profile Episodes = new(0.3, 2000,
        new Kind(".mkv", 1, 1.0, static (i, f) => $"{f.Parent?.Name ?? f.Name} S{Names.Trailing(f.Name):00}E{i + 1:00}"));

    public static readonly Profile Photos = new(0.5, 1100,
        new Kind(".jpg", 20, 1.0, static (i, f) => $"IMG_{Photo(i, f):0000}"),
        new Kind(".heic", 5, 0.55, static (i, f) => $"IMG_{Photo(i, f):0000}"),
        new Kind(".png", 2, 0.7, static (i, f) => $"IMG_{Photo(i, f):0000}"),
        new Kind(".nef", 3, 5.5, static (i, f) => $"DSC_{Photo(i, f):0000}"),
        new Kind(".mp4", 1, 22, static (i, f) => $"VID_{Photo(i, f):0000}"));

    public static readonly Profile Screens = new(0.6, 700,
        new Kind(".png", 1, 1.0, static (i, _) =>
            $"Screenshot {SampleClock.Today.AddDays(-i * 2 - 1):yyyy-MM-dd} {i * 37 % 24:00}{i * 53 % 60:00}{i * 11 % 60:00}"));

    public static readonly Profile Music = new(0.35, 2500,
        new Kind(".flac", 5, 4.5, static (i, f) => $"{i + 1:00} {Names.Pair(Names.SongA, Names.SongB, i, Names.Salt(f))}"),
        new Kind(".mp3", 8, 1.0, static (i, f) => $"{i + 1:00} {Names.Pair(Names.SongA, Names.SongB, i, Names.Salt(f))}"),
        new Kind(".m4a", 2, 1.1, static (i, f) => $"{i + 1:00} {Names.Pair(Names.SongA, Names.SongB, i, Names.Salt(f))}"));

    public static readonly Profile Docs = new(1.2, 1500,
        new Kind(".pdf", 6, 3.0, static (i, f) => Names.Pair(Names.DocA, Names.DocB, i, Names.Salt(f))),
        new Kind(".docx", 6, 0.4, static (i, f) => Names.Pair(Names.DocA, Names.DocB, i, Names.Salt(f))),
        new Kind(".xlsx", 4, 0.3, static (i, f) => Names.Pair(Names.DocA, Names.DocB, i, Names.Salt(f))),
        new Kind(".pptx", 2, 7.0, static (i, f) => Names.Pair(Names.DeckA, Names.DocB, i, Names.Salt(f))),
        new Kind(".txt", 2, 0.01, static (i, f) => Names.Pair(Names.DocA, Names.DocB, i, Names.Salt(f))),
        new Kind(".csv", 1, 0.6, static (i, f) => Names.Pair(Names.DocA, Names.DocB, i, Names.Salt(f))));

    public static readonly Profile Scans = new(0.4, 2000,
        new Kind(".pdf", 5, 1.0, static (i, f) => $"Scan_{SampleClock.Today.AddDays(-i * 5 - Names.Salt(f) % 7):yyyyMMdd}"),
        new Kind(".jpg", 2, 0.8, static (i, f) => $"Scan_{SampleClock.Today.AddDays(-i * 5 - Names.Salt(f) % 7):yyyyMMdd}"));

    public static readonly Profile Downloads = new(1.3, 600,
        new Kind(".exe", 5, 3.0, static (i, f) => Names.Pair(Names.ToolA, Names.ToolB, i, Names.Salt(f))),
        new Kind(".msi", 2, 4.0, static (i, f) => Names.Pair(Names.ToolA, Names.ToolB, i, Names.Salt(f))),
        new Kind(".zip", 5, 4.0, static (i, f) => Names.Pair(Names.ToolA, Names.ToolB, i, Names.Salt(f))),
        new Kind(".7z", 1, 6.0, static (i, f) => Names.Pair(Names.ToolA, Names.ToolB, i, Names.Salt(f))),
        new Kind(".iso", 1, 90, static (i, f) => Names.Wrapped(Names.Isos, i, Names.Salt(f))),
        new Kind(".pdf", 5, 0.2, static (i, f) => Names.Pair(Names.DocA, Names.DocB, i, Names.Salt(f))),
        new Kind(".png", 2, 0.05, static (i, f) => Names.Pair(Names.ImageA, Names.ImageB, i, Names.Salt(f))),
        new Kind(".mp4", 1, 25, static (i, f) => Names.Pair(Names.ImageA, Names.ImageB, i, Names.Salt(f))));

    public static readonly Profile Code = new(1.4, 700,
        new Kind(".ts", 8, 1.0, static (i, f) => Names.Pair(Names.CodeA, Names.CodeB, i, Names.Salt(f))),
        new Kind(".js", 8, 1.2, static (i, f) => Names.Pair(Names.CodeA, Names.CodeB, i, Names.Salt(f))),
        new Kind(".json", 6, 0.9, static (i, f) => Names.Pair(Names.CodeA, Names.CodeB, i, Names.Salt(f))),
        new Kind(".cs", 6, 1.0, static (i, f) => Names.Pair(Names.CodeA, Names.CodeB, i, Names.Salt(f))),
        new Kind(".css", 2, 0.8, static (i, f) => Names.Pair(Names.CodeA, Names.CodeB, i, Names.Salt(f))),
        new Kind(".md", 1, 0.6, static (i, f) => Names.Pair(Names.CodeA, Names.CodeB, i, Names.Salt(f))),
        new Kind(".map", 2, 9.0, static (i, f) => Names.Pair(Names.CodeA, Names.CodeB, i, Names.Salt(f))),
        new Kind(".png", 1, 6.0, static (i, f) => Names.Pair(Names.CodeA, Names.CodeB, i, Names.Salt(f))));

    public static readonly Profile Sys = new(1.6, 1300,
        new Kind(".dll", 40, 1.0, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".exe", 6, 1.6, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".sys", 4, 1.1, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".mui", 14, 0.06, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f)) + ".dll"),
        new Kind(".manifest", 8, 0.01, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".cat", 5, 0.05, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".inf", 3, 0.03, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".dat", 2, 3.0, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))));

    public static readonly Profile Driver = new(1.2, 900,
        new Kind(".sys", 4, 1.0, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".dll", 5, 1.3, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".inf", 2, 0.02, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".cat", 2, 0.03, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".bin", 1, 4.0, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))),
        new Kind(".exe", 1, 1.5, static (i, f) => Names.Pair(Names.SysA, Names.SysB, i, Names.Salt(f))));

    public static readonly Profile App = new(1.5, 800,
        new Kind(".dll", 20, 1.0, static (i, f) => Names.Pair(Names.AppA, Names.AppB, i, Names.Salt(f))),
        new Kind(".exe", 3, 3.0, static (i, f) => Names.Pair(Names.AppA, Names.AppB, i, Names.Salt(f))),
        new Kind(".pak", 2, 9.0, static (i, f) => Names.Pair(Names.AppA, Names.AppB, i, Names.Salt(f))),
        new Kind(".dat", 3, 5.0, static (i, f) => Names.Pair(Names.AppA, Names.AppB, i, Names.Salt(f))),
        new Kind(".bin", 2, 10, static (i, f) => Names.Pair(Names.AppA, Names.AppB, i, Names.Salt(f))),
        new Kind(".json", 5, 0.02, static (i, f) => Names.Pair(Names.AppA, Names.AppB, i, Names.Salt(f))),
        new Kind(".xml", 3, 0.02, static (i, f) => Names.Pair(Names.AppA, Names.AppB, i, Names.Salt(f))),
        new Kind(".png", 6, 0.05, static (i, f) => Names.Pair(Names.AppA, Names.AppB, i, Names.Salt(f))));

    public static readonly Profile Game = new(0.6, 500,
        new Kind(".pak", 6, 1.0, static (i, _) => $"pakchunk{i}-Windows"),
        new Kind(".bank", 2, 0.2, static (i, f) => $"audio_{Names.Hex(i, Names.Salt(f))}"),
        new Kind(".mp4", 1, 0.4, static (i, _) => $"cinematic_{i + 1:00}"));

    public static readonly Profile Cache = new(1.8, 200,
        new Kind("", 8, 1.0, static (i, f) => $"f_{Names.Hex(i, Names.Salt(f))}"),
        new Kind(".dat", 5, 1.5, static (i, f) => Names.Hex(i, Names.Salt(f))),
        new Kind(".tmp", 3, 0.6, static (i, f) => Names.Hex(i, Names.Salt(f))),
        new Kind(".log", 3, 0.3, static (i, f) => Names.Hex(i, Names.Salt(f))),
        new Kind(".json", 5, 0.05, static (i, f) => Names.Hex(i, Names.Salt(f))),
        new Kind(".db", 1, 8.0, static (i, f) => Names.Hex(i, Names.Salt(f))),
        new Kind(".sqlite", 1, 10, static (i, f) => Names.Hex(i, Names.Salt(f))));

    public static readonly Profile Installers = new(0.9, 1200,
        new Kind(".msi", 5, 1.0, static (i, f) => Names.Hex(i, Names.Salt(f))[..6]),
        new Kind(".msp", 6, 1.4, static (i, f) => Names.Hex(i, Names.Salt(f))[..6]));

    public static readonly Profile Fonts = new(0.5, 2000,
        new Kind(".ttf", 10, 1.0, static (i, f) => Names.Pair(Names.FontA, Names.FontB, i, Names.Salt(f))),
        new Kind(".otf", 2, 0.8, static (i, f) => Names.Pair(Names.FontA, Names.FontB, i, Names.Salt(f))));

    public static readonly Profile Logs = new(1.4, 300,
        new Kind(".log", 6, 1.0, static (i, f) => Names.Pair(Names.LogA, Names.LogB, i, Names.Salt(f))),
        new Kind(".etl", 3, 4.0, static (i, f) => Names.Pair(Names.LogA, Names.LogB, i, Names.Salt(f))),
        new Kind(".txt", 1, 0.2, static (i, f) => Names.Pair(Names.LogA, Names.LogB, i, Names.Salt(f))));

    public static readonly Profile Dumps = new(0.8, 120,
        new Kind(".dmp", 1, 1.0, static (i, f) => $"{Names.Pair(Names.AppA, Names.AppB, i, Names.Salt(f))}.exe.{1000 + i * 137}"));

    public static readonly Profile Backup = new(0.5, 400,
        new Kind(".zip", 4, 1.0, static (i, f) => $"backup-{f.Name}-{i + 1:00}"),
        new Kind(".7z", 2, 0.9, static (i, f) => $"backup-{f.Name}-{i + 1:00}"),
        new Kind(".bak", 2, 1.6, static (i, f) => $"backup-{f.Name}-{i + 1:00}"));
}
