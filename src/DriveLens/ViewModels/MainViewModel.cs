using DriveLens.Core.Platform;
using DriveLens.Infrastructure;

namespace DriveLens.ViewModels;

public enum AppView
{
    Storage,
    Health,
}

public sealed class MainViewModel : ObservableObject
{
    private AppView _view = AppView.Storage;

    public MainViewModel()
    {
        ElevateCommand = new RelayCommand(() => App.RestartElevated(_view));
        ToggleThemeCommand = new RelayCommand(() =>
        {
            ThemeManager.Apply(!ThemeManager.IsDark);
            App.Settings.Theme = ThemeManager.IsDark ? "dark" : "light";
            App.Settings.Save();
            Raise(nameof(ThemeGlyph));
            Raise(nameof(ThemeHint));
        });
    }

    public StorageViewModel Storage { get; } = new();
    public HealthViewModel Health { get; } = new();

    public RelayCommand ElevateCommand { get; }
    public RelayCommand ToggleThemeCommand { get; }

    public AppView View
    {
        get => _view;
        set
        {
            if (!Set(ref _view, value)) return;
            Health.IsActive = value == AppView.Health;
        }
    }

    public bool IsElevated => Privileges.IsElevated;
    public bool CanElevate => !Privileges.IsElevated;

    public string ThemeGlyph => ThemeManager.IsDark ? "" : "";
    public string ThemeHint => ThemeManager.IsDark ? "Switch to light theme" : "Switch to dark theme";

    /// <summary>A drive was plugged in or removed.</summary>
    public void OnDevicesChanged()
    {
        _ = Storage.LoadVolumesAsync();
        if (Health.IsActive) _ = Health.RefreshAsync();
    }
}
