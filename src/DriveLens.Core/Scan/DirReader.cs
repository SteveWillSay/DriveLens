using System.Runtime.InteropServices;
using DriveLens.Core.Interop;

namespace DriveLens.Core.Scan;

/// <summary>
/// Reads one directory in bulk. Each kernel call fills a 64 KB buffer with many entries that
/// already carry size, size on disk, attributes and timestamps, so no per-file call is needed.
/// </summary>
internal unsafe ref struct DirReader
{
    private const int FullNameOffset = 68;      // FILE_FULL_DIR_INFO.FileName
    private const int IdBothNameOffset = 104;   // FILE_ID_BOTH_DIR_INFO.FileName

    private readonly byte* _buffer;
    private readonly uint _bufferSize;
    private nint _handle;
    private byte* _current;
    private int _infoClass;
    private int _nameOffset;
    private bool _firstFill;
    private bool _finished;

    /// <summary>Win32 error from opening or reading, or 0.</summary>
    public int Error;

    public DirReader(byte* buffer, uint bufferSize)
    {
        _buffer = buffer;
        _bufferSize = bufferSize;
        _handle = Native.InvalidHandle;
        _current = null;
        _infoClass = Native.FileFullDirectoryInfo;
        _nameOffset = FullNameOffset;
        _firstFill = true;
        _finished = false;
        Error = 0;
    }

    public bool Open(string path)
    {
        string extended = PathUtil.ToExtended(path);
        fixed (char* p = extended)
        {
            _handle = Native.CreateFileW(p, Native.FILE_LIST_DIRECTORY,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE,
                0, Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, 0);
        }
        if (_handle == Native.InvalidHandle)
        {
            Error = Marshal.GetLastPInvokeError();
            return false;
        }
        return true;
    }

    public bool MoveNext()
    {
        if (_finished) return false;

        if (_current != null)
        {
            uint next = *(uint*)_current;
            if (next != 0)
            {
                _current += next;
                return true;
            }
            _current = null;
        }

        while (true)
        {
            if (Native.GetFileInformationByHandleEx(_handle, _infoClass, _buffer, _bufferSize) != 0)
            {
                _firstFill = false;
                _current = _buffer;
                return true;
            }

            int error = Marshal.GetLastPInvokeError();

            // A few redirectors don't implement the "full" class; the "id both" class is the
            // one Explorer uses, so fall back to it once.
            if (_firstFill && _infoClass == Native.FileFullDirectoryInfo &&
                error is Native.ERROR_INVALID_PARAMETER or Native.ERROR_NOT_SUPPORTED or Native.ERROR_INVALID_FUNCTION)
            {
                _infoClass = Native.FileIdBothDirectoryInfo;
                _nameOffset = IdBothNameOffset;
                continue;
            }

            if (error != Native.ERROR_NO_MORE_FILES && error != Native.ERROR_FILE_NOT_FOUND) Error = error;
            _finished = true;
            return false;
        }
    }

    public readonly ReadOnlySpan<char> Name => new(_current + _nameOffset, (int)(*(uint*)(_current + 60) / 2));
    public readonly long LastWrite => *(long*)(_current + 24);
    public readonly long Size => *(long*)(_current + 40);
    public readonly long Allocated => *(long*)(_current + 48);
    public readonly uint Attributes => *(uint*)(_current + 56);

    /// <summary>For reparse points the EaSize slot holds the reparse tag.</summary>
    public readonly uint ReparseTag => *(uint*)(_current + 64);

    public readonly bool IsDirectory => (Attributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0;

    /// <summary>
    /// Junctions and symlinks stand in for another location, so walking them would count the
    /// same data twice (or loop). OneDrive-style placeholders are reparse points too but are
    /// real folders, so only "name surrogate" tags are treated as links.
    /// </summary>
    public readonly bool IsLink =>
        (Attributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 && (ReparseTag & 0x20000000) != 0;

    public void Dispose()
    {
        if (_handle != Native.InvalidHandle)
        {
            Native.CloseHandle(_handle);
            _handle = Native.InvalidHandle;
        }
    }
}
