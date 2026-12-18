namespace AdvancedSID.Core;

/// <summary>The kind of FSLogix container stored in a location.</summary>
public enum ContainerType
{
    /// <summary>Profile container (Profile_user.VHDX) or a UPD (UVHD-SID.vhdx).</summary>
    Profile,

    /// <summary>Office / ODFC container (ODFC_user.VHDX).</summary>
    Office,
}

/// <summary>A share / folder that holds one sub-folder per user.</summary>
public sealed class StorageLocation
{
    public required string Key { get; init; }

    /// <summary>Long display name, e.g. "Profile - Location 1".</summary>
    public required string Name { get; init; }

    /// <summary>Short name used for grid column headers, e.g. "Profile 1".</summary>
    public required string ShortName { get; init; }

    public required ContainerType Type { get; init; }

    public required string Path { get; init; }

    public override string ToString() => $"{Name} ({Path})";
}

public enum ProfileFileKind
{
    Disk,
    Lock,
    Meta,

    /// <summary>A VHD/VHDX renamed out of the way, e.g. "Profile_x.VHDX.old".</summary>
    OldDisk,
    Other,
}

/// <summary>Whether a profile disk is held open (attached) by a server.</summary>
public enum DiskUse
{
    /// <summary>The disk wasn't checked (the check is turned off, or it isn't a current disk).</summary>
    NotChecked,

    /// <summary>The disk could be opened, so nothing has it attached.</summary>
    Free,

    /// <summary>Another computer has the disk open exclusively: it is attached, so the profile is in use.</summary>
    InUse,

    /// <summary>The check failed for another reason (e.g. access denied), see <see cref="ProfileFile.UseError"/>.</summary>
    Unknown,
}

/// <summary>A single file inside a user's container folder.</summary>
public sealed class ProfileFile
{
    public required string FullPath { get; init; }

    public string Name => Path.GetFileName(FullPath);

    public required ProfileFileKind Kind { get; init; }

    public long Size { get; init; }

    public DateTime LastWriteTime { get; init; }

    /// <summary>Populated for <see cref="ProfileFileKind.Lock"/> files.</summary>
    public LockDetails? Lock { get; init; }

    /// <summary>For disks: whether a server has it attached (see <see cref="DiskProbe"/>).</summary>
    public DiskUse Use { get; init; }

    /// <summary>Why <see cref="Use"/> is <see cref="DiskUse.Unknown"/>.</summary>
    public string? UseError { get; init; }
}

/// <summary>What could be read out of a .lock file.</summary>
public sealed class LockDetails
{
    /// <summary>Best guess of the host holding the lock (as written in the file, often an FQDN).</summary>
    public string? Server { get; init; }

    /// <summary>Every host-like string found in the file, best first.</summary>
    public IReadOnlyList<string> Candidates { get; init; } = Array.Empty<string>();

    /// <summary>Set when the file could not be read (e.g. held open exclusively).</summary>
    public string? ReadError { get; init; }

    /// <summary>Host name without the DNS suffix, e.g. "AVD-HOST-02".</summary>
    public string? ShortServer => Server is null ? null : Server.Split('.')[0];
}

/// <summary>One user folder inside one storage location.</summary>
public sealed class ProfileContainer
{
    public required StorageLocation Location { get; init; }

    public required string FolderPath { get; init; }

    public string FolderName => Path.GetFileName(FolderPath);

    public string? Sid { get; init; }

    public required string FolderUserName { get; init; }

    public DateTime FolderLastWriteTime { get; init; }

    public List<ProfileFile> Files { get; } = new();

    public string? ScanError { get; init; }

    public IEnumerable<ProfileFile> Disks => Files.Where(f => f.Kind == ProfileFileKind.Disk);

    public IEnumerable<ProfileFile> Locks => Files.Where(f => f.Kind == ProfileFileKind.Lock);

    public bool IsLocked => Files.Any(f => f.Kind == ProfileFileKind.Lock);

    public bool HasDisk => Files.Any(f => f.Kind == ProfileFileKind.Disk);

    /// <summary>A disk in this folder is attached by a server (works without .lock files, i.e. without Cloud Cache).</summary>
    public bool IsDiskInUse => Files.Any(f => f.Use == DiskUse.InUse);

    /// <summary>Locked (.lock file) or disk attached.</summary>
    public bool IsInUse => IsLocked || IsDiskInUse;

    public long DiskSize => Disks.Sum(d => d.Size);

    /// <summary>Folder user name ends in _old / .old / -old (it may still be the user's real name - see <see cref="UserRecord.IsOld"/>).</summary>
    public bool HasOldName => FolderNameParser.IsOldName(FolderUserName);

    public bool HasOldDisk => Files.Any(f => f.Kind == ProfileFileKind.OldDisk);

    public long OldDiskSize => Files.Where(f => f.Kind == ProfileFileKind.OldDisk).Sum(f => f.Size);

    public DateTime LastWriteTime =>
        Files.Count == 0 ? FolderLastWriteTime : Files.Max(f => f.LastWriteTime);

    /// <summary>Distinct short server names holding locks on this container.</summary>
    public IEnumerable<string> LockServers =>
        Locks.Select(l => l.Lock?.ShortServer ?? "(unknown)").Distinct(StringComparer.OrdinalIgnoreCase);
}

public enum DirectoryLookupState
{
    NotLookedUp,
    Found,
    NotFound,
    Error,
}

/// <summary>Result of looking a SID up in Active Directory.</summary>
public sealed class DirectoryUser
{
    public DirectoryLookupState State { get; set; } = DirectoryLookupState.NotLookedUp;

    /// <summary>DOMAIN\sAMAccountName.</summary>
    public string? AccountName { get; set; }

    public string? DisplayName { get; set; }

    public bool? Enabled { get; set; }

    public DateTime? LastLogon { get; set; }

    public string? Email { get; set; }

    public string? DistinguishedName { get; set; }

    public string? Error { get; set; }

    public static DirectoryUser NotLookedUp { get; } = new();
}

/// <summary>All containers that belong to a single user (grouped by SID).</summary>
public sealed class UserRecord
{
    public required string Key { get; init; }

    public string? Sid { get; init; }

    /// <summary>User name as taken from the folder name(s).</summary>
    public required string UserName { get; init; }

    public List<ProfileContainer> Containers { get; } = new();

    public DirectoryUser Directory { get; set; } = DirectoryUser.NotLookedUp;

    public bool IsLocked => Containers.Any(c => c.IsLocked);

    /// <summary>One of the user's disks is attached by a server.</summary>
    public bool IsDiskInUse => Containers.Any(c => c.IsDiskInUse);

    /// <summary>
    /// The profile is locked in some way - a Cloud Cache .lock file, or a disk attached by a server.
    /// Either way it's in use, so it must not be worked on.
    /// </summary>
    public bool IsInUse => Containers.Any(c => c.IsInUse);

    /// <summary>The user's sessions found on the configured session hosts.</summary>
    public List<UserSession> Sessions { get; set; } = new();

    /// <summary>True once the session hosts have been asked about this user.</summary>
    public bool SessionsChecked { get; set; }

    public bool IsLoggedOn => Sessions.Count > 0;

    /// <summary>Short names of the session hosts the user is logged on to.</summary>
    public IEnumerable<string> SessionServers =>
        Sessions.Select(s => s.ShortServer).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The profile is locked (lock file or attached disk) but the user has no session on any
    /// session host that was checked: either they're on a host that isn't in the list (or couldn't
    /// be asked), or the lock is left over - a stale .lock file, or the file server still holding
    /// the disk open after logoff. A common cause of "profile in use" logon failures.
    /// </summary>
    public bool LockedWithoutSession => SessionsChecked && IsInUse && !IsLoggedOn;

    /// <summary>Names the user could appear under in a session list (folder name and AD sAMAccountName).</summary>
    public IReadOnlyCollection<string> LogonNames
    {
        get
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { UserName };
            if (SamAccountName is { } sam)
            {
                names.Add(sam);
            }

            names.RemoveWhere(string.IsNullOrWhiteSpace);
            return names;
        }
    }

    public bool IsOrphaned => Directory.State == DirectoryLookupState.NotFound;

    public bool IsDisabled => Directory.Enabled == false;

    public IEnumerable<ProfileContainer> ContainersIn(StorageLocation location) =>
        Containers.Where(c => ReferenceEquals(c.Location, location) || c.Location.Key == location.Key);

    public IEnumerable<string> LockServers =>
        Containers.SelectMany(c => c.LockServers).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>sAMAccountName from the AD lookup, if there was one.</summary>
    public string? SamAccountName =>
        Directory.AccountName is { } a ? a[(a.LastIndexOf('\\') + 1)..] : null;

    /// <summary>
    /// True for a folder renamed out of the way (e.g. "SID_Jane.Doe_old") when a profile was
    /// recreated. Not if AD says the account really is called that (e.g. a surname "Old").
    /// </summary>
    public bool IsOld(ProfileContainer container) =>
        container.HasOldName && !string.Equals(container.FolderUserName, SamAccountName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The containers in use - everything except old, renamed-out-of-the-way folders.</summary>
    public IEnumerable<ProfileContainer> ActiveContainers => Containers.Where(c => !IsOld(c));

    public IEnumerable<ProfileContainer> OldContainers => Containers.Where(IsOld);

    /// <summary>Old renamed folders or renamed (.old) disk files are lying around for this user.</summary>
    public bool HasOldProfiles => Containers.Any(c => IsOld(c) || c.HasOldDisk);

    public long OldDataSize => OldContainers.Sum(c => c.DiskSize + c.OldDiskSize) + ActiveContainers.Sum(c => c.OldDiskSize);

    /// <summary>
    /// Containers that should be locked but are not. When a user is logged on, every one of
    /// their containers (Profile, Office, and both Cloud Cache copies) is locked. So if any
    /// container is locked, a container with a disk and no lock is a mismatch, and usually
    /// the cause of a logon problem. Old (renamed) folders are ignored.
    /// </summary>
    public IEnumerable<ProfileContainer> UnlockedWhileOthersLocked =>
        ActiveContainers.Any(c => c.IsLocked)
            ? ActiveContainers.Where(c => !c.IsLocked && !c.IsDiskInUse && c.HasDisk)
            : Enumerable.Empty<ProfileContainer>();

    /// <summary>A description of what is wrong with this user's locks, or null if they are consistent.</summary>
    public string? LockMismatch
    {
        get
        {
            var active = ActiveContainers.ToList();
            if (!active.Any(c => c.IsLocked))
            {
                return null;
            }

            var issues = new List<string>();
            var unlocked = UnlockedWhileOthersLocked.ToList();
            if (unlocked.Count > 0)
            {
                var locked = active.Where(c => c.IsLocked).Select(c => c.Location.Name);
                issues.Add($"Locked: {string.Join(", ", locked)} - but NOT locked: {string.Join(", ", unlocked.Select(c => c.Location.Name))}");
            }

            var servers = active.SelectMany(c => c.LockServers).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (servers.Count > 1)
            {
                issues.Add($"Locked by different servers: {string.Join(", ", servers)}");
            }

            return issues.Count == 0 ? null : string.Join(". ", issues);
        }
    }

    public bool HasLockMismatch => LockMismatch is not null;

    public DateTime LastWriteTime =>
        Containers.Count == 0 ? DateTime.MinValue : Containers.Max(c => c.LastWriteTime);

    /// <summary>All disk data for the user, including old folders and renamed disks.</summary>
    public long TotalDiskSize => Containers.Sum(c => c.DiskSize + c.OldDiskSize);
}

/// <summary>A user's session on a session host.</summary>
public sealed record UserSession(string Server, RemoteSession Session)
{
    public string ShortServer => Server.Split('.')[0];
}

/// <summary>What one session host said when asked for its sessions.</summary>
public sealed record SessionHostResult(string Server, SessionQueryResult Result);

public sealed class ScanResult
{
    public required IReadOnlyList<StorageLocation> Locations { get; init; }

    public required List<UserRecord> Users { get; init; }

    /// <summary>The session hosts asked during the scan (empty when none are configured).</summary>
    public List<SessionHostResult> SessionHosts { get; } = new();

    /// <summary>True when session hosts were configured and asked.</summary>
    public bool SessionsChecked { get; set; }

    public List<string> Errors { get; } = new();

    public DateTime ScannedAt { get; init; } = DateTime.Now;
}

public readonly record struct ScanProgress(string Message, int Done, int Total);
