namespace DriveLens.Core.Scan;

/// <summary>
/// Keeps a scanned tree truthful after something in it has been deleted, without rescanning.
/// Call these only when no scan is running on the tree, and from one thread.
/// </summary>
public static class TreeEdits
{
    /// <summary>Detaches a folder and takes its totals off every folder above it.</summary>
    public static bool RemoveFolder(DirNode folder)
    {
        DirNode? parent = folder.Parent;
        if (parent == null) return false;

        DirNode[] siblings = parent.Children;
        int index = Array.IndexOf(siblings, folder);
        if (index < 0) return false;

        var remaining = new DirNode[siblings.Length - 1];
        Array.Copy(siblings, 0, remaining, 0, index);
        Array.Copy(siblings, index + 1, remaining, index, siblings.Length - index - 1);
        parent.Children = remaining.Length == 0 ? DirNode.NoChildren : remaining;

        // A link counts as one "unknown" on its parent without carrying a count of its own.
        long opaque = folder.Opaque + (folder.IsLink ? 1 : 0);
        for (DirNode? node = parent; node != null; node = node.Parent)
        {
            node.Size = Math.Max(0, node.Size - folder.Size);
            node.Allocated = Math.Max(0, node.Allocated - folder.Allocated);
            node.Files = Math.Max(0, node.Files - folder.Files);
            node.Dirs = Math.Max(0, node.Dirs - folder.Dirs - 1);
            node.Opaque = Math.Max(0, node.Opaque - opaque);
        }
        return true;
    }

    /// <summary>Takes one file off its folder and off every folder above it.</summary>
    public static void RemoveFile(DirNode folder, long size, long allocated)
    {
        folder.OwnSize = Math.Max(0, folder.OwnSize - size);
        folder.OwnAllocated = Math.Max(0, folder.OwnAllocated - allocated);
        folder.OwnFiles = Math.Max(0, folder.OwnFiles - 1);
        for (DirNode? node = folder; node != null; node = node.Parent)
        {
            node.Size = Math.Max(0, node.Size - size);
            node.Allocated = Math.Max(0, node.Allocated - allocated);
            node.Files = Math.Max(0, node.Files - 1);
        }
    }

    /// <summary>True when <paramref name="node"/> sits somewhere beneath <paramref name="ancestor"/>.</summary>
    public static bool IsUnder(DirNode node, DirNode ancestor)
    {
        for (DirNode? parent = node.Parent; parent != null; parent = parent.Parent)
        {
            if (ReferenceEquals(parent, ancestor)) return true;
        }
        return false;
    }
}
