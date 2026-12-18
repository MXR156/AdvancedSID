using System.Text;
using AdvancedSID.Core;
using Xunit;

namespace AdvancedSID.Core.Tests;

/// <summary>Detecting logged-on users without .lock files (no Cloud Cache).</summary>
public sealed class InUseTests : IDisposable
{
    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-2001";
    private const string OtherSid = "S-1-5-21-1111111111-2222222222-3333333333-2002";

    private readonly string root = Path.Combine(Path.GetTempPath(), "advsid-inuse-" + Guid.NewGuid().ToString("N"));
    private readonly List<FileStream> held = new();
    private readonly StorageLocation profiles;
    private readonly StorageLocation office;

    public InUseTests()
    {
        profiles = new StorageLocation { Key = "1", Name = "User Profiles", ShortName = "P", Type = ContainerType.Profile, Path = Path.Combine(root, "Profiles") };
        office = new StorageLocation { Key = "2", Name = "Office Profiles", ShortName = "O", Type = ContainerType.Office, Path = Path.Combine(root, "Office") };
    }

    private StorageLocation[] Locations => new[] { profiles, office };

    public void Dispose()
    {
        held.ForEach(s => s.Dispose());
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Creates a container with no .lock file; optionally holds the disk open like an attached VHDX.</summary>
    private string MakeContainer(StorageLocation loc, string sid, string user, string prefix, bool attached, string? lockServer = null)
    {
        var dir = Directory.CreateDirectory(Path.Combine(loc.Path, $"{sid}_{user}")).FullName;
        var disk = Path.Combine(dir, $"{prefix}_{user}.VHDX");
        File.WriteAllBytes(disk, new byte[64]);
        if (lockServer is not null)
        {
            File.WriteAllBytes(disk + ".lock", Encoding.Unicode.GetBytes("  " + lockServer + new string(' ', 50)));
        }

        if (attached)
        {
            held.Add(new FileStream(disk, FileMode.Open, FileAccess.ReadWrite, FileShare.None));
        }

        return disk;
    }

    private ScanResult Scan(bool check = true) => new ProfileScanner { CheckDisksInUse = check }.Scan(Locations);

    private static SessionHostResult Host(string server, params RemoteSession[] sessions) =>
        new(server, new SessionQueryResult { Sessions = sessions });

    [Fact]
    public void Probe_tells_free_attached_and_missing_disks_apart()
    {
        var free = MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: false);
        var attached = MakeContainer(office, Sid, "Jane.Doe", "ODFC", attached: true);

        Assert.Equal(DiskUse.Free, DiskProbe.Check(free).Use);
        Assert.Equal(DiskUse.InUse, DiskProbe.Check(attached).Use);
        var (use, error) = DiskProbe.Check(Path.Combine(root, "missing.vhdx"));
        Assert.Equal(DiskUse.Unknown, use);
        Assert.NotNull(error);
    }

    [Fact]
    public void Probe_detects_a_writer_that_allows_sharing()
    {
        // Windows share-mode semantics (checked on the Windows CI runner): a host can attach the
        // disk with a permissive share mode; it still holds write access, so the probe must fail.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var disk = MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: false);
        using (new FileStream(disk, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.Equal(DiskUse.InUse, DiskProbe.Check(disk).Use);
        }

        Assert.Equal(DiskUse.Free, DiskProbe.Check(disk).Use);
    }

    [Fact]
    public void Probe_ignores_read_only_openers()
    {
        // e.g. backup or antivirus reading the file - not an attach.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var disk = MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: false);
        using var reader = new FileStream(disk, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        Assert.Equal(DiskUse.Free, DiskProbe.Check(disk).Use);
    }

    [Fact]
    public void Probe_does_not_change_the_disk()
    {
        var disk = MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: false);
        File.SetLastWriteTime(disk, new DateTime(2020, 1, 2, 3, 4, 5));

        DiskProbe.Check(disk);

        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5), File.GetLastWriteTime(disk));
        Assert.Equal(64, new FileInfo(disk).Length);
    }

    [Fact]
    public void Scan_finds_attached_disk_without_any_lock_file()
    {
        MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: true);
        MakeContainer(office, Sid, "Jane.Doe", "ODFC", attached: true);
        MakeContainer(profiles, OtherSid, "John.Smith", "Profile", attached: false);

        var users = Scan().Users;
        var jane = users.Single(u => u.Sid == Sid);
        var john = users.Single(u => u.Sid == OtherSid);

        Assert.False(jane.IsLocked);
        Assert.True(jane.IsDiskInUse);
        Assert.All(jane.Containers, c => Assert.True(c.IsInUse));
        Assert.False(jane.HasLockMismatch);
        Assert.False(john.IsDiskInUse);
        Assert.Equal(DiskUse.Free, Assert.Single(john.Containers[0].Disks).Use);
    }

    [Fact]
    public void Check_can_be_turned_off()
    {
        MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: true);

        var jane = Assert.Single(Scan(check: false).Users);

        Assert.False(jane.IsDiskInUse);
        Assert.Equal(DiskUse.NotChecked, Assert.Single(jane.Containers[0].Disks).Use);
    }

    [Fact]
    public void Old_disk_files_are_not_probed()
    {
        var disk = MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: false);
        File.WriteAllBytes(disk + ".old", new byte[8]);

        var file = Scan().Users.Single().Containers[0].Files.Single(f => f.Kind == ProfileFileKind.OldDisk);

        Assert.Equal(DiskUse.NotChecked, file.Use);
    }

    [Fact]
    public void Attached_disk_counts_as_locked_for_the_mismatch_check()
    {
        // Office has a Cloud Cache lock; the profile disk has no lock but is attached: consistent.
        MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: true);
        MakeContainer(office, Sid, "Jane.Doe", "ODFC", attached: false, lockServer: "HOST-1");

        Assert.False(Scan().Users.Single().HasLockMismatch);
    }

    [Fact]
    public void Free_disk_next_to_a_locked_one_is_still_a_mismatch()
    {
        MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: false);
        MakeContainer(office, Sid, "Jane.Doe", "ODFC", attached: false, lockServer: "HOST-1");

        Assert.True(Scan().Users.Single().HasLockMismatch);
    }

    [Fact]
    public void Rescan_keeps_probing_and_keeps_sessions()
    {
        MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: true);
        var jane = Scan().Users.Single();
        SessionHosts.Assign(new[] { jane }, new[] { Host("HOST-1.contoso.local", new RemoteSession(2, "Jane.Doe", "CONTOSO", "Active")) });

        var fresh = ProfileScanner.RescanUser(jane, Locations, checkDisksInUse: true);

        Assert.True(fresh.IsDiskInUse);
        Assert.True(fresh.SessionsChecked);
        Assert.Equal(new[] { "HOST-1" }, fresh.SessionServers);
    }

    [Fact]
    public void Parses_session_host_list()
    {
        Assert.Equal(
            new[] { "AVD-01", "AVD-02", "AVD-*" },
            SessionHosts.ParseList("AVD-01, avd-01; \\\\AVD-02\r\n  AVD-*  ,,"));
        Assert.Empty(SessionHosts.ParseList(null));
        Assert.Empty(SessionHosts.ParseList("  "));
    }

    [Fact]
    public void Resolves_patterns_and_removes_duplicates()
    {
        var errors = new List<string>();
        var hosts = SessionHosts.Resolve(
            new[] { "AVD-01", "AVD-*", "OLD-*", "BAD-*" },
            pattern => pattern switch
            {
                "AVD-*" => new[] { "AVD-01.contoso.local", "AVD-02.contoso.local" },
                "BAD-*" => throw new InvalidOperationException("LDAP down"),
                _ => Array.Empty<string>(),
            },
            errors);

        Assert.Equal(new[] { "AVD-01.contoso.local", "AVD-02.contoso.local" }, hosts);
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Contains("OLD-*"));
        Assert.Contains(errors, e => e.Contains("LDAP down"));
    }

    [Fact]
    public void Query_all_reports_failures_without_throwing()
    {
        var results = SessionHosts.QueryAll(new[] { "A", "B", "C" }, h => h switch
        {
            "A" => new SessionQueryResult(),
            "B" => SessionQueryResult.Failed("offline"),
            _ => throw new InvalidOperationException("boom"),
        });

        Assert.Equal(new[] { "A", "B", "C" }, results.Select(r => r.Server));
        Assert.True(results[0].Result.Success);
        Assert.Equal("offline", results[1].Result.Error);
        Assert.Equal("boom", results[2].Result.Error);
    }

    [Fact]
    public void Assigns_sessions_by_folder_name_or_ad_account_only()
    {
        MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: true);
        MakeContainer(profiles, OtherSid, "John.Smith", "Profile", attached: true);
        var users = Scan().Users;
        var jane = users.Single(u => u.Sid == Sid);
        var john = users.Single(u => u.Sid == OtherSid);
        john.Directory = new DirectoryUser { State = DirectoryLookupState.Found, AccountName = @"CONTOSO\jsmith" };

        SessionHosts.Assign(users, new[]
        {
            Host("HOST-1.contoso.local", new RemoteSession(2, "JANE.DOE", "CONTOSO", "Active"), new RemoteSession(3, "Jane.Doe2", "CONTOSO", "Active")),
            Host("HOST-2.contoso.local", new RemoteSession(5, "jsmith", "CONTOSO", "Disconnected")),
            new SessionHostResult("HOST-3", SessionQueryResult.Failed("offline")),
        });

        var janeSession = Assert.Single(jane.Sessions);
        Assert.Equal("HOST-1", janeSession.ShortServer);
        Assert.Equal(2, janeSession.Session.SessionId);
        Assert.Equal(new[] { "HOST-2" }, john.SessionServers);
        Assert.False(jane.LockedWithoutSession);
    }

    [Fact]
    public void Flags_attached_disk_with_no_session_anywhere()
    {
        MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: true);
        var jane = Scan().Users.Single();
        Assert.False(jane.LockedWithoutSession); // hosts not checked yet

        SessionHosts.Assign(new[] { jane }, new[] { Host("HOST-1", new RemoteSession(4, "Someone.Else", "CONTOSO", "Active")) });

        Assert.True(jane.SessionsChecked);
        Assert.False(jane.IsLoggedOn);
        Assert.True(jane.LockedWithoutSession);
    }

    [Fact]
    public void Locked_means_lock_file_or_attached_disk()
    {
        MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: false, lockServer: "HOST-1"); // Cloud Cache lock only
        MakeContainer(profiles, OtherSid, "John.Smith", "Profile", attached: true);                // attached only
        MakeContainer(profiles, "S-1-5-21-1111111111-2222222222-3333333333-2003", "Free.User", "Profile", attached: false);
        var users = Scan().Users;

        Assert.True(users.Single(u => u.Sid == Sid).IsInUse);
        Assert.True(users.Single(u => u.Sid == OtherSid).IsInUse);
        Assert.False(users.Single(u => u.UserName == "Free.User").IsInUse);
    }

    [Fact]
    public void Stale_lock_file_with_no_session_is_flagged()
    {
        MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: false, lockServer: "HOST-1.contoso.local");
        var jane = Scan().Users.Single();

        SessionHosts.Assign(new[] { jane }, new[] { Host("HOST-1.contoso.local") });

        Assert.True(jane.LockedWithoutSession);
    }

    [Fact]
    public void Lock_removal_session_host_checks_find_the_user_on_other_hosts()
    {
        MakeContainer(profiles, Sid, "Jane.Doe", "Profile", attached: false, lockServer: "HOST-1.contoso.local");
        var jane = Scan().Users.Single();
        var lockCheck = new[] { new ServerCheck("HOST-1.contoso.local", ServerCheckStatus.NotLoggedOn, "No session for this user.") };

        var checks = LockRemoval.SessionHostChecks(jane, new[]
        {
            Host("HOST-1", new RemoteSession(2, "Jane.Doe", "CONTOSO", "Active")), // already covered by the lock check
            Host("HOST-2.contoso.local", new RemoteSession(7, "jane.doe", "CONTOSO", "Disconnected")),
            Host("HOST-3", new RemoteSession(8, "John.Smith", "CONTOSO", "Active")),
        }, lockCheck);

        var check = Assert.Single(checks);
        Assert.Equal("HOST-2.contoso.local", check.Server);
        Assert.Equal(ServerCheckStatus.LoggedOn, check.Status);
        Assert.Contains("session 7", check.Detail);
    }
}
