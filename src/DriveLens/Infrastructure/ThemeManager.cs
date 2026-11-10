using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace DriveLens.Infrastructure;

/// <summary>Swaps the colour palette and keeps the native window frame in step with it.</summary>
public static class ThemeManager
{
    public static bool IsDark { get; private set; } = true;

    public static event Action? Changed;

    public static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value ? value == 0 : true;
        }
        catch (Exception)
        {
            return true;
        }
    }

    public static void Apply(bool dark)
    {
        var palette = new ResourceDictionary
        {
            Source = new Uri(dark ? "/DriveLens;component/Themes/Dark.xaml" : "/DriveLens;component/Themes/Light.xaml",
                UriKind.Relative),
        };
        // The palette is always the first merged dictionary; everything else refers to it dynamically.
        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count == 0) merged.Add(palette);
        else merged[0] = palette;

        IsDark = dark;
        foreach (Window window in Application.Current.Windows) ApplyFrame(window);
        Changed?.Invoke();
    }

    /// <summary>Matches the thin native border and shadow to the current palette.</summary>
    public static void ApplyFrame(Window window)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;

        int dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));

        if (Application.Current.TryFindResource("LineColor") is Color line)
        {
            int colorRef = line.R | (line.G << 8) | (line.B << 16);
            DwmSetWindowAttribute(handle, 34 /* DWMWA_BORDER_COLOR */, ref colorRef, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
