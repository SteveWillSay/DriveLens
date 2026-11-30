using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DriveLens.Core.Smart;

/// <summary>Reads the NVMe SMART / Health Information log through the Windows storage stack.</summary>
internal static class NvmeSmart
{
    private const int StorageAdapterProtocolSpecificProperty = 49;
    private const int StorageDeviceProtocolSpecificProperty = 50;
    private const int ProtocolTypeNvme = 3;
    private const int NVMeDataTypeIdentify = 1;
    private const int NVMeDataTypeLogPage = 2;
    private const int IdentifyController = 1;
    private const int HealthLogPage = 2;

    // STORAGE_PROPERTY_QUERY header (8) + STORAGE_PROTOCOL_SPECIFIC_DATA (40). The reply uses
    // the same 48-byte prefix, so the payload sits at the same offset both ways.
    private const int HeaderSize = 48;

    public static bool Read(SafeFileHandle handle, DiskReport report)
    {
        byte[]? log = Query(handle, StorageDeviceProtocolSpecificProperty, NVMeDataTypeLogPage, HealthLogPage, 0, 512)
                      ?? Query(handle, StorageDeviceProtocolSpecificProperty, NVMeDataTypeLogPage, HealthLogPage, 0xFFFFFFFF, 512);
        if (log == null) return false;

        byte[]? identify = Query(handle, StorageAdapterProtocolSpecificProperty, NVMeDataTypeIdentify, IdentifyController, 0, 4096);
        if (identify != null)
        {
            string serial = DiskReader.CleanText(Encoding.ASCII.GetString(identify, 4, 20));
            string model = DiskReader.CleanText(Encoding.ASCII.GetString(identify, 24, 40));
            string firmware = DiskReader.CleanText(Encoding.ASCII.GetString(identify, 64, 8));
            if (serial.Length > 0) report.Serial = serial;
            if (model.Length > 0) report.Model = model;
            if (firmware.Length > 0) report.Firmware = firmware;
        }

        Parse(log, report);
        report.Source = SmartSource.Nvme;
        return true;
    }

    private static byte[]? Query(SafeFileHandle handle, int propertyId, int dataType, uint requestValue, uint subValue, int dataLength)
    {
        byte[] buffer = new byte[HeaderSize + dataLength];
        var span = buffer.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(span, propertyId);            // PropertyId
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 0);                // PropertyStandardQuery
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], ProtocolTypeNvme); // ProtocolType
        BinaryPrimitives.WriteInt32LittleEndian(span[12..], dataType);        // DataType
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], requestValue);   // ProtocolDataRequestValue
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], subValue);       // ProtocolDataRequestSubValue
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], 40);              // ProtocolDataOffset
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], dataLength);      // ProtocolDataLength

        if (!Device.Ioctl(handle, Device.IOCTL_STORAGE_QUERY_PROPERTY, buffer, buffer, out int got)) return null;
        if (got < HeaderSize) return null;

        int offset = 8 + BinaryPrimitives.ReadInt32LittleEndian(span[24..]);
        int length = BinaryPrimitives.ReadInt32LittleEndian(span[28..]);
        if (offset < HeaderSize || length < dataLength || offset + dataLength > buffer.Length) return null;

        byte[] data = buffer.AsSpan(offset, dataLength).ToArray();
        return data.AsSpan().IndexOfAnyExcept((byte)0) < 0 ? null : data;
    }

    internal static void Parse(byte[] log, DiskReport r)
    {
        var s = log.AsSpan();
        byte warning = s[0];
        int kelvin = BinaryPrimitives.ReadUInt16LittleEndian(s[1..]);
        int spare = s[3];
        int spareThreshold = s[4];
        int used = s[5];
        UInt128 unitsRead = BinaryPrimitives.ReadUInt128LittleEndian(s[32..]);
        UInt128 unitsWritten = BinaryPrimitives.ReadUInt128LittleEndian(s[48..]);
        UInt128 readCommands = BinaryPrimitives.ReadUInt128LittleEndian(s[64..]);
        UInt128 writeCommands = BinaryPrimitives.ReadUInt128LittleEndian(s[80..]);
        UInt128 busyMinutes = BinaryPrimitives.ReadUInt128LittleEndian(s[96..]);
        UInt128 powerCycles = BinaryPrimitives.ReadUInt128LittleEndian(s[112..]);
        UInt128 powerOnHours = BinaryPrimitives.ReadUInt128LittleEndian(s[128..]);
        UInt128 unsafeShutdowns = BinaryPrimitives.ReadUInt128LittleEndian(s[144..]);
        UInt128 mediaErrors = BinaryPrimitives.ReadUInt128LittleEndian(s[160..]);
        UInt128 errorEntries = BinaryPrimitives.ReadUInt128LittleEndian(s[176..]);
        uint warnTempMinutes = BinaryPrimitives.ReadUInt32LittleEndian(s[192..]);
        uint critTempMinutes = BinaryPrimitives.ReadUInt32LittleEndian(s[196..]);

        if (kelvin > 0) r.TemperatureC = kelvin - 273;
        r.AvailableSparePercent = spare;
        r.SpareThresholdPercent = spareThreshold;
        r.LifeRemainingPercent = Math.Clamp(100 - used, 0, 100);
        r.PowerOnHours = Clamp(powerOnHours);
        r.PowerCycles = Clamp(powerCycles);
        r.UnsafeShutdowns = Clamp(unsafeShutdowns);
        r.MediaErrors = Clamp(mediaErrors);
        // One data unit is 1,000 512-byte blocks.
        r.BytesRead = (double)unitsRead * 512_000d;
        r.BytesWritten = (double)unitsWritten * 512_000d;

        var a = r.Attributes;
        a.Clear();
        int index = 1;
        void Row(string name, string value, HealthLevel level = HealthLevel.Good) =>
            a.Add(new SmartAttribute { Id = (index++).ToString("X2"), Name = name, Raw = value, Level = level });

        Row("Critical warning", warning == 0 ? "None" : "0x" + warning.ToString("X2"),
            warning == 0 ? HealthLevel.Good : (warning & 0b1101) != 0 ? HealthLevel.Bad : HealthLevel.Caution);
        Row("Composite temperature", kelvin > 0 ? $"{kelvin - 273} °C" : "Not reported",
            (warning & 0b10) != 0 ? HealthLevel.Caution : HealthLevel.Good);
        Row("Available spare", spare + " %", spare <= spareThreshold && spareThreshold > 0 ? HealthLevel.Bad : HealthLevel.Good);
        Row("Available spare threshold", spareThreshold + " %");
        Row("Percentage used", used + " %", used >= 100 ? HealthLevel.Bad : used >= 90 ? HealthLevel.Caution : HealthLevel.Good);
        Row("Data units read", N(unitsRead));
        Row("Data units written", N(unitsWritten));
        Row("Host read commands", N(readCommands));
        Row("Host write commands", N(writeCommands));
        Row("Controller busy time", N(busyMinutes) + " min");
        Row("Power cycles", N(powerCycles));
        Row("Power-on hours", N(powerOnHours));
        Row("Unsafe shutdowns", N(unsafeShutdowns));
        Row("Media and data integrity errors", N(mediaErrors), mediaErrors > 0 ? HealthLevel.Caution : HealthLevel.Good);
        Row("Error log entries", N(errorEntries));
        Row("Time above warning temperature", warnTempMinutes.ToString("N0", CultureInfo.CurrentCulture) + " min");
        Row("Time above critical temperature", critTempMinutes.ToString("N0", CultureInfo.CurrentCulture) + " min",
            critTempMinutes > 0 ? HealthLevel.Caution : HealthLevel.Good);
        for (int i = 0; i < 8; i++)
        {
            int sensor = BinaryPrimitives.ReadUInt16LittleEndian(s[(200 + i * 2)..]);
            if (sensor > 0) Row($"Temperature sensor {i + 1}", $"{sensor - 273} °C");
        }

        // Findings that drive the overall verdict.
        if ((warning & 0b0001) != 0) r.Findings.Add("Spare capacity has fallen below the drive's own threshold.");
        if ((warning & 0b0010) != 0) r.Findings.Add("Temperature is outside the drive's safe range.");
        if ((warning & 0b0100) != 0) r.Findings.Add("The drive reports its reliability is degraded.");
        if ((warning & 0b1000) != 0) r.Findings.Add("The drive has switched to read-only mode.");
        if ((warning & 0b10000) != 0) r.Findings.Add("The volatile memory backup has failed.");
        if (mediaErrors > 0) r.Findings.Add($"{N(mediaErrors)} media or data integrity errors recorded.");
        if (used >= 100) r.Findings.Add("The drive has used all of its rated write endurance.");
        else if (used >= 90) r.Findings.Add($"{used}% of rated write endurance is used.");

        r.Health = (warning & 0b1101) != 0 || used >= 100
            ? HealthLevel.Bad
            : warning != 0 || mediaErrors > 0 || used >= 90
                ? HealthLevel.Caution
                : HealthLevel.Good;
    }

    private static long Clamp(UInt128 value) => value > long.MaxValue ? long.MaxValue : (long)value;

    private static string N(UInt128 value) => value.ToString("N0", CultureInfo.CurrentCulture);
}
