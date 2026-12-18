namespace AdvancedSID.Core;

/// <summary>
/// Tells whether a profile disk is attached by a server, without needing a .lock file.
/// A server that has a VHD(X) attached has it open for writing. The probe opens the file for
/// reading while refusing write access to others (FileShare.Read), so Windows rejects it with a
/// sharing violation whenever anyone holds a write handle - whatever share mode that server used.
/// Read-only openers (backup, antivirus, read-only attaches) don't conflict, so they aren't
/// reported. The handle is closed immediately; the disk's contents are never read or written.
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
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.None);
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
