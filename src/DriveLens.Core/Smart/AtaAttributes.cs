using System.Globalization;

namespace DriveLens.Core.Smart;

/// <summary>Names and raw-value formatting for ATA SMART attribute ids.</summary>
internal static class AtaAttributes
{
    private static readonly Dictionary<byte, string> Names = new()
    {
        [1] = "Read error rate",
        [2] = "Throughput performance",
        [3] = "Spin-up time",
        [4] = "Start/stop count",
        [5] = "Reallocated sectors",
        [6] = "Read channel margin",
        [7] = "Seek error rate",
        [8] = "Seek time performance",
        [9] = "Power-on hours",
        [10] = "Spin retry count",
        [11] = "Recalibration retries",
        [12] = "Power cycle count",
        [13] = "Soft read error rate",
        [18] = "Head health",
        [22] = "Helium level",
        [23] = "Helium condition (lower)",
        [24] = "Helium condition (upper)",
        [160] = "Uncorrectable sectors (offline)",
        [161] = "Valid spare blocks",
        [163] = "Initial invalid blocks",
        [164] = "Total erase count",
        [165] = "Maximum erase count",
        [166] = "Minimum erase count",
        [167] = "Average erase count",
        [168] = "Maximum erase count of spec",
        [169] = "Remaining life",
        [170] = "Available reserved space",
        [171] = "Program fail count",
        [172] = "Erase fail count",
        [173] = "Wear leveling count",
        [174] = "Unexpected power loss count",
        [175] = "Program fail count (chip)",
        [176] = "Erase fail count (chip)",
        [177] = "Wear leveling count",
        [178] = "Used reserved blocks (chip)",
        [179] = "Used reserved blocks (total)",
        [180] = "Unused reserved blocks",
        [181] = "Program fail count (total)",
        [182] = "Erase fail count (total)",
        [183] = "Runtime bad blocks",
        [184] = "End-to-end errors",
        [187] = "Reported uncorrectable errors",
        [188] = "Command timeouts",
        [189] = "High fly writes",
        [190] = "Airflow temperature",
        [191] = "G-sense error rate",
        [192] = "Unsafe shutdown count",
        [193] = "Load/unload cycle count",
        [194] = "Temperature",
        [195] = "Hardware ECC recovered",
        [196] = "Reallocation events",
        [197] = "Pending sectors",
        [198] = "Uncorrectable sectors",
        [199] = "Interface CRC errors",
        [200] = "Write error rate",
        [201] = "Soft read error rate",
        [202] = "Lifetime remaining",
        [203] = "Run-out cancel",
        [204] = "Soft ECC corrections",
        [205] = "Thermal asperity rate",
        [206] = "Flying height",
        [207] = "Spin high current",
        [209] = "Offline seek performance",
        [210] = "Successful RAIN recoveries",
        [211] = "Vibration during write",
        [212] = "Shock during write",
        [220] = "Disk shift",
        [221] = "G-sense error rate",
        [222] = "Loaded hours",
        [223] = "Load/unload retries",
        [224] = "Load friction",
        [225] = "Load/unload cycle count",
        [226] = "Load-in time",
        [227] = "Torque amplification count",
        [228] = "Power-off retract cycles",
        [230] = "Drive life protection status",
        [231] = "SSD life left",
        [232] = "Endurance remaining",
        [233] = "Media wearout indicator",
        [234] = "Average/maximum erase count",
        [235] = "Power-loss recovery count",
        [240] = "Head flying hours",
        [241] = "Total host writes",
        [242] = "Total host reads",
        [243] = "Total host writes (expanded)",
        [244] = "Total host reads (expanded)",
        [245] = "Remaining rated write endurance",
        [246] = "Total host sector writes",
        [247] = "Host program page count",
        [248] = "Background program page count",
        [249] = "NAND writes",
        [250] = "Read error retry rate",
        [251] = "Minimum spares remaining",
        [252] = "Newly added bad flash blocks",
        [254] = "Free-fall protection events",
    };

    /// <summary>Attributes whose raw value is a plain count that reads best as a number.</summary>
    private static readonly HashSet<byte> PlainCounters =
    [
        4, 5, 10, 11, 12, 160, 161, 163, 164, 165, 166, 167, 171, 172, 174, 175, 176, 178, 179, 180,
        181, 182, 183, 184, 187, 191, 192, 193, 196, 197, 198, 199, 210, 223, 225, 228, 235, 241, 242,
        246, 247, 248, 249, 252, 254,
    ];

    public static string Name(byte id) => Names.TryGetValue(id, out var name) ? name : "Vendor-specific attribute";

    public static string FormatRaw(byte id, ulong raw, CultureInfo culture)
    {
        switch (id)
        {
            case 190 or 194:
                ulong celsius = raw & 0xFF;
                return celsius is > 0 and < 125 ? $"{celsius} °C" : Hex(raw);
            case 9 or 240:
                return (raw & 0xFFFFFFFF).ToString("N0", culture) + " h";
            case 188:
                return (raw & 0xFFFF).ToString("N0", culture);
            default:
                return PlainCounters.Contains(id) ? raw.ToString("N0", culture) : Hex(raw);
        }
    }

    private static string Hex(ulong raw) => raw.ToString("X12");
}
