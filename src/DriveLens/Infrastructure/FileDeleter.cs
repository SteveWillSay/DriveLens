using System.Runtime.InteropServices;

namespace DriveLens.Infrastructure;

/// <summary>
/// Deletes files and folders through the Windows shell — the same machinery File Explorer
/// uses — so items go to the Recycle Bin, Windows shows its usual progress and error
/// windows, and the deletion appears in Explorer's Undo.
/// </summary>
internal static class FileDeleter
{
    private const uint FOF_NOCONFIRMATION = 0x0010;          // we ask our own, more specific question first
    private const uint FOF_ALLOWUNDO = 0x0040;
    private const uint FOF_WANTNUKEWARNING = 0x4000;         // still warn if an item can't be recycled
    private const uint FOFX_SHOWELEVATIONPROMPT = 0x00040000;
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;

    /// <summary>
    /// Runs the deletion on its own thread so the app stays responsive during a long one.
    /// Completes whether the items were deleted, refused or the user cancelled; callers
    /// should look at the disk afterwards to see what actually went.
    /// </summary>
    public static Task DeleteAsync(IReadOnlyList<string> paths, bool recycle, nint owner)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Run(paths, recycle, owner);
            }
            catch (Exception)
            {
                // Cancelling or a refusal surfaces as a COM error; the disk check afterwards tells the truth.
            }
            finally
            {
                done.TrySetResult();
            }
        })
        {
            IsBackground = true,
            Name = "DriveLens delete",
        };
        thread.SetApartmentState(ApartmentState.STA);   // the shell requires it
        thread.Start();
        return done.Task;
    }

    private static void Run(IReadOnlyList<string> paths, bool recycle, nint owner)
    {
        var operation = (IFileOperation)new FileOperation();
        try
        {
            uint flags = FOF_NOCONFIRMATION | FOFX_SHOWELEVATIONPROMPT;
            if (recycle) flags |= FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOF_WANTNUKEWARNING;
            operation.SetOperationFlags(flags);
            if (owner != 0) operation.SetOwnerWindow(owner);

            Guid shellItemId = typeof(IShellItem).GUID;
            int queued = 0;
            foreach (string path in paths)
            {
                if (SHCreateItemFromParsingName(path, 0, ref shellItemId, out IShellItem? item) != 0 || item == null)
                    continue;   // already gone, or a path the shell can't address
                try
                {
                    operation.DeleteItem(item, 0);
                    queued++;
                }
                finally
                {
                    Marshal.ReleaseComObject(item);
                }
            }
            if (queued > 0) operation.PerformOperations();
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
        }
    }

    [ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    private class FileOperation
    {
    }

    // Method order must match the native interface exactly; unused ones are still declared.
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        uint Advise(nint sink);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint owner);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, nint sink);
        void RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, nint sink);
        void MoveItems(nint items, IShellItem destination);
        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? copyName, nint sink);
        void CopyItems(nint items, IShellItem destination);
        void DeleteItem(IShellItem item, nint sink);
        void DeleteItems(nint items);
        void NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? template, nint sink);
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetAnyOperationsAborted();
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint bindContext, ref Guid handler, ref Guid iid, out nint result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint kind, out nint name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);
}
