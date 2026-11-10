using System.ComponentModel;
using System.Windows;
using DriveLens.Core;
using DriveLens.Core.Scan;
using DriveLens.Infrastructure;

namespace DriveLens.ViewModels;

public enum RowKind
{
    Folder,
    /// <summary>Stands for all the files directly inside a folder; opens to list them.</summary>
    FileGroup,
    File,
    /// <summary>Tail of a very long file list, summed into one row.</summary>
    More,
}

public enum Metric
{
    Size,
    Allocated,
    Files,
}

public enum SortColumn
{
    Name,
    Share,
    Size,
    Allocated,
    Files,
    Folders,
    Modified,
}

/// <summary>Anything in a list that maps to a path on disk.</summary>
public interface IPathItem
{
    string FullPath { get; }
    bool IsFile { get; }

    /// <summary>False for rows that aren't one real file or folder, or that shouldn't be removed from here.</summary>
    bool CanDelete { get; }

    /// <summary>The scanned folder this row stands for, when it is a folder.</summary>
    DirNode? TargetFolder { get; }

    /// <summary>The file this row stands for, when it is a file.</summary>
    FileEntry? TargetFile { get; }
}

/// <summary>One visible line of the folder tree.</summary>
public sealed class TreeRow : INotifyPropertyChanged, IPathItem
{
    private static readonly PropertyChangedEventArgs Everything = new(string.Empty);

    private readonly TreeModel _model;
    private bool _isExpanded;

    internal List<TreeRow>? Children;
    internal DirNode[]? ChildSource;
    internal TreeRow? FileGroup;
    internal bool FilesRequested;
    internal int SortStamp = -1;
    internal long MoreCount, MoreSize, MoreAllocated;

    internal TreeRow(TreeModel model, RowKind kind, DirNode node, TreeRow? parent, FileEntry? file = null)
    {
        _model = model;
        Kind = kind;
        Node = node;
        Parent = parent;
        File = file;
        Depth = parent == null ? 0 : parent.Depth + 1;
        Indent = new Thickness(Depth * 18, 0, 0, 0);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RowKind Kind { get; }

    /// <summary>The folder itself, or for file rows the folder that holds them.</summary>
    public DirNode Node { get; }

    public FileEntry? File { get; }
    public TreeRow? Parent { get; }
    public int Depth { get; }
    public Thickness Indent { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        internal set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            Refresh();
        }
    }

    public bool IsFile => Kind == RowKind.File;
    public bool IsFolder => Kind == RowKind.Folder;

    /// <summary>The scan's own root, links and folders that couldn't be read are left alone.</summary>
    public bool CanDelete => Kind switch
    {
        RowKind.Folder => Parent != null && !Node.IsLink && !Node.IsUnreadable,
        RowKind.File => true,
        _ => false,
    };

    public DirNode? TargetFolder => Kind == RowKind.Folder ? Node : null;
    public FileEntry? TargetFile => Kind == RowKind.File ? File : null;

    public bool CanExpand => Kind switch
    {
        RowKind.Folder => !Node.IsLink && (Node.Children.Length > 0 || Node.OwnFiles > 0),
        RowKind.FileGroup => true,
        _ => false,
    };

    public string Name => Kind switch
    {
        RowKind.Folder => Node.Name,
        RowKind.FileGroup => Node.OwnFiles == 1 ? "1 file" : $"{Fmt.Count(Node.OwnFiles)} files",
        RowKind.File => File!.Name,
        _ => $"{Fmt.Count(MoreCount)} smaller files",
    };

    public string FullPath => Kind == RowKind.File ? File!.FullPath : Node.FullPath;

    public long Size => Kind switch
    {
        RowKind.Folder => Node.Size,
        RowKind.FileGroup => Node.OwnSize,
        RowKind.File => File!.Size,
        _ => MoreSize,
    };

    public long Allocated => Kind switch
    {
        RowKind.Folder => Node.Allocated,
        RowKind.FileGroup => Node.OwnAllocated,
        RowKind.File => File!.Allocated,
        _ => MoreAllocated,
    };

    public long FileCount => Kind switch
    {
        RowKind.Folder => Node.Files,
        RowKind.FileGroup => Node.OwnFiles,
        RowKind.File => 1,
        _ => MoreCount,
    };

    public long FolderCount => Kind == RowKind.Folder ? Node.Dirs : 0;

    public long LastWrite => Kind switch
    {
        RowKind.Folder => Node.LastWrite,
        RowKind.File => File!.LastWrite,
        _ => 0,
    };

    public long MetricValue => _model.Metric switch
    {
        Metric.Allocated => Allocated,
        Metric.Files => FileCount,
        _ => Size,
    };

    /// <summary>This row's portion of its parent, by the active measure.</summary>
    public double Share
    {
        get
        {
            if (Parent == null) return 1;
            long total = Parent.MetricValue;
            return total <= 0 ? 0 : Math.Min(1d, (double)MetricValue / total);
        }
    }

    public string ShareText => Fmt.Percent(Share);
    public string SizeText => Fmt.Bytes(Size);
    public string AllocatedText => Fmt.Bytes(Allocated);
    public string FilesText => Kind == RowKind.File ? "" : Fmt.Count(FileCount);
    public string FoldersText => Kind == RowKind.Folder ? Fmt.Count(FolderCount) : "";
    public string ModifiedText => Fmt.Date(LastWrite);

    public string TwistyGlyph => _isExpanded ? "" : "";

    public string Glyph
    {
        get
        {
            switch (Kind)
            {
                case RowKind.FileGroup: return "";
                case RowKind.File: return "";
                case RowKind.More: return "";
            }
            if (Node.IsLink) return "";
            if (Node.IsUnreadable) return "";
            return _isExpanded && CanExpand ? "" : "";
        }
    }

    /// <summary>Folder, Faint, File or Warn — picks the icon colour.</summary>
    public string Tone
    {
        get
        {
            if (Kind != RowKind.Folder) return "File";
            if (Node.IsUnreadable) return "Warn";
            if (Node.IsLink || Badge.Length > 0) return "Faint";
            return "Folder";
        }
    }

    public string Badge
    {
        get
        {
            if (Kind != RowKind.Folder) return "";
            if (Node.IsLink) return "Link";
            if ((Node.Flags & NodeFlags.AccessDenied) != 0) return "No access";
            if ((Node.Flags & NodeFlags.Error) != 0) return "Unreadable";
            // While a scan is still running only a folder with nothing in it at all is certain to be empty.
            bool empty = _model.Finished ? Node.IsEmpty : Node.IsScanned && Node.IsLeafEmpty;
            return empty ? "Empty" : "";
        }
    }

    public bool HasBadge => Badge.Length > 0;

    public string BadgeHint => Badge switch
    {
        "Empty" => Node.Dirs > 0
            ? "No files anywhere inside. It only holds empty subfolders."
            : "This folder has nothing in it.",
        "Link" => "A junction or symbolic link. What it points to isn't counted here, so nothing is counted twice.",
        "No access" => "Windows denied access, so this folder couldn't be measured. Restarting as administrator usually fixes that.",
        "Unreadable" => "This folder couldn't be read.",
        _ => "",
    };

    public bool IsDescendantOf(TreeRow other)
    {
        for (var row = Parent; row != null; row = row.Parent)
            if (ReferenceEquals(row, other)) return true;
        return false;
    }

    /// <summary>Makes every binding on this row re-read its value.</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, Everything);
}

/// <summary>
/// The folder tree flattened into the list of rows that are currently visible. Expanding a
/// row splices its children in; a virtualized list then only ever builds the rows on screen.
/// </summary>
public sealed class TreeModel : ObservableObject
{
    /// <summary>Individual files shown per folder before the rest are summed into one row.</summary>
    public const int MaxFileRows = 5000;

    private readonly Action<TreeModel>? _resetting;
    private readonly Action<TreeModel>? _reset;
    private Comparison<TreeRow> _comparison;
    private int _sortStamp;
    private TreeRow? _selected;
    private bool _finished;

    public TreeModel(ScanSession session, Metric metric, SortColumn column, bool descending,
        Action<TreeModel>? resetting = null, Action<TreeModel>? reset = null)
    {
        Session = session;
        Metric = metric;
        SortColumn = column;
        Descending = descending;
        _resetting = resetting;
        _reset = reset;
        _comparison = BuildComparison();

        Root = new TreeRow(this, RowKind.Folder, session.Root, null);
        session.Root.Tag = Root;
        Root.IsExpanded = true;
        Rebuild();
    }

    public ScanSession Session { get; }
    public TreeRow Root { get; }
    public RangeCollection<TreeRow> Rows { get; } = new();

    public Metric Metric { get; private set; }
    public SortColumn SortColumn { get; private set; }
    public bool Descending { get; private set; }

    /// <summary>Set once the scan has completed; from then on "empty" verdicts are final.</summary>
    public bool Finished
    {
        get => _finished;
        set => Set(ref _finished, value);
    }

    public TreeRow? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public void SetView(Metric metric, SortColumn column, bool descending)
    {
        if (metric == Metric && column == SortColumn && descending == Descending) return;
        Metric = metric;
        SortColumn = column;
        Descending = descending;
        _comparison = BuildComparison();
        _sortStamp++;
        Rebuild(refreshValues: true);
    }

    /// <summary>Called on a timer while the scan runs: totals have moved, so re-sort and repaint.</summary>
    public void RefreshLive()
    {
        _sortStamp++;
        Rebuild(refreshValues: true);
    }

    public void Rebuild(bool refreshValues = false)
    {
        var rows = new List<TreeRow>(Math.Max(Rows.Count + 16, 64));
        Emit(Root, rows);
        _resetting?.Invoke(this);
        Rows.ReplaceAll(rows);
        if (refreshValues)
        {
            foreach (var row in rows) row.Refresh();
        }
        _reset?.Invoke(this);
    }

    public async Task ToggleAsync(TreeRow row)
    {
        if (!row.CanExpand) return;

        if (row.IsExpanded)
        {
            row.IsExpanded = false;
            if (Selected != null && Selected.IsDescendantOf(row)) Selected = row;
            Rebuild();
            return;
        }

        row.IsExpanded = true;
        if (row.Kind == RowKind.FileGroup && !row.FilesRequested)
        {
            row.FilesRequested = true;
            var node = row.Node;
            List<FileEntry> files;
            try
            {
                files = await Task.Run(() => FileLister.List(node));
            }
            catch (Exception)
            {
                files = new List<FileEntry>();
            }
            row.Children = BuildFileRows(row, files);
            row.SortStamp = -1;
        }
        Rebuild();
    }

    /// <summary>
    /// Opens every folder on the way down to <paramref name="node"/>, selects its row and returns it.
    /// Null if the folder isn't part of this tree.
    /// </summary>
    public TreeRow? Reveal(DirNode node)
    {
        var chain = new List<DirNode>();
        for (DirNode? n = node; n != null; n = n.Parent) chain.Add(n);
        chain.Reverse();
        if (chain.Count == 0 || !ReferenceEquals(chain[0], Root.Node)) return null;

        TreeRow row = Root;
        for (int i = 1; i < chain.Count; i++)
        {
            row.IsExpanded = true;
            ChildrenOf(row);                       // makes sure the child rows exist
            if (chain[i].Tag is not TreeRow next) return null;
            row = next;
        }
        Rebuild();
        Selected = row;
        return row;
    }

    public Task ExpandAsync(TreeRow row) => row.IsExpanded ? Task.CompletedTask : ToggleAsync(row);

    public Task CollapseAsync(TreeRow row) => row.IsExpanded ? ToggleAsync(row) : Task.CompletedTask;

    /// <summary>
    /// Brings the rows back in line after folders or files were deleted and the underlying
    /// tree was already updated: drops their rows, moves the selection somewhere that still
    /// exists, and repaints every total.
    /// </summary>
    public void ApplyRemovals(IReadOnlyCollection<DirNode> folders, IReadOnlyCollection<FileEntry> files)
    {
        foreach (var folder in folders)
        {
            if (Selected is { } selected &&
                (ReferenceEquals(selected.Node, folder) || TreeEdits.IsUnder(selected.Node, folder)))
            {
                Selected = folder.Parent?.Tag as TreeRow ?? Root;
            }
        }

        foreach (var file in files)
        {
            if (file.Folder.Tag is not TreeRow folderRow) continue;
            folderRow.ChildSource = null;      // rebuild its children: the "files" row may no longer belong
            TreeRow? group = folderRow.FileGroup;
            group?.Children?.RemoveAll(row => row.Kind == RowKind.File &&
                                              string.Equals(row.File!.Name, file.Name, StringComparison.OrdinalIgnoreCase));

            if (Selected is not { } current || !ReferenceEquals(current.Node, file.Folder)) continue;
            bool wasThisFile = current.Kind == RowKind.File &&
                               string.Equals(current.File!.Name, file.Name, StringComparison.OrdinalIgnoreCase);
            bool groupGone = current.Kind != RowKind.Folder && file.Folder.OwnFiles == 0;
            if (groupGone) Selected = folderRow;
            else if (wasThisFile) Selected = group ?? folderRow;
        }

        _sortStamp++;
        Rebuild(refreshValues: true);
    }

    private void Emit(TreeRow row, List<TreeRow> rows)
    {
        rows.Add(row);
        if (!row.IsExpanded) return;
        var children = ChildrenOf(row);
        if (children == null) return;
        foreach (var child in children) Emit(child, rows);
    }

    private List<TreeRow>? ChildrenOf(TreeRow row)
    {
        if (row.Kind == RowKind.Folder)
        {
            // The scanner publishes a folder's children once; pick them up when they appear.
            DirNode[] source = row.Node.Children;
            bool wantsGroup = row.Node.OwnFiles > 0;
            if (row.Children == null || !ReferenceEquals(row.ChildSource, source) || (wantsGroup && row.FileGroup == null))
            {
                var list = new List<TreeRow>(source.Length + 1);
                foreach (var node in source)
                {
                    if (node.Tag is not TreeRow child)
                    {
                        child = new TreeRow(this, RowKind.Folder, node, row);
                        node.Tag = child;
                    }
                    list.Add(child);
                }
                if (wantsGroup) list.Add(row.FileGroup ??= new TreeRow(this, RowKind.FileGroup, row.Node, row));
                row.Children = list;
                row.ChildSource = source;
                row.SortStamp = -1;
            }
        }

        if (row.Children != null && row.SortStamp != _sortStamp)
        {
            row.Children.Sort(_comparison);
            row.SortStamp = _sortStamp;
        }
        return row.Children;
    }

    private List<TreeRow> BuildFileRows(TreeRow group, List<FileEntry> files)
    {
        files.Sort(static (a, b) => b.Size.CompareTo(a.Size));
        int shown = Math.Min(files.Count, MaxFileRows);
        var rows = new List<TreeRow>(shown + 1);
        for (int i = 0; i < shown; i++)
            rows.Add(new TreeRow(this, RowKind.File, group.Node, group, files[i]));

        if (files.Count > shown)
        {
            var more = new TreeRow(this, RowKind.More, group.Node, group);
            for (int i = shown; i < files.Count; i++)
            {
                more.MoreCount++;
                more.MoreSize += files[i].Size;
                more.MoreAllocated += files[i].Allocated;
            }
            rows.Add(more);
        }
        return rows;
    }

    private Comparison<TreeRow> BuildComparison()
    {
        SortColumn column = SortColumn;
        bool descending = Descending;
        return (a, b) =>
        {
            // The "smaller files" summary always closes its list.
            if (a.Kind == RowKind.More || b.Kind == RowKind.More)
                return (a.Kind == RowKind.More ? 1 : 0) - (b.Kind == RowKind.More ? 1 : 0);

            int result = column switch
            {
                SortColumn.Name => CompareNames(a, b),
                SortColumn.Size => a.Size.CompareTo(b.Size),
                SortColumn.Allocated => a.Allocated.CompareTo(b.Allocated),
                SortColumn.Files => a.FileCount.CompareTo(b.FileCount),
                SortColumn.Folders => a.FolderCount.CompareTo(b.FolderCount),
                SortColumn.Modified => a.LastWrite.CompareTo(b.LastWrite),
                _ => a.MetricValue.CompareTo(b.MetricValue),
            };
            if (descending) result = -result;
            // A stable tie-break keeps equal rows from swapping places on every live refresh.
            return result != 0 ? result : CompareNames(a, b);
        };
    }

    private static int CompareNames(TreeRow a, TreeRow b)
    {
        // Folders first, then the files entry.
        int rank = (a.Kind == RowKind.FileGroup ? 1 : 0) - (b.Kind == RowKind.FileGroup ? 1 : 0);
        return rank != 0 ? rank : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
    }
}
