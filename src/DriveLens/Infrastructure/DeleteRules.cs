using System.IO;

namespace DriveLens.Infrastructure;

/// <summary>Which folders DriveLens refuses to delete, and which ones deserve a stronger warning.</summary>
internal static class DeleteRules
{
    private static readonly HashSet<string> Protected = BuildProtected();
    private static readonly string[] SystemAreas = BuildSystemAreas();

    /// <summary>Folder names that are off limits wherever they sit directly under a drive root.</summary>
    private static readonly HashSet<string> ProtectedRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "Recovery", "$WinREAgent",
    };

    /// <summary>
    /// Returns a plain-language reason when a path must not be deleted from here, or null if it may be.
    /// </summary>
    public static string? WhyProtected(string path)
    {
        string normalized = Normalize(path);
        string? root = Path.GetPathRoot(normalized + "\\");
        if (root != null && string.Equals(Normalize(root), normalized, StringComparison.OrdinalIgnoreCase))
            return "This is a whole drive. DriveLens doesn't delete drives.";

        if (Protected.Contains(normalized))
            return "Windows or your user account depends on this folder, so DriveLens won't delete it. You can still delete things inside it.";

        string? parent = Path.GetDirectoryName(normalized);
        if (parent != null && root != null && string.Equals(Normalize(parent), Normalize(root), StringComparison.OrdinalIgnoreCase) &&
            ProtectedRootNames.Contains(Path.GetFileName(normalized)))
            return "This is a Windows system folder, so DriveLens won't delete it.";

        return null;
    }

    /// <summary>True for anything inside Windows, Program Files or ProgramData.</summary>
    public static bool IsInSystemArea(string path)
    {
        string normalized = Normalize(path);
        foreach (string area in SystemAreas)
        {
            if (normalized.Length > area.Length && normalized[area.Length] == '\\' &&
                normalized.StartsWith(area, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string Normalize(string path) => path.TrimEnd('\\', '/');

    private static HashSet<string> BuildProtected()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path)) set.Add(Normalize(path));
        }

        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.Windows, Environment.SpecialFolder.System,
                     Environment.SpecialFolder.SystemX86, Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonProgramFiles,
                     Environment.SpecialFolder.CommonProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
                     Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Desktop,
                     Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                     Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic,
                     Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.StartMenu,
                     Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.Fonts,
                 })
        {
            Add(Environment.GetFolderPath(folder));
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0)
        {
            Add(Path.GetDirectoryName(profile));                 // C:\Users
            Add(Path.Combine(profile, "Downloads"));
            Add(Path.Combine(profile, "AppData"));
            Add(Path.Combine(profile, "OneDrive"));
        }
        Add(Environment.GetEnvironmentVariable("ProgramW6432"));
        Add(Environment.GetEnvironmentVariable("PUBLIC"));
        return set;
    }

    private static string[] BuildSystemAreas()
    {
        var areas = new List<string>();
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
                 })
        {
            string path = Environment.GetFolderPath(folder);
            if (path.Length > 0) areas.Add(Normalize(path));
        }
        string? programs64 = Environment.GetEnvironmentVariable("ProgramW6432");
        if (!string.IsNullOrEmpty(programs64)) areas.Add(Normalize(programs64));
        return areas.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
