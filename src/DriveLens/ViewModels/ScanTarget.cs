using System.IO;
using DriveLens.Core;
using DriveLens.Core.Platform;
using DriveLens.Core.Sample;
using DriveLens.Core.Scan;
using DriveLens.Infrastructure;

namespace DriveLens.ViewModels;

public enum TargetState
{
    Idle,
    Scanning,
    Done,
    Stopped,
}

public sealed class FileRow : IPathItem
{
    public required FileEntry Entry { get; init; }
    public required string Name { get; init; }
    public required string Folder { get; init; }
    public required string FullPath { get; init; }
    public required string SizeText { get; init; }
    public required string AllocatedText { get; init; }
    public required string ModifiedText { get; init; }
    public bool IsFile => true;
    public bool CanDelete => true;
    public DirNode? TargetFolder => null;
    public FileEntry? TargetFile => Entry;
}

public sealed class TypeRow
{
    public required string Extension { get; init; }
    public required string CategoryKey { get; init; }
    public required string CategoryName { get; init; }
    public required string CountText { get; init; }
    public required string SizeText { get; init; }
    public required string ShareText { get; init; }
    public double Share { get; init; }
}

public sealed class LegendItem
{
    public required string CategoryKey { get; init; }
    public required string Name { get; init; }
    public required string SizeText { get; init; }
    public required string ShareText { get; init; }
}

public sealed class EmptyRow : IPathItem
{
    public required DirNode Node { get; init; }
    public required string FullPath { get; init; }
    public required string Detail { get; init; }
    public bool IsFile => false;
    public bool CanDelete => true;
    public DirNode? TargetFolder => Node;
    public FileEntry? TargetFile => null;
}

/// <summary>One search result: a folder or a file whose name matched.</summary>
public sealed class SearchHit : IPathItem
{
    public required string Name { get; init; }
    public required string Folder { get; init; }
    public required string FullPath { get; init; }
    public required string SizeText { get; init; }
    public required string ModifiedText { get; init; }
    public required string Glyph { get; init; }
    public required bool IsFile { get; init; }
    public long Size { get; init; }
    public DirNode? TargetFolder { get; init; }
    public FileEntry? TargetFile { get; init; }

    public bool CanDelete => IsFile || TargetFolder is { Parent: not null, IsLink: false, IsUnreadable: false };

    /// <summary>The folder to open in the folder list to see this result in place.</summary>
    public DirNode Home => TargetFolder ?? TargetFile!.Folder;
}

/// <summary>A drive or folder in the sidebar, together with its scan and the results.</summary>
public sealed class ScanTarget : ObservableObject
{
    private const int EmptyFolderLimit = 50_000;
    private const int TypeRowLimit = 400;

    private readonly StorageViewModel _owner;
    private VolumeInfo? _volume;
    private ScanSession? _session;
    private TreeModel? _tree;
    private TargetState _state = TargetState.Idle;
    private double _progress;
    private string _statusLine = "";
    private string _issueLine = "";
    private IReadOnlyList<FileRow> _largestFiles = [];
    private IReadOnlyList<TypeRow> _types = [];
    private IReadOnlyList<LegendItem> _legend = [];
    private IReadOnlyList<EmptyRow> _emptyFolders = [];
    private double[]? _categoryShares;
    private string _emptySummary = "";
    private bool _hasResults;
    private DirNode? _mapRoot;
    private int _mapVersion;
    private int _ticks;
    private bool _deleting;
    private string _noticeLine = "";
    private string _typesNote = "";
    private string _query = "";
    private NameMatcher? _matcher;
    private FileSearch? _search;
    private int _searchVersion;
    private string? _searchedQuery;
    private IReadOnlyList<SearchHit> _searchHits = [];
    private string _searchStatus = "";
    private int _threads = 4;

    public ScanTarget(StorageViewModel owner, string path, VolumeInfo? volume)
    {
        _owner = owner;
        Path = path;
        _volume = volume;
        IsVolume = volume != null;
    }

    public string Path { get; }
    public bool IsVolume { get; }
    public bool IsFolder => !IsVolume;

    public VolumeInfo? Volume
    {
        get => _volume;
        set
        {
            _volume = value;
            RaiseAll();
        }
    }

    public ScanSession? Session => _session;

    public TreeModel? Tree
    {
        get => _tree;
        private set => Set(ref _tree, value);
    }

    public TargetState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            Raise(nameof(IsScanning));
            Raise(nameof(IsIdle));
            Raise(nameof(HasTree));
            Raise(nameof(IsIndeterminate));
            Raise(nameof(Detail));
        }
    }

    public bool IsScanning => _state == TargetState.Scanning;
    public bool IsIdle => _state == TargetState.Idle;
    public bool HasTree => _tree != null;

    // --- sidebar card ---------------------------------------------------------------

    public string Title
    {
        get
        {
            if (_volume != null) return _volume.DisplayName;
            string name = System.IO.Path.GetFileName(Path.TrimEnd('\\'));
            return name.Length > 0 ? name : Path;
        }
    }

    public string Detail
    {
        get
        {
            if (IsScanning)
                return IsIndeterminate ? "Scanning" : $"Scanning, {Math.Floor(_progress * 100):N0}%";
            if (_volume == null) return Path;
            if (!_volume.IsReady) return "Not ready";
            return $"{Fmt.Bytes(_volume.FreeBytes)} free of {Fmt.Bytes(_volume.TotalBytes)}";
        }
    }

    public string Glyph => _volume?.Type switch
    {
        null => "",
        DriveType.Network => "",
        DriveType.Removable => "",
        DriveType.CDRom => "",
        _ => "",
    };

    public double UsedFraction =>
        _volume is { TotalBytes: > 0 } v ? Math.Clamp((double)v.UsedBytes / v.TotalBytes, 0, 1) : 0;

    /// <summary>Normal, Caution or Bad — how close the volume is to full.</summary>
    public string UsageTone => UsedFraction >= 0.95 ? "Bad" : UsedFraction >= 0.85 ? "Caution" : "Normal";

    // --- main pane header ------------------------------------------------------------

    public string Heading => Title;

    public string HeadingDetail
    {
        get
        {
            if (_volume == null) return Path;
            if (!_volume.IsReady) return "This drive isn't ready.";
            string kind = _volume.Type == DriveType.Network ? "Network share" : _volume.FileSystem + " volume";
            return $"{kind}, {Fmt.Bytes(_volume.UsedBytes)} used of {Fmt.Bytes(_volume.TotalBytes)}";
        }
    }

    public string StatusLine
    {
        get => _statusLine;
        private set => Set(ref _statusLine, value);
    }

    /// <summary>Second status line for folders that couldn't be read.</summary>
    public string IssueLine
    {
        get => _issueLine;
        private set
        {
            if (Set(ref _issueLine, value)) Raise(nameof(HasIssue));
        }
    }

    public bool HasIssue => _issueLine.Length > 0;

    /// <summary>What the last delete did.</summary>
    public string NoticeLine
    {
        get => _noticeLine;
        private set
        {
            if (Set(ref _noticeLine, value)) Raise(nameof(HasNotice));
        }
    }

    public bool HasNotice => _noticeLine.Length > 0;

    /// <summary>Shown on the File types tab when its figures have fallen behind the tree.</summary>
    public string TypesNote
    {
        get => _typesNote;
        private set
        {
            if (Set(ref _typesNote, value)) Raise(nameof(HasTypesNote));
        }
    }

    public bool HasTypesNote => _typesNote.Length > 0;

    public double Progress
    {
        get => _progress;
        private set
        {
            if (Set(ref _progress, value)) Raise(nameof(Detail));
        }
    }

    /// <summary>Whole-volume scans know how much data to expect; folder scans don't.</summary>
    public bool IsIndeterminate => IsScanning && !(_volume is { IsReady: true, UsedBytes: > 0 });

    // --- results ---------------------------------------------------------------------

    public bool HasResults
    {
        get => _hasResults;
        private set
        {
            if (Set(ref _hasResults, value)) Raise(nameof(ResultsPending));
        }
    }

    public bool ResultsPending => !_hasResults;

    public IReadOnlyList<FileRow> LargestFiles
    {
        get => _largestFiles;
        private set
        {
            if (Set(ref _largestFiles, value)) RaiseFiltered();
        }
    }

    public IReadOnlyList<TypeRow> Types
    {
        get => _types;
        private set
        {
            if (Set(ref _types, value)) RaiseFiltered();
        }
    }

    public IReadOnlyList<LegendItem> Legend
    {
        get => _legend;
        private set => Set(ref _legend, value);
    }

    public double[]? CategoryShares
    {
        get => _categoryShares;
        private set => Set(ref _categoryShares, value);
    }

    public IReadOnlyList<EmptyRow> EmptyFolders
    {
        get => _emptyFolders;
        private set
        {
            if (!Set(ref _emptyFolders, value)) return;
            Raise(nameof(HasEmptyFolders));
            RaiseFiltered();
        }
    }

    public bool HasEmptyFolders => _emptyFolders.Count > 0;

    public string EmptySummary
    {
        get => _emptySummary;
        private set => Set(ref _emptySummary, value);
    }

    // --- search and filtering ---------------------------------------------------------

    private const int SearchLimit = 2000;

    /// <summary>The largest files, narrowed by whatever is in the search box.</summary>
    public IReadOnlyList<FileRow> VisibleLargest => _matcher is { } m
        ? _largestFiles.Where(row => m.MatchesPath(row.FullPath, row.Name)).ToList()
        : _largestFiles;

    public IReadOnlyList<TypeRow> VisibleTypes => _matcher is { } m
        ? _types.Where(row => m.Matches(row.Extension) || m.MatchesPath(row.CategoryName, row.Extension)).ToList()
        : _types;

    public IReadOnlyList<EmptyRow> VisibleEmpty => _matcher is { } m
        ? _emptyFolders.Where(row => m.MatchesPath(row.FullPath, row.Node.Name)).ToList()
        : _emptyFolders;

    public string LargestNote => NoMatchNote(_largestFiles.Count, VisibleLargest.Count);
    public string TypesFilterNote => NoMatchNote(_types.Count, VisibleTypes.Count);
    public string EmptyNote => NoMatchNote(_emptyFolders.Count, VisibleEmpty.Count);

    private string NoMatchNote(int total, int shown) =>
        _matcher != null && total > 0 && shown == 0 ? $"Nothing here matches \u201C{_query}\u201D." : "";

    private void RaiseFiltered()
    {
        Raise(nameof(VisibleLargest));
        Raise(nameof(VisibleTypes));
        Raise(nameof(VisibleEmpty));
        Raise(nameof(LargestNote));
        Raise(nameof(TypesFilterNote));
        Raise(nameof(EmptyNote));
    }

    /// <summary>Folders and files across the whole scan whose names match, biggest first.</summary>
    public IReadOnlyList<SearchHit> SearchHits
    {
        get => _searchHits;
        private set => Set(ref _searchHits, value);
    }

    public string SearchStatus
    {
        get => _searchStatus;
        private set => Set(ref _searchStatus, value);
    }

    /// <summary>
    /// Applies what is typed in the search box. The list filters update at once; the search
    /// across the whole scan only runs when <paramref name="searchTree"/> is set, because it
    /// has to read file names back from disk.
    /// </summary>
    public void ApplyQuery(string query, bool searchTree)
    {
        query = query.Trim();
        if (!string.Equals(query, _query, StringComparison.Ordinal))
        {
            _query = query;
            _matcher = NameMatcher.Create(query);
            RaiseFiltered();
        }

        if (_matcher == null || _session == null)
        {
            StopSearch();
            SearchHits = [];
            SearchStatus = "";
            _searchedQuery = null;
            return;
        }
        if (searchTree && !string.Equals(_searchedQuery, query, StringComparison.Ordinal))
            _ = RunSearchAsync(_session, _matcher);
    }

    /// <summary>The tree has changed underneath (a scan finished, something was deleted).</summary>
    private void InvalidateSearch() => _searchedQuery = null;

    private void StopSearch()
    {
        _searchVersion++;
        _search?.Cancel();
        _search = null;
    }

    private async Task RunSearchAsync(ScanSession session, NameMatcher matcher)
    {
        StopSearch();
        int version = _searchVersion;
        _searchedQuery = matcher.Query;
        SearchStatus = "Searching";
        DirNode root = session.Root;

        // Folders are all in memory, so they come back at once.
        var (folders, folderTotal) = await Task.Run(() =>
        {
            var list = FolderSearch.Find(root, matcher, SearchLimit, out int total);
            return (list, total);
        });
        if (version != _searchVersion) return;
        var folderHits = folders.Select(ToHit).ToList();
        Publish(folderHits, [], folderTotal, 0, matcher.Query, running: true, progress: 0);

        // File names are read back from disk; show what has been found so far while that runs.
        var search = new FileSearch(root, matcher, SearchLimit, _threads);
        _search = search;
        int seen = search.Version;
        while (true)
        {
            bool finished = search.Completion.IsCompleted;
            if (version != _searchVersion)
            {
                search.Cancel();
                return;
            }
            if (finished || search.Version != seen)
            {
                seen = search.Version;
                Publish(folderHits, search.Snapshot(), folderTotal, search.Matches, matcher.Query, !finished, search.Progress);
            }
            else
            {
                SearchStatus = DescribeSearch(folderTotal, search.Matches, _searchHits.Count, matcher.Query, true, search.Progress);
            }
            if (finished) break;
            await Task.WhenAny(search.Completion, Task.Delay(250));
        }
    }

    private void Publish(List<SearchHit> folderHits, List<FileEntry> files, int folderTotal, long fileTotal,
        string query, bool running, double progress)
    {
        var hits = new List<SearchHit>(folderHits.Count + files.Count);
        hits.AddRange(folderHits);
        foreach (var file in files) hits.Add(ToHit(file));
        hits.Sort(static (a, b) => b.Size.CompareTo(a.Size));
        SearchHits = hits;
        SearchStatus = DescribeSearch(folderTotal, fileTotal, hits.Count, query, running, progress);
    }

    private static string DescribeSearch(int folders, long files, int shown, string query, bool running, double progress)
    {
        string counts = (folders == 1 ? "1 folder" : $"{Fmt.Count(folders)} folders") + " and " +
                        (files == 1 ? "1 file" : $"{Fmt.Count(files)} files");
        if (running)
            return $"{counts} match so far. Still reading file names, {Math.Floor(progress * 100):N0}% done.";
        if (folders + files == 0)
            return $"Nothing matches \u201C{query}\u201D.";
        string text = $"{counts} match \u201C{query}\u201D.";
        if (shown < folders + files) text += $" Showing the largest {Fmt.Count(shown)}.";
        return text + " Double-click a result to see it in the folder list.";
    }

    private static SearchHit ToHit(DirNode node) => new()
    {
        Name = node.Name,
        Folder = node.Parent?.FullPath ?? "",
        FullPath = node.FullPath,
        SizeText = Fmt.Bytes(node.Size),
        ModifiedText = Fmt.Date(node.LastWrite),
        Glyph = "\uE8B7",
        IsFile = false,
        Size = node.Size,
        TargetFolder = node,
    };

    private static SearchHit ToHit(FileEntry file)
    {
        string folder = file.Folder.FullPath;
        return new SearchHit
        {
            Name = file.Name,
            Folder = folder,
            FullPath = System.IO.Path.Combine(folder, file.Name),
            SizeText = Fmt.Bytes(file.Size),
            ModifiedText = Fmt.Date(file.LastWrite),
            Glyph = "\uE7C3",
            IsFile = true,
            Size = file.Size,
            TargetFile = file,
        };
    }

    // --- treemap ---------------------------------------------------------------------

    /// <summary>The folder the treemap is showing. Starts at the scan root.</summary>
    public DirNode? MapRoot
    {
        get => _mapRoot;
        private set
        {
            if (!Set(ref _mapRoot, value)) return;
            Raise(nameof(MapTitle));
            Raise(nameof(MapCanGoUp));
        }
    }

    public string MapTitle => _mapRoot?.FullPath ?? "";

    public bool MapCanGoUp => _mapRoot?.Parent != null;

    /// <summary>Changes whenever the totals behind the map have moved.</summary>
    public int MapVersion
    {
        get => _mapVersion;
        private set => Set(ref _mapVersion, value);
    }

    /// <summary>Points the treemap at one folder of this scan.</summary>
    public void MapFolder(DirNode folder)
    {
        if (folder.IsLink || folder.IsUnreadable) return;
        if (folder.Children.Length == 0 && folder.OwnFiles == 0) return;   // nothing to draw
        MapRoot = folder;
    }

    public void MapParent()
    {
        if (_mapRoot?.Parent is { } parent) MapRoot = parent;
    }

    // --- scanning --------------------------------------------------------------------

    public async Task StartAsync()
    {
        if (IsScanning) return;
        Stop();

        ClearResults();
        Progress = 0;
        StatusLine = "Starting scan";
        IssueLine = "";
        NoticeLine = "";
        State = TargetState.Scanning;

        string path = Path;
        int threads = 4;
        if (!SampleData.Enabled)
        {
            try
            {
                threads = await Task.Run(() => Volumes.RecommendedThreads(path));
            }
            catch (Exception)
            {
                threads = 4;
            }
        }
        if (State != TargetState.Scanning) return;   // stopped while we were deciding

        _threads = threads;
        StopSearch();
        SearchHits = [];
        SearchStatus = "";
        InvalidateSearch();

        var session = SampleData.Enabled
            ? await Task.Run(() => SampleData.Scan(path))
            : ScanSession.Start(path, threads);
        if (State != TargetState.Scanning) return;
        _session = session;
        MapRoot = session.Root;
        Tree = new TreeModel(session, _owner.Metric, _owner.SortColumn, _owner.Descending,
            _owner.OnRowsResetting, _owner.OnRowsReset);
        Raise(nameof(HasTree));
        _owner.OnScanStarted();

        await session.Completion;
        if (!ReferenceEquals(_session, session)) return;   // superseded by a newer scan
        await FinishAsync(session);
    }

    public void Stop()
    {
        if (_session is { IsRunning: true } session) session.Cancel();
        else if (State == TargetState.Scanning) State = TargetState.Idle;
    }

    /// <summary>Called a few times a second while scanning.</summary>
    public void Tick(bool isSelected)
    {
        var session = _session;
        if (session == null || !IsScanning) return;

        if (_volume is { IsReady: true, UsedBytes: > 0 } volume)
            Progress = Math.Clamp((double)session.AllocatedSeen / volume.UsedBytes, 0, 0.99);

        StatusLine = $"Scanning. {Fmt.Count(session.FilesSeen)} files in {Fmt.Count(session.FoldersSeen)} folders so far, {Fmt.Bytes(session.BytesSeen)}.";
        if (isSelected)
        {
            _tree?.RefreshLive();
            // The map is costlier to redraw than the list, so it follows at half the pace.
            if (++_ticks % 2 == 0) MapVersion++;
        }
    }

    private async Task FinishAsync(ScanSession session)
    {
        bool completed = session.State == ScanState.Completed;
        var tree = _tree;
        if (tree != null)
        {
            tree.Finished = completed;
            tree.RefreshLive();
        }
        MapVersion++;

        Progress = completed ? 1 : _progress;
        StatusLine = Summarize(session);

        long errors = session.Errors;
        IssueLine = errors == 0 ? ""
            : (errors == 1 ? "1 folder couldn't be read." : $"{Fmt.Count(errors)} folders couldn't be read.")
              + (Privileges.IsElevated ? "" : " Restart as administrator to include them.");

        State = completed ? TargetState.Done : TargetState.Stopped;

        var results = await Task.Run(() => BuildResults(session, completed));
        if (!ReferenceEquals(_session, session)) return;

        LargestFiles = results.Files;
        Types = results.Types;
        Legend = results.Legend;
        CategoryShares = results.Shares;
        EmptyFolders = results.Empty;
        EmptySummary = results.EmptySummary;
        HasResults = true;
        InvalidateSearch();
        _owner.OnScanFinished(this);

        // A scan leaves a pile of short-lived objects behind. Hand that memory back to Windows
        // now instead of whenever the runtime next gets round to it.
        _ = Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true));
    }

    private static string Summarize(ScanSession session)
    {
        var root = session.Root;
        if (SampleData.Enabled)
            return $"Sample data: {Fmt.Count(root.Files)} files in {Fmt.Count(root.Dirs)} folders, {Fmt.Bytes(root.Size)} in total.";
        return session.State == ScanState.Completed
            ? $"{Fmt.Count(root.Files)} files in {Fmt.Count(root.Dirs)} folders, {Fmt.Bytes(root.Size)} in total. Scanned in {Fmt.Duration(session.Elapsed)}."
            : $"Scan stopped early. The totals cover only what was read: {Fmt.Count(root.Files)} files, {Fmt.Bytes(root.Size)}.";
    }

    // --- deleting --------------------------------------------------------------------

    /// <summary>
    /// Deleting is offered once a scan has settled, and one deletion at a time. Never for sample
    /// data: its paths are made up, and one of them could happen to exist on this PC.
    /// </summary>
    public bool CanDelete => _session != null && _tree != null && !IsScanning && !_deleting && !SampleData.Enabled;

    /// <summary>True where there is no Recycle Bin to fall back on (network locations).</summary>
    public bool DeletesPermanently
    {
        get
        {
            try
            {
                string? root = System.IO.Path.GetPathRoot(Path);
                if (string.IsNullOrEmpty(root)) return false;
                if (root.StartsWith(@"\\", StringComparison.Ordinal)) return true;
                return new DriveInfo(root).DriveType == DriveType.Network;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Deletes the given rows through Windows, then updates the tree, the map and the lists to
    /// match whatever actually disappeared from disk.
    /// </summary>
    public async Task DeleteAsync(IReadOnlyList<IPathItem> items, nint owner)
    {
        var session = _session;
        var tree = _tree;
        if (session == null || tree == null || !CanDelete || items.Count == 0) return;

        _deleting = true;
        Raise(nameof(CanDelete));
        try
        {
            bool permanent = DeletesPermanently;
            await FileDeleter.DeleteAsync(items.Select(i => i.FullPath).ToList(), recycle: !permanent, owner);

            // Trust the disk rather than the dialog: the user may have cancelled part-way, or
            // Windows may have refused some items.
            bool[] gone = await Task.Run(() => items.Select(i => !Shell.Exists(i.FullPath, i.IsFile)).ToArray());
            if (!ReferenceEquals(_session, session)) return;

            var folders = new List<DirNode>();
            var files = new List<FileEntry>();
            int leftBehind = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if (!gone[i]) leftBehind++;
                else if (items[i].TargetFolder is { } folder) folders.Add(folder);
                else if (items[i].TargetFile is { } file) files.Add(file);
            }
            await ApplyDeletionsAsync(session, tree, folders, files, leftBehind, permanent);
        }
        finally
        {
            _deleting = false;
            Raise(nameof(CanDelete));
            InvalidateSearch();
            _owner.OnDeleted(this);
        }
    }

    private async Task ApplyDeletionsAsync(ScanSession session, TreeModel tree, List<DirNode> folders,
        List<FileEntry> files, int leftBehind, bool permanent)
    {
        // Anything that sat inside another deleted folder is already accounted for by the outer one.
        var requested = new HashSet<DirNode>(folders);
        bool InsideRequested(DirNode node)
        {
            for (DirNode? parent = node.Parent; parent != null; parent = parent.Parent)
            {
                if (requested.Contains(parent)) return true;
            }
            return false;
        }

        var goneFolders = new HashSet<DirNode>();
        var goneFiles = new List<FileEntry>();
        long freed = 0;
        bool contentChanged = false;
        foreach (var folder in folders)
        {
            if (InsideRequested(folder)) continue;
            long size = folder.Size;
            bool hadFiles = folder.Files > 0;
            if (!TreeEdits.RemoveFolder(folder)) continue;
            goneFolders.Add(folder);
            freed += size;
            contentChanged |= hadFiles;
        }
        foreach (var file in files)
        {
            if (requested.Contains(file.Folder) || InsideRequested(file.Folder)) continue;
            TreeEdits.RemoveFile(file.Folder, file.Size, file.Allocated);
            goneFiles.Add(file);
            freed += file.Size;
            contentChanged = true;
        }

        if (goneFolders.Count + goneFiles.Count > 0)
        {
            tree.ApplyRemovals(goneFolders, goneFiles);

            if (_mapRoot is { } mapRoot)
            {
                foreach (var folder in goneFolders)
                {
                    if (!ReferenceEquals(mapRoot, folder) && !TreeEdits.IsUnder(mapRoot, folder)) continue;
                    MapRoot = folder.Parent ?? session.Root;
                    break;
                }
            }
            MapVersion++;

            bool FolderGone(DirNode node)
            {
                for (DirNode? n = node; n != null; n = n.Parent)
                {
                    if (goneFolders.Contains(n)) return true;
                }
                return false;
            }
            bool FileGone(FileEntry entry) =>
                FolderGone(entry.Folder) ||
                goneFiles.Any(g => ReferenceEquals(g.Folder, entry.Folder) &&
                                   string.Equals(g.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
            LargestFiles = _largestFiles.Where(row => !FileGone(row.Entry)).ToList();

            // Deleting a folder can leave its parent empty, so the list is worked out afresh.
            bool completed = session.State == ScanState.Completed;
            DirNode root = session.Root;
            var (emptyRows, emptySummary) = await Task.Run(() => BuildEmpty(root, completed));
            if (!ReferenceEquals(_session, session)) return;
            EmptyFolders = emptyRows;
            EmptySummary = emptySummary;

            if (contentChanged)
                TypesNote = "Files have been deleted since this scan, so these figures still include them. Scan again to bring them up to date.";
            StatusLine = Summarize(session);
        }

        NoticeLine = DescribeOutcome(goneFolders.Count, goneFiles.Count, freed, leftBehind, permanent);
    }

    private static string DescribeOutcome(int folders, int files, long freed, int leftBehind, bool permanent)
    {
        var parts = new List<string>();
        int count = folders + files;
        if (count > 0)
        {
            string what = files == 0 ? (folders == 1 ? "1 folder" : $"{Fmt.Count(folders)} folders")
                : folders == 0 ? (files == 1 ? "1 file" : $"{Fmt.Count(files)} files")
                : $"{Fmt.Count(count)} items";
            string size = freed > 0 ? $" ({Fmt.Bytes(freed)})" : "";
            parts.Add(permanent ? $"Deleted {what}{size}." : $"Moved {what}{size} to the Recycle Bin.");
        }
        if (leftBehind > 0)
        {
            parts.Add(count == 0 ? "Nothing was deleted."
                : leftBehind == 1 ? "1 item is still there."
                : $"{Fmt.Count(leftBehind)} items are still there.");
            parts.Add("If part of a folder was removed, scan again to see what's left.");
        }
        return string.Join(" ", parts);
    }

    private void ClearResults()
    {
        HasResults = false;
        TypesNote = "";
        LargestFiles = [];
        Types = [];
        Legend = [];
        CategoryShares = null;
        EmptyFolders = [];
        EmptySummary = "";
    }

    private sealed record Results(
        IReadOnlyList<FileRow> Files,
        IReadOnlyList<TypeRow> Types,
        IReadOnlyList<LegendItem> Legend,
        double[] Shares,
        IReadOnlyList<EmptyRow> Empty,
        string EmptySummary);

    private static Results BuildResults(ScanSession session, bool completed)
    {
        var files = new List<FileRow>(session.LargestFiles.Count);
        foreach (var file in session.LargestFiles)
        {
            string folder = file.Folder.FullPath;
            files.Add(new FileRow
            {
                Entry = file,
                Name = file.Name,
                Folder = folder,
                FullPath = System.IO.Path.Combine(folder, file.Name),
                SizeText = Fmt.Bytes(file.Size),
                AllocatedText = Fmt.Bytes(file.Allocated),
                ModifiedText = Fmt.Date(file.LastWrite),
            });
        }

        long total = 0;
        var perCategory = new long[Enum.GetValues<FileCategory>().Length];
        foreach (var ext in session.Extensions)
        {
            total += ext.Size;
            perCategory[(int)ext.Category] += ext.Size;
        }

        var types = new List<TypeRow>(Math.Min(session.Extensions.Count, TypeRowLimit));
        foreach (var ext in session.Extensions.Take(TypeRowLimit))
        {
            double share = total > 0 ? (double)ext.Size / total : 0;
            types.Add(new TypeRow
            {
                Extension = ext.Extension.Length == 0 ? "No extension" : ext.Extension,
                CategoryKey = ext.Category.ToString(),
                CategoryName = FileTypes.DisplayName(ext.Category),
                CountText = Fmt.Count(ext.Count),
                SizeText = Fmt.Bytes(ext.Size),
                Share = share,
                ShareText = Fmt.Percent(share),
            });
        }

        var shares = new double[perCategory.Length];
        var legend = new List<LegendItem>();
        for (int i = 0; i < perCategory.Length; i++)
        {
            shares[i] = total > 0 ? (double)perCategory[i] / total : 0;
            if (perCategory[i] <= 0) continue;
            var category = (FileCategory)i;
            legend.Add(new LegendItem
            {
                CategoryKey = category.ToString(),
                Name = FileTypes.DisplayName(category),
                SizeText = Fmt.Bytes(perCategory[i]),
                ShareText = Fmt.Percent(shares[i]),
            });
        }

        var (empty, emptySummary) = BuildEmpty(session.Root, completed);
        return new Results(files, types, legend, shares, empty, emptySummary);
    }

    /// <summary>Lists the folders that hold no files. Only trustworthy once every folder has been read.</summary>
    private static (IReadOnlyList<EmptyRow> Rows, string Summary) BuildEmpty(DirNode root, bool completed)
    {
        if (!completed)
            return ([], "The scan was stopped early, so empty folders can't be listed reliably. Scan again to see them.");

        var nodes = ScanSession.FindEmptyFolders(root, EmptyFolderLimit);
        var rows = new List<EmptyRow>(nodes.Count);
        foreach (var node in nodes)
        {
            rows.Add(new EmptyRow
            {
                Node = node,
                FullPath = node.FullPath,
                Detail = node.Dirs == 0 ? "" : node.Dirs == 1 ? "1 empty subfolder" : $"{Fmt.Count(node.Dirs)} empty subfolders",
            });
        }
        rows.Sort(static (a, b) => string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase));

        string summary = nodes.Count switch
        {
            0 => "No empty folders here.",
            1 => "1 folder holds no files.",
            >= EmptyFolderLimit => $"More than {Fmt.Count(EmptyFolderLimit)} folders hold no files. The first {Fmt.Count(EmptyFolderLimit)} are listed.",
            _ => $"{Fmt.Count(nodes.Count)} folders hold no files. Folders nested inside another empty folder are counted once, under the outermost one.",
        };
        return (rows, summary);
    }
}
