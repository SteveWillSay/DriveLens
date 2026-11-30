using System.IO;
using System.Text.Json;

namespace DriveLens.Infrastructure;

/// <summary>The handful of preferences remembered between runs.</summary>
public sealed class Settings
{
    /// <summary>"dark", "light", or null to follow Windows.</summary>
    public string? Theme { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }

    /// <summary>Whether the treemap pane is shown next to the folder list.</summary>
    public bool ShowMap { get; set; } = true;

    /// <summary>When set, nothing is written back to disk (the sample-data mode uses this).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Transient { get; init; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveLens", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception)
        {
            // A damaged settings file just means defaults.
        }
        return new Settings();
    }

    public void Save()
    {
        if (Transient) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception)
        {
            // Preferences are a convenience; never fail the app over them.
        }
    }
}
