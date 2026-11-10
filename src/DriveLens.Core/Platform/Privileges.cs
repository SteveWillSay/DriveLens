using System.Security.Principal;
using DriveLens.Core.Interop;

namespace DriveLens.Core.Platform;

public static class Privileges
{
    private static readonly Lazy<bool> Elevated = new(() =>
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    });

    public static bool IsElevated => Elevated.Value;

    /// <summary>
    /// When running as administrator, switches on the backup privilege so folders that deny
    /// even administrators (System Volume Information, other users' profiles) can be measured.
    /// It grants read-only traversal; nothing is modified.
    /// </summary>
    public static bool EnableBackupPrivilege()
    {
        if (!IsElevated) return false;
        if (Native.OpenProcessToken(Native.GetCurrentProcess(),
                Native.TOKEN_ADJUST_PRIVILEGES | Native.TOKEN_QUERY, out nint token) == 0)
            return false;
        try
        {
            if (Native.LookupPrivilegeValueW(null, "SeBackupPrivilege", out var luid) == 0) return false;
            var state = new Native.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = Native.SE_PRIVILEGE_ENABLED,
            };
            return Native.AdjustTokenPrivileges(token, 0, ref state, 0, 0, 0) != 0;
        }
        finally
        {
            Native.CloseHandle(token);
        }
    }
}
