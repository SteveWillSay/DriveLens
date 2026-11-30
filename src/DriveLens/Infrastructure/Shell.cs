using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using DriveLens.Core.Sample;

namespace DriveLens.Infrastructure;

/// <summary>Hand-offs to Windows: Explorer, the clipboard, the Properties sheet.</summary>
public static class Shell
{
    /// <summary>Opens a folder in File Explorer, or opens the parent folder with a file selected.</summary>
    public static void ShowInExplorer(string path, bool isFile)
    {
        if (IsSample()) return;
        try
        {
            string arguments = isFile ? $"/select,\"{path}\"" : $"\"{path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Notify("File Explorer couldn't be opened.\n\n" + ex.Message);
        }
    }

    public static void CopyText(string text)
    {
        // The clipboard is a shared resource; another app may hold it for a moment.
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return;
            }
            catch (COMException)
            {
                Thread.Sleep(40);
            }
        }
    }

    public static void ShowProperties(string path)
    {
        if (IsSample()) return;
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            lpVerb = "properties",
            lpFile = path,
            nShow = 5,
            fMask = 0x0000000C, // SEE_MASK_INVOKEIDLIST
        };
        if (!ShellExecuteEx(ref info))
            Notify("Windows couldn't show properties for:\n" + path);
    }

    public static bool Exists(string path, bool isFile) => isFile ? File.Exists(path) : Directory.Exists(path);

    /// <summary>Sample paths are made up, so there is nothing for Windows to open.</summary>
    private static bool IsSample()
    {
        if (!SampleData.Enabled) return false;
        Notify("This is sample data, so there is no real file or folder to open.");
        return true;
    }

    private static void Notify(string message) =>
        MessageBox.Show(Application.Current?.MainWindow!, message, "DriveLens", MessageBoxButton.OK,
            MessageBoxImage.Information);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public nint hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
        public int nShow;
        public nint hInstApp;
        public nint lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
        public nint hkeyClass;
        public uint dwHotKey;
        public nint hIcon;
        public nint hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);
}
