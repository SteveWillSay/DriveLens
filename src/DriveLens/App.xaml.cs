using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using DriveLens.Core.Platform;
using DriveLens.Core.Sample;
using DriveLens.Infrastructure;
using DriveLens.ViewModels;

namespace DriveLens;

public partial class App : Application
{
    public static Settings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        // --demo: show made-up drives, folders and SMART data instead of this PC's. Preferences
        // are neither read nor saved, so a demo always looks the same and leaves no trace.
        bool demo = e.Args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase));
        SampleData.Enabled = demo;

        Settings = demo ? new Settings { Transient = true } : Settings.Load();
        bool dark = Settings.Theme switch
        {
            "dark" => true,
            "light" => false,
            _ => ThemeManager.SystemPrefersDark(),
        };
        ThemeManager.Apply(dark);

        // As administrator, also allow read-only traversal of folders that deny administrators.
        Privileges.EnableBackupPrivilege();

        var viewModel = new MainViewModel();
        string? folder = null;
        bool background = false;
        for (int i = 0; i < e.Args.Length; i++)
        {
            string arg = e.Args[i];
            if (arg.Equals("--background", StringComparison.OrdinalIgnoreCase))
            {
                background = true;
                continue;
            }
            if (arg.Equals("--demo", StringComparison.OrdinalIgnoreCase)) continue;
            if (arg.Equals("--view", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                if (e.Args[++i].Equals("health", StringComparison.OrdinalIgnoreCase)) viewModel.View = AppView.Health;
            }
            else if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                // Explorer hands a drive over as C:\" when its quoting goes wrong; tidy that up.
                folder = arg.Trim().Trim('"');
                if (folder.Length == 0) folder = null;
            }
        }

        var window = new MainWindow(viewModel);
        MainWindow = window;
        // --background: open without taking the keyboard away from whatever is in use, and
        // sit behind it. Meant for automated checks and for launching from scripts.
        if (background) window.ShowActivated = false;
        window.Show();
        if (background) window.SendBehindOtherWindows();

        _ = InitializeAsync(viewModel, demo ? null : folder, selectFirst: demo);
    }

    private static async Task InitializeAsync(MainViewModel viewModel, string? folder, bool selectFirst)
    {
        await viewModel.Storage.LoadVolumesAsync();
        if (selectFirst) viewModel.Storage.Selected = viewModel.Storage.Targets.FirstOrDefault();
        if (folder == null) return;

        // A drive root given on the command line selects that drive; anything else is added as a folder.
        var volume = viewModel.Storage.Targets.FirstOrDefault(t =>
            t.IsVolume && string.Equals(t.Path.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        if (volume != null) viewModel.Storage.Selected = volume;
        else viewModel.Storage.AddFolder(folder);
    }

    /// <summary>Starts a second copy with administrator rights and closes this one.</summary>
    public static void RestartElevated(AppView view)
    {
        string? exe = Environment.ProcessPath;
        if (exe == null) return;
        try
        {
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = (view == AppView.Health ? "--view health" : "") + (SampleData.Enabled ? " --demo" : ""),
            });
        }
        catch (Win32Exception)
        {
            return;   // the user dismissed the Windows prompt; carry on as before
        }
        Current.Shutdown();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveLens");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "errors.log"), $"{DateTime.Now:u}\n{e.Exception}\n\n");
        }
        catch (Exception)
        {
            // Logging is best effort.
        }

        MessageBox.Show(
            "Something went wrong and the last action didn't finish.\n\n" + e.Exception.Message,
            "DriveLens", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
