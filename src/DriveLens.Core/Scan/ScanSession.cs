using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DriveLens.Core.Interop;

namespace DriveLens.Core.Scan;

public enum ScanState
{
    Running,
    Completed,
    Cancelled,
}

/// <summary>
/// A running or finished scan of one folder tree. Worker threads read directories in
/// parallel and add each folder's totals to every ancestor as they go, so the tree can be
/// displayed and re-sorted live while the scan is still in flight.
/// </summary>
public sealed class ScanSession
{
    public const int LargestFileCount = 500;
    private const uint BufferSize = 64 * 1024;

    private readonly record struct Work(DirNode Node, string Path);

    private sealed class ExtAgg
    {
        public long Count, Size, Allocated;
    }

    private sealed class WorkerState
    {
        public readonly Dictionary<string, ExtAgg> Extensions = new(StringComparer.OrdinalIgnoreCase);
        public readonly PriorityQueue<FileEntry, long> Largest = new();
        public readonly List<DirNode> Children = new(64);
    }

    private readonly BlockingCollection<Work> _queue = new(new ConcurrentStack<Work>());
    private readonly CancellationTokenSource _cancel = new();
    private readonly Stopwatch _clock = new();
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WorkerState[] _workers;

    private int _pending = 1;
    private int _liveWorkers;
    private long _files, _dirs, _bytes, _allocated, _errors;
    private volatile string _currentPath;
    private volatile ScanState _state = ScanState.Running;

    private ScanSession(string rootPath, int threads)
        : this(new DirNode(rootPath, null), threads)
    {
    }

    private ScanSession(DirNode root, int threads)
    {
        RootPath = root.Name;
        Root = root;
        _currentPath = root.Name;
        _workers = new WorkerState[threads];
        _liveWorkers = threads;
    }

    public string RootPath { get; }
    public DirNode Root { get; }

    public ScanState State => _state;
    public bool IsRunning => _state == ScanState.Running;
    public long FilesSeen => Interlocked.Read(ref _files);
    public long FoldersSeen => Interlocked.Read(ref _dirs);
    public long BytesSeen => Interlocked.Read(ref _bytes);
    public long AllocatedSeen => Interlocked.Read(ref _allocated);
    public long Errors => Interlocked.Read(ref _errors);
    public string CurrentPath => _currentPath;
    public TimeSpan Elapsed => _clock.Elapsed;
    public int ThreadCount => _workers.Length;

    /// <summary>Completes when every worker has stopped, whether the scan finished or was cancelled.</summary>
    public Task Completion => _done.Task;

    /// <summary>Largest files found, biggest first. Filled in when the scan ends.</summary>
    public IReadOnlyList<FileEntry> LargestFiles { get; private set; } = [];

    /// <summary>Totals per extension, biggest first. Filled in when the scan ends.</summary>
    public IReadOnlyList<ExtensionStat> Extensions { get; private set; } = [];

    public static string NormalizeRoot(string path)
    {
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (root != null && full.Length > root.Length) full = full.TrimEnd('\\');
        return full;
    }

    public static ScanSession Start(string rootPath, int threads)
    {
        threads = Math.Clamp(threads, 1, 64);
        var session = new ScanSession(NormalizeRoot(rootPath), threads);
        session._queue.Add(new Work(session.Root, session.RootPath));
        session._clock.Start();
        for (int i = 0; i < threads; i++)
        {
            var state = session._workers[i] = new WorkerState();
            var thread = new Thread(session.WorkerMain)
            {
                IsBackground = true,
                Name = "DriveLens scan " + i,
            };
            thread.Start(state);
        }
        return session;
    }

    /// <summary>
    /// Wraps a tree that was put together some other way (the sample data) as a scan that has
    /// already finished. No threads are started and the disk is never read.
    /// </summary>
    internal static ScanSession FromTree(DirNode root, IReadOnlyList<FileEntry> largestFiles,
        IReadOnlyList<ExtensionStat> extensions, long unreadableFolders)
    {
        var session = new ScanSession(root, 1)
        {
            LargestFiles = largestFiles,
            Extensions = extensions,
            _files = root.Files,
            _dirs = root.Dirs,
            _bytes = root.Size,
            _allocated = root.Allocated,
            _errors = unreadableFolders,
            _pending = 0,
            _liveWorkers = 0,
            _state = ScanState.Completed,
        };
        session._done.TrySetResult();
        return session;
    }

    public void Cancel()
    {
        try { _cancel.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private unsafe void WorkerMain(object? arg)
    {
        var state = (WorkerState)arg!;
        byte* buffer = (byte*)NativeMemory.Alloc(BufferSize);
        try
        {
            var token = _cancel.Token;
            while (true)
            {
                Work work;
                try
                {
                    if (!_queue.TryTake(out work, Timeout.Infinite, token)) break;
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }

                try
                {
                    ScanDirectory(work, state, buffer);
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref _errors);
                }

                if (Interlocked.Decrement(ref _pending) == 0) _queue.CompleteAdding();
            }
        }
        finally
        {
            NativeMemory.Free(buffer);
            if (Interlocked.Decrement(ref _liveWorkers) == 0) Finish();
        }
    }

    private unsafe void ScanDirectory(Work work, WorkerState state, byte* buffer)
    {
        DirNode node = work.Node;
        string path = work.Path;
        _currentPath = path;

        var reader = new DirReader(buffer, BufferSize);
        if (!reader.Open(path))
        {
            node.Flags |= reader.Error == Native.ERROR_ACCESS_DENIED ? NodeFlags.AccessDenied : NodeFlags.Error;
            Interlocked.Increment(ref _errors);
            for (var n = node; n != null; n = n.Parent) Interlocked.Increment(ref n.Opaque);
            return;
        }

        long ownSize = 0, ownAllocated = 0, newestWrite = 0;
        int ownFiles = 0, links = 0;
        var kids = state.Children;
        kids.Clear();
        var extensions = state.Extensions.GetAlternateLookup<ReadOnlySpan<char>>();
        var largest = state.Largest;

        try
        {
            while (reader.MoveNext())
            {
                ReadOnlySpan<char> name = reader.Name;
                if (reader.IsDirectory)
                {
                    if (name is "." or "..") continue;

                    var child = new DirNode(name.ToString(), node) { LastWrite = reader.LastWrite };
                    uint attributes = reader.Attributes;
                    NodeFlags flags = NodeFlags.None;
                    if ((attributes & Native.FILE_ATTRIBUTE_HIDDEN) != 0) flags |= NodeFlags.Hidden;
                    if ((attributes & Native.FILE_ATTRIBUTE_SYSTEM) != 0) flags |= NodeFlags.System;
                    if (reader.IsLink)
                    {
                        flags |= NodeFlags.Link | NodeFlags.Scanned;
                        links++;
                    }
                    child.Flags = flags;
                    kids.Add(child);
                    continue;
                }

                long size = reader.Size;
                long allocated = reader.Allocated;
                long written = reader.LastWrite;
                ownSize += size;
                ownAllocated += allocated;
                ownFiles++;
                if (written > newestWrite) newestWrite = written;

                int dot = name.LastIndexOf('.');
                ReadOnlySpan<char> extension = dot > 0 && dot < name.Length - 1 && name.Length - dot <= 16
                    ? name[dot..]
                    : default;
                if (!extensions.TryGetValue(extension, out var agg))
                {
                    agg = new ExtAgg();
                    state.Extensions[extension.ToString().ToLowerInvariant()] = agg;
                }
                agg.Count++;
                agg.Size += size;
                agg.Allocated += allocated;

                if (size > 0)
                {
                    if (largest.Count < LargestFileCount)
                    {
                        largest.Enqueue(NewEntry(node, name, size, allocated, written), size);
                    }
                    else if (largest.TryPeek(out _, out long smallest) && size > smallest)
                    {
                        largest.EnqueueDequeue(NewEntry(node, name, size, allocated, written), size);
                    }
                }
            }
        }
        finally
        {
            reader.Dispose();
        }

        bool partial = reader.Error != 0;
        if (partial)
        {
            node.Flags |= reader.Error == Native.ERROR_ACCESS_DENIED ? NodeFlags.AccessDenied : NodeFlags.Error;
            Interlocked.Increment(ref _errors);
        }

        DirNode[] children = kids.Count == 0 ? DirNode.NoChildren : kids.ToArray();
        node.OwnSize = ownSize;
        node.OwnAllocated = ownAllocated;
        node.OwnFiles = ownFiles;
        node.Children = children;
        node.Flags |= NodeFlags.Scanned;

        int opaque = links + (partial ? 1 : 0);
        for (var n = node; n != null; n = n.Parent)
        {
            if (ownSize != 0) Interlocked.Add(ref n.Size, ownSize);
            if (ownAllocated != 0) Interlocked.Add(ref n.Allocated, ownAllocated);
            if (ownFiles != 0) Interlocked.Add(ref n.Files, ownFiles);
            if (children.Length != 0) Interlocked.Add(ref n.Dirs, children.Length);
            if (opaque != 0) Interlocked.Add(ref n.Opaque, opaque);
            if (newestWrite != 0) RaiseTo(ref n.LastWrite, newestWrite);
        }

        Interlocked.Add(ref _files, ownFiles);
        Interlocked.Add(ref _dirs, children.Length);
        Interlocked.Add(ref _bytes, ownSize);
        Interlocked.Add(ref _allocated, ownAllocated);

        foreach (var child in children)
        {
            if (child.IsLink) continue;
            Interlocked.Increment(ref _pending);
            _queue.Add(new Work(child, PathUtil.Combine(path, child.Name)));
        }
    }

    private static FileEntry NewEntry(DirNode folder, ReadOnlySpan<char> name, long size, long allocated, long written) =>
        new() { Folder = folder, Name = name.ToString(), Size = size, Allocated = allocated, LastWrite = written };

    private static void RaiseTo(ref long target, long value)
    {
        long current;
        while (value > (current = Volatile.Read(ref target)))
        {
            if (Interlocked.CompareExchange(ref target, value, current) == current) break;
        }
    }

    private void Finish()
    {
        _clock.Stop();

        var merged = new Dictionary<string, ExtensionStat>(StringComparer.OrdinalIgnoreCase);
        var files = new List<FileEntry>();
        foreach (var worker in _workers)
        {
            if (worker == null) continue;
            foreach (var (extension, agg) in worker.Extensions)
            {
                if (!merged.TryGetValue(extension, out var stat))
                {
                    stat = new ExtensionStat { Extension = extension, Category = FileTypes.Categorize(extension) };
                    merged[extension] = stat;
                }
                stat.Count += agg.Count;
                stat.Size += agg.Size;
                stat.Allocated += agg.Allocated;
            }
            while (worker.Largest.TryDequeue(out var entry, out _)) files.Add(entry);
            worker.Extensions.Clear();
        }

        files.Sort(static (a, b) => b.Size.CompareTo(a.Size));
        if (files.Count > LargestFileCount) files.RemoveRange(LargestFileCount, files.Count - LargestFileCount);
        LargestFiles = files;

        var extensionList = merged.Values.ToList();
        extensionList.Sort(static (a, b) => b.Size.CompareTo(a.Size));
        Extensions = extensionList;

        _state = _cancel.IsCancellationRequested && Volatile.Read(ref _pending) > 0
            ? ScanState.Cancelled
            : ScanState.Completed;
        _done.TrySetResult();
    }

    /// <summary>
    /// The topmost folders that hold no files anywhere beneath them. A folder inside an
    /// already-listed empty folder is not repeated.
    /// </summary>
    public static List<DirNode> FindEmptyFolders(DirNode root, int limit = 20000)
    {
        var result = new List<DirNode>();
        var stack = new Stack<DirNode>();
        stack.Push(root);
        while (stack.Count > 0 && result.Count < limit)
        {
            var node = stack.Pop();
            foreach (var child in node.Children)
            {
                if (child.IsLink || child.IsUnreadable) continue;
                if (child.IsEmpty) result.Add(child);
                else stack.Push(child);
            }
        }
        return result;
    }
}
