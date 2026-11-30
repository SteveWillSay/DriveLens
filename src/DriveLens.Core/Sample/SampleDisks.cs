using System.Buffers.Binary;
using DriveLens.Core.Smart;

namespace DriveLens.Core.Sample;

/// <summary>
/// Three made-up physical disks. Each is written out as the raw data a real drive would
/// return and then read by the normal parsers, so the Drive health screen shows exactly what
/// it would for real hardware.
/// </summary>
internal static class SampleDisks
{
    public static List<DiskReport> Build() => [Nvme(), SataDisk(), UsbDisk()];

    private static DiskReport Nvme()
    {
        var report = new DiskReport
        {
            Number = 0,
            Model = "Contoso NV7 Pro 1TB",
            Serial = "CN7P24061735A",
            Firmware = "NV7P0214",
            Bus = BusKind.Nvme,
            Media = MediaKind.Ssd,
            SizeBytes = 1_000_204_886_016,
        };
        report.Volumes.Add("C:");

        byte[] log = new byte[512];
        var s = log.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(s[1..], 273 + 41);      // composite temperature, kelvin
        s[3] = 100;                                                      // available spare
        s[4] = 10;                                                       // spare threshold
        s[5] = 3;                                                        // percentage used
        Put(s, 32, 44_726_562);                                          // data units read (22.9 TB)
        Put(s, 48, 35_937_500);                                          // data units written (18.4 TB)
        Put(s, 64, 512_334_871);                                         // host read commands
        Put(s, 80, 398_102_455);                                         // host write commands
        Put(s, 96, 1_947);                                               // controller busy minutes
        Put(s, 112, 1_288);                                              // power cycles
        Put(s, 128, 6_214);                                              // power-on hours
        Put(s, 144, 23);                                                 // unsafe shutdowns
        BinaryPrimitives.WriteUInt16LittleEndian(s[200..], 273 + 41);    // temperature sensor 1
        BinaryPrimitives.WriteUInt16LittleEndian(s[202..], 273 + 47);    // temperature sensor 2

        NvmeSmart.Parse(log, report);
        report.Source = SmartSource.Nvme;
        HealthRules.Evaluate(report);
        return report;

        static void Put(Span<byte> log, int offset, ulong value) =>
            BinaryPrimitives.WriteUInt128LittleEndian(log[offset..], value);
    }

    /// <summary>An ageing desktop hard disk with a few bad sectors, to show a Caution verdict.</summary>
    private static DiskReport SataDisk() => Ata(1, "D:", BusKind.Sata, 2_000_398_934_016,
        "Fabrikam DT02 2TB", "FD2T0719K4410", "DT02A630", 7200,
    [
        new(1, 0x000F, 117, 99, 6, 0x0000083A21C4),
        new(3, 0x0003, 97, 96, 0, 0),
        new(4, 0x0032, 97, 97, 20, 3_214),
        new(5, 0x0033, 100, 100, 10, 16),
        new(7, 0x000F, 86, 60, 45, 0x00001A2B3C4D),
        new(9, 0x0032, 76, 76, 0, 21_460),
        new(10, 0x0013, 100, 100, 97, 0),
        new(12, 0x0032, 97, 97, 20, 3_102),
        new(183, 0x0032, 100, 100, 0, 0),
        new(184, 0x0032, 100, 100, 99, 0),
        new(187, 0x0032, 100, 100, 0, 0),
        new(188, 0x0032, 100, 99, 0, 2),
        new(190, 0x0022, 64, 52, 40, 36),
        new(192, 0x0032, 100, 100, 0, 211),
        new(193, 0x0032, 87, 87, 0, 26_841),
        new(194, 0x0022, 36, 48, 0, 36),
        new(197, 0x0012, 100, 100, 0, 8),
        new(198, 0x0010, 100, 100, 0, 0),
        new(199, 0x003E, 200, 200, 0, 0),
        new(240, 0x0000, 100, 253, 0, 18_902),
        new(241, 0x0000, 100, 253, 0, 61_718_750_000),
        new(242, 0x0000, 100, 253, 0, 172_265_625_000),
    ]);

    /// <summary>A healthy portable hard disk in a USB enclosure.</summary>
    private static DiskReport UsbDisk() => Ata(2, "E:", BusKind.Usb, 4_000_787_030_016,
        "Northwind Portable 4TB", "NWP4T2503X0087", "0003", 5400,
    [
        new(1, 0x002F, 200, 200, 51, 0),
        new(3, 0x0027, 253, 218, 21, 0),
        new(4, 0x0032, 100, 100, 0, 412),
        new(5, 0x0033, 200, 200, 140, 0),
        new(7, 0x002E, 200, 200, 0, 0),
        new(9, 0x0032, 95, 95, 0, 4_120),
        new(10, 0x0032, 100, 100, 0, 0),
        new(11, 0x0032, 100, 100, 0, 0),
        new(12, 0x0032, 100, 100, 0, 398),
        new(192, 0x0032, 200, 200, 0, 31),
        new(193, 0x0032, 198, 198, 0, 6_904),
        new(194, 0x0022, 117, 101, 0, 33),
        new(196, 0x0032, 200, 200, 0, 0),
        new(197, 0x0032, 200, 200, 0, 0),
        new(198, 0x0030, 100, 253, 0, 0),
        new(199, 0x0032, 200, 200, 0, 0),
        new(200, 0x0008, 100, 253, 0, 0),
    ]);

    private readonly record struct SmartEntry(byte Id, ushort Flags, byte Current, byte Worst, byte Threshold, ulong Raw);

    private static DiskReport Ata(int number, string volume, BusKind bus, long sizeBytes, string model, string serial,
        string firmware, ushort rpm, SmartEntry[] table)
    {
        var report = new DiskReport { Number = number, Bus = bus, Media = MediaKind.Hdd, SizeBytes = sizeBytes };
        report.Volumes.Add(volume);

        byte[] data = new byte[512];
        byte[] thresholds = new byte[512];
        for (int i = 0; i < table.Length; i++)
        {
            SmartEntry a = table[i];
            int offset = 2 + i * 12;
            data[offset] = a.Id;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 1), a.Flags);
            data[offset + 3] = a.Current;
            data[offset + 4] = a.Worst;
            for (int b = 0; b < 6; b++) data[offset + 5 + b] = (byte)(a.Raw >> (8 * b));
            thresholds[offset] = a.Id;
            thresholds[offset + 1] = a.Threshold;
        }

        byte[] identify = new byte[512];
        PutText(identify, 20, 20, serial);
        PutText(identify, 46, 8, firmware);
        PutText(identify, 54, 40, model);
        BinaryPrimitives.WriteUInt16LittleEndian(identify.AsSpan(434), rpm);     // word 217: rotation rate

        AtaSmart.ApplyIdentify(identify, report);
        AtaSmart.Parse(data, thresholds, report);
        report.Source = SmartSource.AtaFull;
        HealthRules.Evaluate(report);
        return report;
    }

    /// <summary>ATA identify strings are space-padded and stored with each pair of characters swapped.</summary>
    private static void PutText(byte[] identify, int offset, int length, string text)
    {
        string padded = text.PadRight(length);
        for (int i = 0; i + 1 < length; i += 2)
        {
            identify[offset + i] = (byte)padded[i + 1];
            identify[offset + i + 1] = (byte)padded[i];
        }
    }
}
