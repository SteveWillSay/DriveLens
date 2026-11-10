using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DriveLens.Infrastructure;
using DriveLens.ViewModels;

namespace DriveLens;

public partial class MainWindow : Window
{
    private const int WM_DEVICECHANGE = 0x0219;

    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _deviceDebounce;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;

        var settings = App.Settings;
        if (settings.Width >= MinWidth && settings.Height >= MinHeight)
        {
            Width = Math.Min(settings.Width, SystemParameters.VirtualScreenWidth);
            Height = Math.Min(settings.Height, SystemParameters.VirtualScreenHeight);
        }
        if (settings.Maximized) WindowState = WindowState.Maximized;

        // Plugging a drive in fires a burst of notifications; act once they settle.
        _deviceDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _deviceDebounce.Tick += (_, _) =>
        {
            _deviceDebounce.Stop();
            _viewModel.OnDevicesChanged();
        };

        StateChanged += (_, _) => ApplyWindowState();
        SourceInitialized += OnSourceInitialized;
        ApplyWindowState();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ThemeManager.ApplyFrame(this);
        if (PresentationSource.FromVisual(this) is HwndSource source) source.AddHook(WndProc);
    }

    private nint WndProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WM_DEVICECHANGE)
        {
            _deviceDebounce.Stop();
            _deviceDebounce.Start();
        }
        return 0;
    }

    private void ApplyWindowState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        // A maximized window with custom chrome overhangs the screen by its resize frame.
        var frame = SystemParameters.WindowResizeBorderThickness;
        RootBorder.Padding = maximized
            ? new Thickness(frame.Left + 4, frame.Top + 4, frame.Right + 4, frame.Bottom + 4)
            : new Thickness(0);
        MaximizeButton.Content = maximized ? "" : "";
        MaximizeButton.ToolTip = maximized ? "Restore" : "Maximize";
    }

    /// <summary>Moves the window to the bottom of the stack without activating it.</summary>
    public void SendBehindOtherWindows()
    {
        const uint noSize = 0x0001, noMove = 0x0002, noActivate = 0x0010;
        SetWindowPos(new WindowInteropHelper(this).Handle, 1 /* HWND_BOTTOM */, 0, 0, 0, 0, noSize | noMove | noActivate);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        var settings = App.Settings;
        settings.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            settings.Width = ActualWidth;
            settings.Height = ActualHeight;
        }
        settings.Save();

        foreach (var target in _viewModel.Storage.Targets) target.Stop();
    }
}
