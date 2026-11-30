using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using DriveLens.Core.Platform;
using DriveLens.Core.Sample;
using DriveLens.Core.Scan;
using DriveLens.Infrastructure;

namespace DriveLens.ViewModels;

public enum StorageTab
{
    Folders,
    Largest,
    Types,
    Empty,
}

/// <summary>The Storage screen: the list of drives and folders, and how their trees are shown.</summary>
public sealed class StorageViewModel : ObservableObject
{
    private readonly DispatcherTimer _timer;
    private ScanTarget? _selected;
    private Metric _metric = Metric.Size;
    private SortColumn _sortColumn = SortColumn.Share;
    private bool _descending = true;
    private StorageTab _tab = StorageTab.Folders;
    private bool _loadingVolumes;
    private bool _showMap = App.Settings.ShowMap;
    private string _query = "";
    private readonly DispatcherTimer _queryTimer;

    public StorageViewModel()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
        _timer.Tick += (_, _) => OnTick();

        // Wait for a pause in typing before searching, so each keystroke doesn't start a new search.
        _queryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _queryTimer.Tick += (_, _) =>
        {
            _queryTimer.Stop();
            ApplyQuery();
        };

        RescanCommand = new RelayCommand(() => _ = _selected?.StartAsync(), () => _selected is { IsScanning: false });
        StopCommand = new RelayCommand(() => _selected?.Stop(), () => _selected is { IsScanning: true });
    }

    public ObservableCollection<ScanTarget> Targets { get; } = new();

    public RelayCommand RescanCommand { get; }
    public RelayCommand StopCommand { get; }

    /// <summary>Raised around every wholesale refresh of the selected tree's rows.</summary>
    public event Action? RowsResetting;
    public event Action? RowsReset;

    /// <summary>Raised when the sort column, direction or measure changes.</summary>
    public event Action? ViewChanged;

    /// <summary>Raised when a scan starts or ends, or a delete finishes: what can be done has changed.</summary>
    public event Action? ActivityChanged;

    public ScanTarget? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            Raise(nameof(HasSelection));
            Raise(nameof(NoSelection));
            Raise(nameof(MapVisible));
            Raise(nameof(ShowSearchResults));
            if (value == null) return;

            value.Tree?.SetView(_metric, _sortColumn, _descending);
            if (value.IsIdle && value.Volume?.IsReady != false) _ = value.StartAsync();
            ApplyQuery();
        }
    }

    public bool HasSelection => _selected != null;
    public bool NoSelection => _selected == null;

    /// <summary>The user's choice to show the treemap pane; remembered between runs.</summary>
    public bool ShowMap
    {
        get => _showMap;
        set
        {
            if (!Set(ref _showMap, value)) return;
            App.Settings.ShowMap = value;
            App.Settings.Save();
            Raise(nameof(MapVisible));
        }
    }

    /// <summary>The pane is shown only once there is a scan to draw.</summary>
    public bool MapVisible => _showMap && _selected?.HasTree == true;

    public Metric Metric
    {
        get => _metric;
        set
        {
            if (!Set(ref _metric, value)) return;
            // Changing what is measured re-ranks the tree by it.
            _sortColumn = SortColumn.Share;
            _descending = true;
            ApplyView();
        }
    }

    public SortColumn SortColumn => _sortColumn;
    public bool Descending => _descending;

    public StorageTab Tab
    {
        get => _tab;
        set
        {
            if (!Set(ref _tab, value)) return;
            Raise(nameof(SearchHint));
            Raise(nameof(ShowSearchResults));
            ApplyQuery();
        }
    }

    // --- search box --------------------------------------------------------------------

    /// <summary>What is typed in the search box. It searches the Folders tab and filters the others.</summary>
    public string Query
    {
        get => _query;
        set
        {
            if (!Set(ref _query, value ?? "")) return;
            Raise(nameof(HasQuery));
            Raise(nameof(ShowSearchResults));
            _queryTimer.Stop();
            if (HasQuery) _queryTimer.Start();
            else ApplyQuery();              // clearing takes effect at once
        }
    }

    public bool HasQuery => _query.Trim().Length > 0;

    /// <summary>On the Folders tab a query swaps the tree for a flat list of matches.</summary>
    public bool ShowSearchResults => HasQuery && _tab == StorageTab.Folders && _selected?.HasTree == true;

    public string SearchHint => _tab switch
    {
        StorageTab.Folders => "Search folders and files",
        StorageTab.Largest => "Filter these files",
        StorageTab.Types => "Filter file types",
        _ => "Filter empty folders",
    };

    public void ClearQuery() => Query = "";

    private void ApplyQuery() => _selected?.ApplyQuery(_query, _tab == StorageTab.Folders);

    public void SortBy(SortColumn column)
    {
        if (_sortColumn == column)
        {
            _descending = !_descending;
        }
        else
        {
            _sortColumn = column;
            _descending = column != SortColumn.Name;   // names read A→Z; numbers read biggest first
        }
        ApplyView();
    }

    private void ApplyView()
    {
        _selected?.Tree?.SetView(_metric, _sortColumn, _descending);
        ViewChanged?.Invoke();
    }

    // --- drives and folders -----------------------------------------------------------

    public async Task LoadVolumesAsync()
    {
        if (_loadingVolumes) return;
        _loadingVolumes = true;
        try
        {
            List<VolumeInfo> volumes = await Task.Run(() => SampleData.Enabled ? SampleData.Volumes() : Volumes.List());

            // Drop drives that have gone away, refresh the ones that stayed, add newcomers in order.
            for (int i = Targets.Count - 1; i >= 0; i--)
            {
                var target = Targets[i];
                if (!target.IsVolume) continue;
                if (volumes.Any(v => SamePath(v.Root, target.Path))) continue;
                target.Stop();
                if (ReferenceEquals(_selected, target)) Selected = null;
                Targets.RemoveAt(i);
            }

            int index = 0;
            foreach (var volume in volumes)
            {
                var existing = Targets.FirstOrDefault(t => t.IsVolume && SamePath(t.Path, volume.Root));
                if (existing != null)
                {
                    existing.Volume = volume;
                    index = Targets.IndexOf(existing) + 1;
                }
                else
                {
                    Targets.Insert(index++, new ScanTarget(this, volume.Root, volume));
                }
            }
        }
        finally
        {
            _loadingVolumes = false;
        }
    }

    /// <summary>Adds a folder to the sidebar (or finds it if already there), selects and scans it.</summary>
    public ScanTarget? AddFolder(string path)
    {
        if (SampleData.Enabled) return null;     // real folders stay out of the sample view

        string normalized;
        try
        {
            normalized = ScanSession.NormalizeRoot(path);
        }
        catch (Exception)
        {
            return null;
        }
        if (!Directory.Exists(normalized)) return null;

        var target = Targets.FirstOrDefault(t => SamePath(t.Path, normalized));
        if (target == null)
        {
            target = new ScanTarget(this, normalized, null);
            Targets.Add(target);
        }
        Selected = target;
        return target;
    }

    public void Remove(ScanTarget target)
    {
        if (target.IsVolume) return;
        target.Stop();
        if (ReferenceEquals(_selected, target)) Selected = null;
        Targets.Remove(target);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // --- callbacks from targets and trees -----------------------------------------------

    internal void OnDeleted(ScanTarget target)
    {
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        if (ReferenceEquals(target, _selected)) ApplyQuery();     // search results may include what was deleted
        ActivityChanged?.Invoke();
        // Free space changes straight away for permanent deletes.
        if (target.IsVolume) _ = LoadVolumesAsync();
    }

    internal void OnScanStarted()
    {
        if (!_timer.IsEnabled) _timer.Start();
        Raise(nameof(MapVisible));
        Raise(nameof(ShowSearchResults));
        ActivityChanged?.Invoke();
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    internal void OnScanFinished(ScanTarget target)
    {
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        if (ReferenceEquals(target, _selected)) ApplyQuery();     // search again now the whole tree is known
        ActivityChanged?.Invoke();
        // Free space may have moved while we were scanning.
        if (target.IsVolume) _ = LoadVolumesAsync();
    }

    internal void OnRowsResetting(TreeModel tree)
    {
        if (ReferenceEquals(tree, _selected?.Tree)) RowsResetting?.Invoke();
    }

    internal void OnRowsReset(TreeModel tree)
    {
        if (ReferenceEquals(tree, _selected?.Tree)) RowsReset?.Invoke();
    }

    private void OnTick()
    {
        bool any = false;
        foreach (var target in Targets)
        {
            if (!target.IsScanning) continue;
            any = true;
            target.Tick(ReferenceEquals(target, _selected));
        }
        if (!any)
        {
            _timer.Stop();
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
}
