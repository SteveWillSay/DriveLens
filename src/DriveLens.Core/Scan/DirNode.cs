using System.Text;

namespace DriveLens.Core.Scan;

[Flags]
public enum NodeFlags : byte
{
    None = 0,
    /// <summary>The folder's own contents have been read.</summary>
    Scanned = 1,
    /// <summary>Windows refused access to the folder.</summary>
    AccessDenied = 2,
    /// <summary>A junction or symbolic link. Not followed, so nothing is counted twice.</summary>
    Link = 4,
    /// <summary>The folder could not be read for a reason other than permissions.</summary>
    Error = 8,
    Hidden = 16,
    System = 32,
}

/// <summary>
/// One folder in a scanned tree. Only folders are kept in memory; files are summed into
/// their folder and listed on demand, which keeps multi-million-file drives cheap to hold.
/// </summary>
public sealed class DirNode
{
    public static readonly DirNode[] NoChildren = [];

    public readonly string Name;
    public readonly DirNode? Parent;

    /// <summary>Published once by the scanner, after which the array is never mutated.</summary>
    public volatile DirNode[] Children = NoChildren;

    // Files directly inside this folder.
    public long OwnSize;
    public long OwnAllocated;
    public int OwnFiles;

    // Totals for the whole subtree, including this folder's own files. Grow while scanning.
    public long Size;
    public long Allocated;
    public long Files;
    public long Dirs;

    /// <summary>Links and unreadable folders in the subtree — things whose contents are unknown.</summary>
    public long Opaque;

    /// <summary>Most recent write in the subtree, as a Windows FILETIME (UTC).</summary>
    public long LastWrite;

    public NodeFlags Flags;

    /// <summary>Slot for the UI layer to hang its row state on.</summary>
    public object? Tag;

    public DirNode(string name, DirNode? parent)
    {
        Name = name;
        Parent = parent;
    }

    public bool IsScanned => (Flags & NodeFlags.Scanned) != 0;
    public bool IsLink => (Flags & NodeFlags.Link) != 0;
    public bool IsUnreadable => (Flags & (NodeFlags.AccessDenied | NodeFlags.Error)) != 0;

    /// <summary>
    /// True when the subtree is known to hold no files at all. Only meaningful once the scan
    /// that owns this node has finished.
    /// </summary>
    public bool IsEmpty => Files == 0 && Opaque == 0 && !IsLink && !IsUnreadable;

    /// <summary>Empty, and contains no subfolders either.</summary>
    public bool IsLeafEmpty => IsEmpty && Dirs == 0;

    public int Depth
    {
        get
        {
            int d = 0;
            for (var n = Parent; n != null; n = n.Parent) d++;
            return d;
        }
    }

    public string FullPath
    {
        get
        {
            if (Parent == null) return Name;
            int depth = 0, length = 0;
            for (var n = this; n != null; n = n.Parent)
            {
                depth++;
                length += n.Name.Length + 1;
            }
            var parts = new DirNode[depth];
            int i = depth;
            for (var n = this; n != null; n = n.Parent) parts[--i] = n;

            var sb = new StringBuilder(length);
            sb.Append(parts[0].Name);
            for (i = 1; i < parts.Length; i++)
            {
                if (sb.Length > 0 && sb[^1] != '\\') sb.Append('\\');
                sb.Append(parts[i].Name);
            }
            return sb.ToString();
        }
    }

    public override string ToString() => FullPath;
}

/// <summary>A single file, produced when a folder's files are listed or ranked.</summary>
public sealed class FileEntry
{
    public required string Name { get; init; }
    public required DirNode Folder { get; init; }
    public long Size { get; init; }
    public long Allocated { get; init; }
    public long LastWrite { get; init; }

    public string FullPath => Interop.PathUtil.Combine(Folder.FullPath, Name);
}
