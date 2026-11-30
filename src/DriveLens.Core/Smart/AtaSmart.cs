using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using DriveLens.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace DriveLens.Core.Smart;

/// <summary>
/// Reads SMART attributes from SATA/ATA drives, including ones behind USB adapters that
/// speak the standard SCSI-to-ATA translation.
/// </summary>
internal static class AtaSmart
{
    private const byte CommandSmart = 0xB0;
    private const byte CommandIdentify = 0xEC;
    private const byte FeatureReadAttributes = 0xD0;
    private const byte FeatureReadThresholds = 0xD1;

    private delegate byte[]? Transport(SafeFileHandle handle, byte command, byte feature);

    public static void Read(string path, SafeFileHandle queryHandle, DiskReport report)
    {
        using (var handle = Device.Open(path, Device.ReadWrite))
        {
            if (handle.IsInvalid)
            {
                report.NeedsAdmin = !Privileges.IsElevated;
            }
            else
            {
                foreach (Transport transport in (Transport[])[SmartIoctl, AtaPassThrough, ScsiAtaTranslation])
                {
                    byte[]? attributes = transport(handle, CommandSmart, FeatureReadAttributes);
                    if (attributes == null || !LooksLikeAttributes(attributes)) continue;

                    byte[]? thresholds = transport(handle, CommandSmart, FeatureReadThresholds);
                    byte[]? identify = transport(handle, CommandIdentify, 0);
                    if (identify != null) ApplyIdentify(identify, report);
                    Parse(attributes, thresholds, report);
                    report.Source = SmartSource.AtaFull;
                    return;
                }
                report.Note = report.Bus == BusKind.Usb
                    ? "This drive's USB adapter doesn't pass SMART commands through."
                    : "This drive didn't answer SMART commands.";
            }
        }

        // Without administrator rights Windows still answers a failure-prediction query, and
        // for ATA drives the reply carries the attribute table (minus the thresholds).
        byte[] prediction = new byte[4 + 512];
        if (Device.Ioctl(queryHandle, Device.IOCTL_STORAGE_PREDICT_FAILURE, default, prediction, out int got) && got >= 4)
        {
            bool failing = BinaryPrimitives.ReadUInt32LittleEndian(prediction) != 0;
            byte[] attributes = prediction.AsSpan(4).ToArray();
            if (got >= 4 + 362 && LooksLikeAttributes(attributes))
            {
                Parse(attributes, null, report);
                report.Source = SmartSource.AtaLimited;
                report.Note = report.NeedsAdmin
                    ? "Showing the attributes Windows shares with standard accounts. Failure thresholds need administrator rights."
                    : null;
            }
            if (failing)
            {
                report.Health = HealthLevel.Bad;
                report.Findings.Insert(0, "Windows reports this drive is predicting its own failure.");
            }
            else if (report.Source == SmartSource.None)
            {
                // No attributes, but the drive's own pass/fail verdict is still worth showing.
                report.Health = HealthLevel.Good;
                report.Note = report.NeedsAdmin
                    ? "The drive reports no predicted failure. Detailed SMART attributes need administrator rights."
                    : "The drive reports no predicted failure, but doesn't expose detailed attributes.";
            }
        }
        else if (report.Source == SmartSource.None && report.NeedsAdmin)
        {
            report.Note = "Windows only lets administrators read SMART data from this drive.";
        }
    }

    // --- transports ---------------------------------------------------------------------

    /// <summary>The classic SMART_RCV_DRIVE_DATA call, handled by the Windows disk driver.</summary>
    private static byte[]? SmartIoctl(SafeFileHandle handle, byte command, byte feature)
    {
        // SENDCMDINPARAMS (32 bytes before the buffer), SENDCMDOUTPARAMS (16 bytes before the buffer).
        Span<byte> input = stackalloc byte[32];
        byte[] output = new byte[16 + 512];
        BinaryPrimitives.WriteUInt32LittleEndian(input, 512);
        input[4] = feature;
        input[5] = 1;                                           // sector count
        input[6] = 1;                                           // sector number
        input[7] = command == CommandSmart ? (byte)0x4F : (byte)0;
        input[8] = command == CommandSmart ? (byte)0xC2 : (byte)0;
        input[9] = 0xA0;                                        // drive/head
        input[10] = command;
        if (!Device.Ioctl(handle, Device.SMART_RCV_DRIVE_DATA, input, output, out int got) || got < 16 + 512) return null;
        if (output[4] != 0) return null;                        // DRIVERSTATUS.bDriverError
        return output.AsSpan(16, 512).ToArray();
    }

    /// <summary>IOCTL_ATA_PASS_THROUGH, for controllers whose driver skips the classic call.</summary>
    private static byte[]? AtaPassThrough(SafeFileHandle handle, byte command, byte feature)
    {
        const int header = 48;                                  // sizeof(ATA_PASS_THROUGH_EX) on x64
        byte[] buffer = new byte[header + 512];
        var s = buffer.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(s, header);            // Length
        BinaryPrimitives.WriteUInt16LittleEndian(s[2..], 0x01 | 0x02);  // DRDY required | data in
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..], 512);          // DataTransferLength
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], 5);           // TimeOutValue (seconds)
        BinaryPrimitives.WriteUInt64LittleEndian(s[24..], header);      // DataBufferOffset
        s[40] = feature;
        s[41] = 1;
        s[42] = 1;
        s[43] = command == CommandSmart ? (byte)0x4F : (byte)0;
        s[44] = command == CommandSmart ? (byte)0xC2 : (byte)0;
        s[45] = 0xA0;
        s[46] = command;
        if (!Device.Ioctl(handle, Device.IOCTL_ATA_PASS_THROUGH, buffer, buffer, out int got) || got < header + 512) return null;
        if ((s[46] & 0x01) != 0) return null;                   // status register: error bit
        return s.Slice(header, 512).ToArray();
    }

    /// <summary>ATA PASS-THROUGH (12) wrapped in a SCSI command — how USB-SATA bridges are reached.</summary>
    private static byte[]? ScsiAtaTranslation(SafeFileHandle handle, byte command, byte feature)
    {
        const int header = 56;                                  // sizeof(SCSI_PASS_THROUGH) on x64
        const int senseLength = 32;
        const int dataOffset = header + senseLength;
        byte[] buffer = new byte[dataOffset + 512];
        var s = buffer.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(s, header);            // Length
        s[6] = 12;                                                      // CdbLength
        s[7] = senseLength;                                             // SenseInfoLength
        s[8] = 1;                                                       // SCSI_IOCTL_DATA_IN
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], 512);         // DataTransferLength
        BinaryPrimitives.WriteUInt32LittleEndian(s[16..], 5);           // TimeOutValue (seconds)
        BinaryPrimitives.WriteUInt64LittleEndian(s[24..], dataOffset);  // DataBufferOffset
        BinaryPrimitives.WriteUInt32LittleEndian(s[32..], header);      // SenseInfoOffset
        var cdb = s.Slice(36, 16);
        cdb[0] = 0xA1;                                          // ATA PASS-THROUGH (12)
        cdb[1] = 4 << 1;                                        // protocol: PIO data-in
        cdb[2] = 0x0E;                                          // from device, block count in sector-count field
        cdb[3] = feature;
        cdb[4] = 1;
        cdb[5] = 1;
        cdb[6] = command == CommandSmart ? (byte)0x4F : (byte)0;
        cdb[7] = command == CommandSmart ? (byte)0xC2 : (byte)0;
        cdb[8] = 0xA0;
        cdb[9] = command;
        if (!Device.Ioctl(handle, Device.IOCTL_SCSI_PASS_THROUGH, buffer, buffer, out int got) || got < dataOffset) return null;
        if (s[2] != 0) return null;                             // ScsiStatus: anything but GOOD
        return s.Slice(dataOffset, 512).ToArray();
    }

    // --- parsing ------------------------------------------------------------------------

    private static bool LooksLikeAttributes(byte[] data)
    {
        if (data.Length < 362) return false;
        Span<bool> seen = stackalloc bool[256];
        int count = 0;
        for (int i = 0; i < 30; i++)
        {
            byte id = data[2 + i * 12];
            if (id == 0) continue;
            if (seen[id]) return false;                         // a real table never repeats an id
            seen[id] = true;
            count++;
        }
        return count >= 3;
    }

    internal static void ApplyIdentify(byte[] identify, DiskReport report)
    {
        string serial = AtaString(identify, 20, 20);
        string firmware = AtaString(identify, 46, 8);
        string model = AtaString(identify, 54, 40);
        if (serial.Length > 0) report.Serial = serial;
        if (firmware.Length > 0) report.Firmware = firmware;
        if (model.Length > 0) report.Model = model;

        int rotation = BinaryPrimitives.ReadUInt16LittleEndian(identify.AsSpan(434));   // word 217
        if (rotation == 1)
        {
            report.Media = MediaKind.Ssd;
        }
        else if (rotation is >= 0x0401 and < 0xFFFF)
        {
            report.Media = MediaKind.Hdd;
            report.RotationRpm = rotation;
        }
    }

    /// <summary>ATA strings store each pair of characters swapped.</summary>
    private static string AtaString(byte[] data, int offset, int length)
    {
        var sb = new StringBuilder(length);
        for (int i = 0; i + 1 < length; i += 2)
        {
            sb.Append((char)data[offset + i + 1]);
            sb.Append((char)data[offset + i]);
        }
        return DiskReader.CleanText(sb.ToString());
    }

    internal static void Parse(byte[] data, byte[]? thresholdData, DiskReport r)
    {
        var thresholds = new Dictionary<byte, byte>();
        if (thresholdData != null && thresholdData.Length >= 362)
        {
            for (int i = 0; i < 30; i++)
            {
                byte id = thresholdData[2 + i * 12];
                if (id != 0) thresholds[id] = thresholdData[2 + i * 12 + 1];
            }
        }

        var raws = new Dictionary<byte, ulong>();
        var currents = new Dictionary<byte, byte>();
        var culture = CultureInfo.CurrentCulture;
        HealthLevel overall = HealthLevel.Good;
        r.Attributes.Clear();

        for (int i = 0; i < 30; i++)
        {
            int offset = 2 + i * 12;
            byte id = data[offset];
            if (id == 0) continue;

            bool preFail = (data[offset + 1] & 0x01) != 0;
            byte current = data[offset + 3];
            byte worst = data[offset + 4];
            ulong raw = 0;
            for (int b = 5; b >= 0; b--) raw = (raw << 8) | data[offset + 5 + b];
            raws[id] = raw;
            currents[id] = current;

            int? threshold = thresholds.TryGetValue(id, out byte t) ? t : null;
            string name = AtaAttributes.Name(id);
            HealthLevel level = HealthLevel.Good;

            if (threshold is > 0 && current <= threshold && current != 0)
            {
                level = preFail ? HealthLevel.Bad : HealthLevel.Caution;
                r.Findings.Add(preFail
                    ? $"{name} has reached its failure threshold ({current} ≤ {threshold})."
                    : $"{name} is at or below its advisory threshold ({current} ≤ {threshold}).");
            }
            else if (id is 5 or 197 or 198 && (raw & 0xFFFFFFFF) > 0)
            {
                level = HealthLevel.Caution;
                ulong count = raw & 0xFFFFFFFF;
                r.Findings.Add(id switch
                {
                    5 => $"{count.ToString("N0", culture)} sectors have been reallocated.",
                    197 => $"{count.ToString("N0", culture)} sectors are waiting to be reallocated.",
                    _ => $"{count.ToString("N0", culture)} sectors could not be corrected.",
                });
            }

            if (level > overall) overall = level;

            r.Attributes.Add(new SmartAttribute
            {
                Id = id.ToString("X2"),
                Name = name,
                Current = current,
                Worst = worst,
                Threshold = threshold,
                Raw = AtaAttributes.FormatRaw(id, raw, culture),
                Level = level,
            });
        }

        // Headline numbers.
        if (raws.TryGetValue(194, out ulong temp) && (temp & 0xFF) is > 0 and < 125) r.TemperatureC = (int)(temp & 0xFF);
        else if (raws.TryGetValue(190, out temp) && (temp & 0xFF) is > 0 and < 125) r.TemperatureC = (int)(temp & 0xFF);

        if (raws.TryGetValue(9, out ulong hours)) r.PowerOnHours = (long)(hours & 0xFFFFFFFF);
        if (raws.TryGetValue(12, out ulong cycles)) r.PowerCycles = (long)(cycles & 0xFFFFFFFF);
        if (raws.TryGetValue(5, out ulong reallocated)) r.ReallocatedSectors = (long)(reallocated & 0xFFFFFFFF);
        if (raws.TryGetValue(197, out ulong pending)) r.PendingSectors = (long)(pending & 0xFFFFFFFF);
        if (raws.TryGetValue(198, out ulong uncorrectable)) r.UncorrectableSectors = (long)(uncorrectable & 0xFFFFFFFF);

        if (r.Media == MediaKind.Unknown)
        {
            if (raws.ContainsKey(3) || raws.ContainsKey(10) || raws.ContainsKey(7)) r.Media = MediaKind.Hdd;
            else if (raws.ContainsKey(177) || raws.ContainsKey(231) || raws.ContainsKey(233) || raws.ContainsKey(169)) r.Media = MediaKind.Ssd;
        }

        if (raws.TryGetValue(241, out ulong written)) r.BytesWritten = HostBytes(written, r);
        if (raws.TryGetValue(242, out ulong read)) r.BytesRead = HostBytes(read, r);

        if (r.Media == MediaKind.Ssd)
        {
            // Vendors publish remaining life under different ids; all of these count down from 100.
            foreach (byte id in (ReadOnlySpan<byte>)[231, 169, 202, 233, 177, 173])
            {
                if (currents.TryGetValue(id, out byte value) && value is > 0 and <= 100)
                {
                    r.LifeRemainingPercent = value;
                    break;
                }
            }
            if (r.LifeRemainingPercent is < 10)
            {
                if (overall < HealthLevel.Caution) overall = HealthLevel.Caution;
                r.Findings.Add($"About {r.LifeRemainingPercent}% of the drive's rated life remains.");
            }
        }

        r.Health = overall;
    }

    /// <summary>
    /// Attribute 241/242 is "LBAs written/read" on most drives but some count in bigger units.
    /// </summary>
    private static double? HostBytes(ulong raw, DiskReport r)
    {
        if (raw == 0) return null;
        if (r.Model.Contains("INTEL", StringComparison.OrdinalIgnoreCase)) return raw * 32d * 1024 * 1024;
        // Under 1 GiB worth of sectors on a drive that has been running: the unit is GiB.
        if (raw < (1UL << 21)) return raw * 1024d * 1024 * 1024;
        return raw * 512d;
    }
}

/// <summary>Last-step adjustments that apply whatever the drive type.</summary>
internal static class HealthRules
{
    public static void Evaluate(DiskReport report)
    {
        if (report.Source == SmartSource.None && report.Health != HealthLevel.Bad && report.Findings.Count == 0
            && report.Note?.StartsWith("The drive reports no predicted failure", StringComparison.Ordinal) != true)
        {
            report.Health = HealthLevel.Unknown;
        }
    }
}
