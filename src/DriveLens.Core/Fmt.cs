using System.Globalization;

namespace DriveLens.Core;

/// <summary>Number, size and time formatting shared by every view.</summary>
public static class Fmt
{
    private static readonly string[] BinaryUnits = ["bytes", "KB", "MB", "GB", "TB", "PB"];
    private static readonly string[] DecimalUnits = ["bytes", "kB", "MB", "GB", "TB", "PB"];

    /// <summary>File sizes the way Windows shows them: 1 KB = 1,024 bytes.</summary>
    public static string Bytes(long bytes) => Scale(bytes, 1024, BinaryUnits);

    /// <summary>Drive-maker units (1 TB = 10¹² bytes), used for lifetime read/write totals.</summary>
    public static string BytesDecimal(double bytes) => Scale(bytes, 1000, DecimalUnits);

    private static string Scale(double value, double step, string[] units)
    {
        if (value < 0) value = 0;
        int unit = 0;
        while (value >= step && unit < units.Length - 1)
        {
            value /= step;
            unit++;
        }
        // Rounding 1023.6 up would print "1,024 KB"; move to the next unit instead.
        if (unit > 0 && Math.Round(value) >= step && unit < units.Length - 1)
        {
            value /= step;
            unit++;
        }
        var culture = CultureInfo.CurrentCulture;
        string number = unit == 0 ? value.ToString("N0", culture)
            : value < 10 ? value.ToString("N2", culture)
            : value < 100 ? value.ToString("N1", culture)
            : value.ToString("N0", culture);
        return number + " " + units[unit];
    }

    public static string Count(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    public static string Percent(double fraction)
    {
        if (double.IsNaN(fraction) || fraction <= 0) return "0%";
        double percent = fraction * 100;
        if (percent < 0.1) return "<0.1%";
        return percent < 10
            ? percent.ToString("N1", CultureInfo.CurrentCulture) + "%"
            : percent.ToString("N0", CultureInfo.CurrentCulture) + "%";
    }

    public static string Date(long fileTimeUtc)
    {
        if (fileTimeUtc <= 0) return "";
        try
        {
            return DateTime.FromFileTimeUtc(fileTimeUtc).ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return "";
        }
    }

    public static string DateTimeLong(long fileTimeUtc)
    {
        if (fileTimeUtc <= 0) return "";
        try
        {
            return DateTime.FromFileTimeUtc(fileTimeUtc).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return "";
        }
    }

    public static string Duration(TimeSpan time)
    {
        if (time.TotalSeconds < 1) return $"{time.TotalMilliseconds:N0} ms";
        if (time.TotalSeconds < 60) return $"{time.TotalSeconds:N1} s";
        if (time.TotalMinutes < 60) return $"{(int)time.TotalMinutes} min {time.Seconds} s";
        return $"{(int)time.TotalHours} h {time.Minutes} min";
    }

    /// <summary>Power-on hours with a human-scale equivalent.</summary>
    public static string HoursSpan(long hours)
    {
        if (hours < 48) return hours == 1 ? "1 hour" : $"{hours} hours";
        double days = hours / 24d;
        if (days < 365) return $"{days:N0} days";
        return $"{days / 365.25:N1} years";
    }
}
