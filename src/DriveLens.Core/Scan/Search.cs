using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace DriveLens.Core.Scan;

/// <summary>
/// Decides whether a name matches what the user typed. Plain text matches anywhere in the
/// name; text with * or ? is treated as a whole-name pattern (so *.zip means "ends in .zip").
/// Case never matters.
/// </summary>
public sealed class NameMatcher
{
    private readonly string _text;
    private readonly bool _pattern;

    private NameMatcher(string text, bool pattern)
    {
        _text = text;
        _pattern = pattern;
    }

    /// <summary>The query as typed, trimmed.</summary>
    public string Query => _text;

    /// <summary>Returns null for an empty query, meaning "no filter".</summary>
    public static NameMatcher? Create(string? query)
    {
        string text = (query ?? "").Trim();
        if (text.Length == 0) return null;
        return new NameMatcher(text, text.Contains('*') || text.Contains('?'));
    }

    public bool Matches(ReadOnlySpan<char> name) => _pattern
        ? FileSystemName.MatchesSimpleExpression(_text, name, ignoreCase: true)
        : name.Contains(_text, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// For lists that show whole paths: plain text may match anywhere in the path, while a
    /// pattern still applies to the name alone.
    /// </summary>
    public bool MatchesPath(string fullPath, ReadOnlySpan<char> name) => _pattern
        ? Matches(name)
        : fullPath.Contains(_text, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Finds folders by name. Folders are all in memory, so this is immediate.</summary>
public static class FolderSearch
{
    /// <summary>The matching folders, largest first, capped at <paramref name="limit"/>.</summary>
    public static List<DirNode> Find(DirNode root, NameMatcher matcher, int limit, out int totalMatches)
    {
        var best = new PriorityQueue<DirNode, long>();
        int total = 0;
        var stack = new Stack<DirNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            DirNode node = stack.Pop();
            foreach (DirNode child in node.Children)
            {
                if (matcher.Matches(child.Name))
                {
                    total++;
                    if (best.Count < limit) best.Enqueue(child, child.Size);
                    else if (best.TryPeek(out _, out long smallest) && child.Size > smallest) best.EnqueueDequeue(child, child.Size);
                }
                if (child.Children.Length > 0) stack.Push(child);
            }
        }

        var result = new List<DirNode>(best.Count);
        while (best.TryDequeue(out DirNode? node, out _)) result.Add(node);
        result.Sort(static (a, b) => b.Size.CompareTo(a.Size));
        totalMatches = total;
        return result;
    }
}

/// <summary>
/// Finds files by name. File names aren't kept in memory after a scan, so this re-reads the
/// folders that hold files — in parallel, and usually from the disk cache the scan just warmed.
/// Results can be sampled while it runs.
/// </summary>
public sealed class FileSearch
{
    private const uint BufferSize = 64 * 1024;

    private readonly NameMatcher _matcher;
    private readonly int _limit;
    private readonly PriorityQueue<FileEntry, long> _best = new();
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly int _total;
    private int _visited;
    private long _matches;
    private int _version;

    public FileSearch(DirNode root, NameMatcher matcher, int limit, int threads)
    {
        _matcher = matcher;
        _limit = Math.Max(1, limit);

        var folders = new List<DirNode>();
        var stack = new Stack<DirNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            DirNode node = stack.Pop();
            if (node.OwnFiles > 0 && !node.IsLink && !node.IsUnreadable) folders.Add(node);
            foreach (DirNode child in node.Children) stack.Push(child);
        }
        _total = folders.Count;
        Completion = Task.Run(() => Run(folders, Math.Clamp(threads, 1, 32)));
    }

    public Task Completion { get; }

    /// <summary>Files matched so far, including any beyond the result limit.</summary>
    public long Matches => Interlocked.Read(ref _matches);

    /// <summary>0–1: how many of the folders that hold files have been read.</summary>
    public double Progress => _total == 0 ? 1 : Math.Min(1d, (double)Volatile.Read(ref _visited) / _total);

    /// <summary>Changes whenever the best-results set changes; lets callers skip needless refreshes.</summary>
    public int Version => Volatile.Read(ref _version);

    public void Cancel()
    {
        try { _cancel.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>The largest matches found so far, biggest first.</summary>
    public List<FileEntry> Snapshot()
    {
        List<FileEntry> list;
        lock (_gate)
        {
            list = new List<FileEntry>(_best.Count);
            foreach (var (entry, _) in _best.UnorderedItems) list.Add(entry);
        }
        list.Sort(static (a, b) => b.Size.CompareTo(a.Size));
        return list;
    }

    private unsafe void Run(List<DirNode> folders, int threads)
    {
        try
        {
            Parallel.ForEach(folders,
                new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = _cancel.Token },
                static () => (nint)NativeMemory.Alloc(BufferSize),
                (folder, _, buffer) =>
                {
                    ReadFolder(folder, (byte*)buffer);
                    Interlocked.Increment(ref _visited);
                    return buffer;
                },
                static buffer => NativeMemory.Free((void*)buffer));
        }
        catch (OperationCanceledException)
        {
            // The query changed or the scan was replaced; whatever was found is simply dropped.
        }
    }

    private unsafe void ReadFolder(DirNode folder, byte* buffer)
    {
        if (Sample.SampleData.Enabled)
        {
            foreach (FileEntry file in Sample.SampleData.FilesIn(folder))
            {
                if (_matcher.Matches(file.Name)) Offer(folder, file.Name, file.Size, file.Allocated, file.LastWrite);
            }
            return;
        }

        var reader = new DirReader(buffer, BufferSize);
        if (!reader.Open(folder.FullPath)) return;
        try
        {
            while (reader.MoveNext())
            {
                if (reader.IsDirectory) continue;
                ReadOnlySpan<char> name = reader.Name;
                if (_matcher.Matches(name)) Offer(folder, name, reader.Size, reader.Allocated, reader.LastWrite);
            }
        }
        finally
        {
            reader.Dispose();
        }
    }

    /// <summary>Counts a match and keeps it if it is among the largest seen so far.</summary>
    private void Offer(DirNode folder, ReadOnlySpan<char> name, long size, long allocated, long lastWrite)
    {
        Interlocked.Increment(ref _matches);
        lock (_gate)
        {
            if (_best.Count >= _limit)
            {
                if (!_best.TryPeek(out _, out long smallest) || size <= smallest) return;
                _best.Dequeue();
            }
            _best.Enqueue(new FileEntry
            {
                Folder = folder,
                Name = name.ToString(),
                Size = size,
                Allocated = allocated,
                LastWrite = lastWrite,
            }, size);
            _version++;
        }
    }
}
