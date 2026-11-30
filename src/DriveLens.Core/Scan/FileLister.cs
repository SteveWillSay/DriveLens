using System.Runtime.InteropServices;

namespace DriveLens.Core.Scan;

/// <summary>Lists the files directly inside one folder, read fresh from disk when a row is opened.</summary>
public static class FileLister
{
    public static unsafe List<FileEntry> List(DirNode folder)
    {
        if (Sample.SampleData.Enabled) return Sample.SampleData.FilesIn(folder);

        const uint bufferSize = 64 * 1024;
        var result = new List<FileEntry>(Math.Max(folder.OwnFiles, 4));
        byte* buffer = (byte*)NativeMemory.Alloc(bufferSize);
        try
        {
            var reader = new DirReader(buffer, bufferSize);
            if (!reader.Open(folder.FullPath)) return result;
            try
            {
                while (reader.MoveNext())
                {
                    if (reader.IsDirectory) continue;
                    result.Add(new FileEntry
                    {
                        Folder = folder,
                        Name = reader.Name.ToString(),
                        Size = reader.Size,
                        Allocated = reader.Allocated,
                        LastWrite = reader.LastWrite,
                    });
                }
            }
            finally
            {
                reader.Dispose();
            }
        }
        finally
        {
            NativeMemory.Free(buffer);
        }
        return result;
    }
}
