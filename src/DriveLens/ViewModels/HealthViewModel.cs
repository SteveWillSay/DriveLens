using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using DriveLens.Core;
using DriveLens.Core.Platform;
using DriveLens.Core.Sample;
using DriveLens.Core.Smart;
using DriveLens.Infrastructure;

namespace DriveLens.ViewModels;

public sealed record Tile(string Label, string Value, string Hint, string Tone);

public sealed record Fact(string Label, string Value);

public sealed record AttributeRow(string Id, string Name, string Current, string Worst, string Threshold, string Raw, string Tone);

/// <summary>One physical disk, phrased for display.</summary>
public sealed class DiskVm
{
    public DiskVm(DiskReport report)
    {
        Report = report;
        Number = report.Number;
        Title = report.Model;
        VolumesText = string.Join("  ", report.Volumes);

        string kind = report.BusName == "Unknown" ? "" : report.BusName;
        string media = report.MediaName;
        KindText = string.Join(" ", new[] { Fmt.Bytes(report.SizeBytes), kind, media }.Where(s => s.Length > 0));

        HealthKey = report.Health.ToString();
        HealthText = report.Health switch
        {
            HealthLevel.Good => "Good",
            HealthLevel.Caution => "Caution",
            HealthLevel.Bad => "Bad",
            _ => "Not available",
        };
        Verdict = report.Health switch
        {
            HealthLevel.Good => report.Source == SmartSource.None
                ? "The drive reports no predicted failure."
                : "No problems reported.",
            HealthLevel.Caution => "Worth keeping an eye on. Make sure anything important on this drive is backed up.",
            HealthLevel.Bad => "This drive is showing signs of failure. Back up its data now and plan to replace it.",
            _ => "Health data couldn't be read from this drive.",
        };
        Findings = report.Findings.ToList();

        if (report.TemperatureC is int temperature)
        {
            TemperatureText = temperature.ToString(CultureInfo.CurrentCulture);
            bool spinning = report.Media == MediaKind.Hdd;
            TemperatureTone = temperature >= (spinning ? 55 : 70) ? "Bad"
                : temperature >= (spinning ? 48 : 60) ? "Caution"
                : "Plain";
        }

        OfferElevation = report.NeedsAdmin && !Privileges.IsElevated;
        Note = report.Note ?? "";
        IsNvme = report.Source == SmartSource.Nvme;
        IsAta = report.Source is SmartSource.AtaFull or SmartSource.AtaLimited;
        AttributesTitle = IsNvme ? "NVMe health log" : "SMART attributes";

        Tiles = BuildTiles(report);
        Facts = BuildFacts(report);
        Attributes = report.Attributes.Select(a => new AttributeRow(
            a.Id, a.Name,
            a.Current?.ToString(CultureInfo.CurrentCulture) ?? "",
            a.Worst?.ToString(CultureInfo.CurrentCulture) ?? "",
            a.Threshold?.ToString(CultureInfo.CurrentCulture) ?? "",
            a.Raw, a.Level.ToString())).ToList();
    }

    public DiskReport Report { get; }
    public int Number { get; }
    public string Title { get; }
    public string VolumesText { get; }
    public bool HasVolumes => VolumesText.Length > 0;
    public string KindText { get; }

    public string HealthKey { get; }
    public string HealthText { get; }
    public string Verdict { get; }
    public IReadOnlyList<string> Findings { get; }
    public bool HasFindings => Findings.Count > 0;

    public string TemperatureText { get; } = "";
    public string TemperatureTone { get; } = "Plain";
    public bool HasTemperature => TemperatureText.Length > 0;
    public string CardTemperature => HasTemperature ? TemperatureText + " °C" : "";

    public string Note { get; }
    public bool HasNote => Note.Length > 0;
    public bool OfferElevation { get; }

    public bool IsNvme { get; }
    public bool IsAta { get; }
    public bool HasAttributes => Attributes.Count > 0;
    public string AttributesTitle { get; }

    public IReadOnlyList<Tile> Tiles { get; }
    public bool HasTiles => Tiles.Count > 0;
    public IReadOnlyList<Fact> Facts { get; }
    public IReadOnlyList<AttributeRow> Attributes { get; }

    private static List<Tile> BuildTiles(DiskReport r)
    {
        var tiles = new List<Tile>();
        if (r.Source == SmartSource.None) return tiles;

        if (r.LifeRemainingPercent is int life)
        {
            tiles.Add(new Tile("Life remaining", life + "%", "of rated write endurance",
                life < 10 ? "Caution" : "Plain"));
        }
        if (r.PowerOnHours is long hours)
            tiles.Add(new Tile("Powered on", Fmt.Count(hours) + " h", "about " + Fmt.HoursSpan(hours), "Plain"));
        if (r.PowerCycles is long cycles)
            tiles.Add(new Tile("Power cycles", Fmt.Count(cycles), "times switched on", "Plain"));
        if (r.BytesWritten is double written)
            tiles.Add(new Tile("Total written", Fmt.BytesDecimal(written), "over the drive's life", "Plain"));
        if (r.BytesRead is double read)
            tiles.Add(new Tile("Total read", Fmt.BytesDecimal(read), "over the drive's life", "Plain"));

        if (r.Source == SmartSource.Nvme)
        {
            if (r.AvailableSparePercent is int spare)
            {
                bool low = r.SpareThresholdPercent is int limit && limit > 0 && spare <= limit;
                tiles.Add(new Tile("Spare capacity", spare + "%",
                    r.SpareThresholdPercent is int t ? $"warning below {t}%" : "", low ? "Bad" : "Plain"));
            }
            if (r.UnsafeShutdowns is long unsafeCount)
                tiles.Add(new Tile("Unsafe shutdowns", Fmt.Count(unsafeCount), "power lost without warning", "Plain"));
            if (r.MediaErrors is long mediaErrors)
                tiles.Add(new Tile("Media errors", Fmt.Count(mediaErrors), "data integrity failures",
                    mediaErrors > 0 ? "Caution" : "Plain"));
        }
        else
        {
            if (r.ReallocatedSectors is long reallocated)
                tiles.Add(new Tile("Reallocated sectors", Fmt.Count(reallocated), "bad sectors swapped out",
                    reallocated > 0 ? "Caution" : "Plain"));
            if (r.PendingSectors is long pending)
                tiles.Add(new Tile("Pending sectors", Fmt.Count(pending), "waiting to be remapped",
                    pending > 0 ? "Caution" : "Plain"));
            if (r.UncorrectableSectors is long uncorrectable)
                tiles.Add(new Tile("Uncorrectable sectors", Fmt.Count(uncorrectable), "couldn't be recovered",
                    uncorrectable > 0 ? "Caution" : "Plain"));
        }
        return tiles;
    }

    private static List<Fact> BuildFacts(DiskReport r)
    {
        var facts = new List<Fact>();
        if (r.Serial.Length > 0) facts.Add(new Fact("Serial number", r.Serial));
        if (r.Firmware.Length > 0) facts.Add(new Fact("Firmware", r.Firmware));
        facts.Add(new Fact("Connection", r.BusName));
        if (r.Media != MediaKind.Unknown)
        {
            string type = r.MediaName;
            if (r.RotationRpm is int rpm) type += $", {Fmt.Count(rpm)} rpm";
            facts.Add(new Fact("Type", type));
        }
        if (r.SizeBytes > 0)
            facts.Add(new Fact("Capacity", $"{Fmt.Bytes(r.SizeBytes)} ({Fmt.Count(r.SizeBytes)} bytes)"));
        facts.Add(new Fact("Volumes", r.Volumes.Count > 0 ? string.Join(", ", r.Volumes) : "None with a drive letter"));
        facts.Add(new Fact("Windows disk number", r.Number.ToString(CultureInfo.CurrentCulture)));
        return facts;
    }
}

/// <summary>The Drive health screen.</summary>
public sealed class HealthViewModel : ObservableObject
{
    private readonly DispatcherTimer _timer;
    private DiskVm? _selected;
    private bool _isLoading;
    private bool _isActive;
    private bool _loadedOnce;
    private string _updatedText = "";

    public HealthViewModel()
    {
        // Temperatures drift, so keep the readout fresh while the screen is open.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += (_, _) => _ = RefreshAsync();
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => !_isLoading);
    }

    public ObservableCollection<DiskVm> Disks { get; } = new();
    public RelayCommand RefreshCommand { get; }

    public DiskVm? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            Raise(nameof(HasSelection));
        }
    }

    public bool HasSelection => _selected != null;

    public bool IsLoading
    {
        get => _isLoading;
        private set => Set(ref _isLoading, value);
    }

    public bool LoadedOnce
    {
        get => _loadedOnce;
        private set
        {
            if (Set(ref _loadedOnce, value)) Raise(nameof(ShowEmpty));
        }
    }

    public bool ShowEmpty => _loadedOnce && Disks.Count == 0;

    public string UpdatedText
    {
        get => _updatedText;
        private set => Set(ref _updatedText, value);
    }

    /// <summary>True while the screen is showing; pauses the refresh timer otherwise.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            if (value)
            {
                _timer.Start();
                _ = RefreshAsync();
            }
            else
            {
                _timer.Stop();
            }
        }
    }

    public async Task RefreshAsync()
    {
        if (_isLoading) return;
        IsLoading = true;
        try
        {
            List<DiskReport> reports = await Task.Run(() => SampleData.Enabled ? SampleData.Disks() : DiskReader.ReadAll());
            int? keep = _selected?.Number;

            Disks.Clear();
            foreach (var report in reports
                         .OrderBy(r => r.Volumes.Count == 0)
                         .ThenBy(r => r.Volumes.FirstOrDefault(), StringComparer.OrdinalIgnoreCase)
                         .ThenBy(r => r.Number))
            {
                Disks.Add(new DiskVm(report));
            }

            Selected = Disks.FirstOrDefault(d => d.Number == keep) ?? Disks.FirstOrDefault();
            UpdatedText = SampleData.Enabled
                ? "Sample data"
                : "Updated " + DateTime.Now.ToString("T", CultureInfo.CurrentCulture);
        }
        catch (Exception ex)
        {
            UpdatedText = "Couldn't read disks: " + ex.Message;
        }
        finally
        {
            IsLoading = false;
            LoadedOnce = true;
            Raise(nameof(ShowEmpty));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
}
