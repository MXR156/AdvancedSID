namespace AdvancedSID.Core;

/// <summary>
/// Tells whether a profile disk is attached by a server, without needing a .lock file.
/// When FSLogix attaches a VHD(X) straight from the share (no Cloud Cache) the session host
/// keeps it open exclusively, so any other open fails with a sharing violation. The probe
/// opens the file read-only, allowing everyone else full access, and closes it immediately.
/// It never reads or writes the disk's contents.
/// </summary>
public static class DiskProbe
{
    private const int ErrorSharingViolation = unchecked((int)0x80070020);
    private const int ErrorLockViolation = unchecked((int)0x80070021);

    /// <summary>On Linux/macOS .NET reports a share conflict as EWOULDBLOCK (only matters for the tests).</summary>
    private const int UnixWouldBlock = 11;

    public static (DiskUse Use, string? Error) Check(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
            return (DiskUse.Free, null);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return (DiskUse.InUse, null);
        }
        catch (FileNotFoundException)
        {
            return (DiskUse.Unknown, "File no longer exists.");
        }
        catch (UnauthorizedAccessException)
        {
            return (DiskUse.Unknown, "Access denied - can't tell whether it's in use.");
        }
        catch (Exception ex)
        {
            return (DiskUse.Unknown, ex.Message);
        }
    }

    private static bool IsSharingViolation(IOException ex) =>
        ex.HResult is ErrorSharingViolation or ErrorLockViolation
        || (!OperatingSystem.IsWindows() && ex.HResult == UnixWouldBlock);
}
