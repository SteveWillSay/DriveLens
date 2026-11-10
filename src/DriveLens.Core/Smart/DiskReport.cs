namespace DriveLens.Core.Smart;

public enum BusKind
{
    Unknown,
    Nvme,
    Sata,
    Ata,
    Usb,
    Scsi,
    Sas,
    Raid,
    Sd,
    Mmc,
    Virtual,
    StorageSpaces,
    Other,
}

public enum MediaKind
{
    Unknown,
    Ssd,
    Hdd,
}

public enum HealthLevel
{
    Unknown,
    Good,
    Caution,
    Bad,
}

public enum SmartSource
{
    /// <summary>No SMART data could be read.</summary>
    None,
    /// <summary>NVMe health log.</summary>
    Nvme,
    /// <summary>ATA attributes with thresholds (read with administrator rights).</summary>
    AtaFull,
    /// <summary>ATA attributes without thresholds (what Windows hands out without administrator rights).</summary>
    AtaLimited,
}

public sealed class SmartAttribute
{
    /// <summary>Two-digit hex id, as other SMART tools show it.</summary>
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int? Current { get; init; }
    public int? Worst { get; init; }
    public int? Threshold { get; init; }
    public string Raw { get; init; } = "";
    public HealthLevel Level { get; init; } = HealthLevel.Good;
}

/// <summary>Everything known about one physical disk at the moment it was read.</summary>
public sealed class DiskReport
{
    public int Number { get; init; }
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Firmware { get; set; } = "";
    public BusKind Bus { get; set; }
    public MediaKind Media { get; set; }
    public bool Removable { get; set; }
    public long SizeBytes { get; set; }
    public int? RotationRpm { get; set; }
    public List<string> Volumes { get; } = new();

    public SmartSource Source { get; set; }
    public HealthLevel Health { get; set; } = HealthLevel.Unknown;

    /// <summary>Plain-language reasons behind a Caution or Bad verdict.</summary>
    public List<string> Findings { get; } = new();

    /// <summary>Why data is missing or partial, when it is.</summary>
    public string? Note { get; set; }

    /// <summary>Restarting as administrator would reveal more about this disk.</summary>
    public bool NeedsAdmin { get; set; }

    public int? TemperatureC { get; set; }
    public long? PowerOnHours { get; set; }
    public long? PowerCycles { get; set; }
    public double? BytesWritten { get; set; }
    public double? BytesRead { get; set; }

    /// <summary>Estimated remaining life for SSDs, 0–100.</summary>
    public int? LifeRemainingPercent { get; set; }

    // NVMe
    public int? AvailableSparePercent { get; set; }
    public int? SpareThresholdPercent { get; set; }
    public long? UnsafeShutdowns { get; set; }
    public long? MediaErrors { get; set; }

    // ATA
    public long? ReallocatedSectors { get; set; }
    public long? PendingSectors { get; set; }
    public long? UncorrectableSectors { get; set; }

    public List<SmartAttribute> Attributes { get; } = new();

    public string BusName => Bus switch
    {
        BusKind.Nvme => "NVMe",
        BusKind.Sata => "SATA",
        BusKind.Ata => "ATA",
        BusKind.Usb => "USB",
        BusKind.Scsi => "SCSI",
        BusKind.Sas => "SAS",
        BusKind.Raid => "RAID",
        BusKind.Sd => "SD",
        BusKind.Mmc => "MMC",
        BusKind.Virtual => "Virtual",
        BusKind.StorageSpaces => "Storage Spaces",
        _ => "Unknown",
    };

    public string MediaName => Media switch
    {
        MediaKind.Ssd => "SSD",
        MediaKind.Hdd => "Hard disk",
        _ => "",
    };
}
