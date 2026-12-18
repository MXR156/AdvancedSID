using System.Globalization;
using System.Text;

namespace AdvancedSID.Core;

public static class CsvExporter
{
    public static void Export(ScanResult result, IEnumerable<UserRecord> users, string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", new[]
        {
            "UserName", "DisplayName", "Account", "AccountStatus", "SID", "Location", "ContainerType",
            "Folder", "Disks", "DiskSizeGB", "LastModified", "Locked", "LockedHow", "LockServers", "LockFiles", "DiskAttached", "LoggedOnTo", "LockMismatch", "Old",
        }.Select(Escape)));

        foreach (var user in users)
        {
            foreach (var c in user.Containers)
            {
                sb.AppendLine(string.Join(",", new[]
                {
                    user.UserName,
                    user.Directory.DisplayName ?? string.Empty,
                    user.Directory.AccountName ?? string.Empty,
                    AccountStatus(user),
                    user.Sid ?? string.Empty,
                    c.Location.Name,
                    c.Location.Type.ToString(),
                    c.FolderPath,
                    string.Join("; ", c.Disks.Select(d => d.Name)),
                    (c.DiskSize / 1024d / 1024d / 1024d).ToString("0.00", CultureInfo.InvariantCulture),
                    c.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    c.IsInUse ? "Yes" : "No",
                    LockedHow(c),
                    string.Join("; ", c.Locks.Select(l => l.Lock?.Server ?? "(unknown)")),
                    string.Join("; ", c.Locks.Select(l => l.Name)),
                    DiskInUse(c),
                    user.SessionsChecked ? string.Join("; ", user.Sessions.Select(s => $"{s.ShortServer} ({s.Session.State})")) : string.Empty,
                    user.LockMismatch ?? string.Empty,
                    user.IsOld(c) ? "Old folder" : c.HasOldDisk ? "Old disk file" : string.Empty,
                }.Select(Escape)));
            }
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    private static string LockedHow(ProfileContainer c) => (c.IsLocked, c.IsDiskInUse) switch
    {
        (true, true) => "Lock file + disk attached",
        (true, false) => "Lock file",
        (false, true) => "Disk attached",
        _ => string.Empty,
    };

    private static string DiskInUse(ProfileContainer c)
    {
        var disks = c.Disks.ToList();
        if (disks.Count == 0 || disks.All(d => d.Use == DiskUse.NotChecked))
        {
            return string.Empty;
        }

        return disks.Any(d => d.Use == DiskUse.InUse) ? "Yes"
            : disks.Any(d => d.Use == DiskUse.Unknown) ? "Unknown" : "No";
    }

    public static string AccountStatus(UserRecord user) => user.Directory.State switch
    {
        DirectoryLookupState.NotLookedUp => "Not looked up",
        DirectoryLookupState.NotFound => "Orphaned",
        DirectoryLookupState.Error => "Unknown",
        _ => user.Directory.Enabled switch
        {
            false => "Disabled",
            true => "Enabled",
            null => "Found",
        },
    };

    private static string Escape(string value) =>
        value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
}
