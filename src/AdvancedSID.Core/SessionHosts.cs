using System.Collections.Concurrent;

namespace AdvancedSID.Core;

/// <summary>
/// Finds which session hosts each user is logged on to, by listing the sessions on every
/// configured host (one call per host, not per user). Works with or without .lock files.
/// </summary>
public static class SessionHosts
{
    private static readonly char[] Separators = { ',', ';', ' ', '\t', '\r', '\n' };

    /// <summary>Splits the "Session hosts" setting into entries (names, or AD name patterns with *).</summary>
    public static IReadOnlyList<string> ParseList(string? text) =>
        (text ?? string.Empty)
            .Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.TrimStart('\\'))
            .Where(e => e.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static bool IsPattern(string entry) => entry.Contains('*');

    /// <summary>
    /// Turns the entries into host names: plain names are used as they are, patterns such as
    /// "AVD-HOST-*" are looked up with <paramref name="findComputers"/> (Active Directory).
    /// </summary>
    public static IReadOnlyList<string> Resolve(IEnumerable<string> entries, Func<string, IReadOnlyList<string>> findComputers, ICollection<string>? errors = null)
    {
        var hosts = new List<string>();
        foreach (var entry in entries)
        {
            if (!IsPattern(entry))
            {
                hosts.Add(entry);
                continue;
            }

            try
            {
                var found = findComputers(entry);
                if (found.Count == 0)
                {
                    errors?.Add($"Session hosts: no enabled computers in AD match \"{entry}\".");
                }

                hosts.AddRange(found);
            }
            catch (Exception ex)
            {
                errors?.Add($"Session hosts: couldn't search AD for \"{entry}\" - {ex.Message}");
            }
        }

        // The same machine may be listed by short name and by FQDN.
        return hosts
            .GroupBy(h => h.Split('.')[0], StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(h => h.Length).First())
            .OrderBy(h => h, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Asks every host for its sessions, in parallel. Never throws for a single host.</summary>
    public static IReadOnlyList<SessionHostResult> QueryAll(
        IEnumerable<string> hosts,
        Func<string, SessionQueryResult> query,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var list = hosts.ToList();
        var results = new ConcurrentBag<SessionHostResult>();
        var done = 0;
        Parallel.ForEach(
            list,
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = cancellationToken },
            host =>
            {
                SessionQueryResult r;
                try
                {
                    r = query(host);
                }
                catch (Exception ex)
                {
                    r = SessionQueryResult.Failed(ex.Message);
                }

                results.Add(new SessionHostResult(host, r));
                var n = Interlocked.Increment(ref done);
                progress?.Report(new ScanProgress($"Checking sessions on session hosts ({n}/{list.Count})...", n, list.Count));
            });

        return results.OrderBy(r => r.Server, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Fills in <see cref="UserRecord.Sessions"/> for every user from the hosts' answers.</summary>
    public static void Assign(IEnumerable<UserRecord> users, IReadOnlyList<SessionHostResult> hosts)
    {
        var byName = hosts
            .Where(h => h.Result.Success)
            .SelectMany(h => h.Result.Sessions.Select(s => new UserSession(h.Server, s)))
            .ToLookup(s => s.Session.UserName, StringComparer.OrdinalIgnoreCase);

        foreach (var user in users)
        {
            user.Sessions = user.LogonNames
                .SelectMany(n => byName[n])
                .Where(s => IsUser(user, s.Session))
                .Distinct()
                .OrderBy(s => s.Server, StringComparer.OrdinalIgnoreCase)
                .ToList();
            user.SessionsChecked = true;
        }
    }

    /// <summary>
    /// True if the session belongs to the user: its user name matches the folder user name or the
    /// AD sAMAccountName. The domain is deliberately ignored (it differs on Entra-joined hosts), so
    /// a name shared across trusted domains errs towards "logged on", which is the safe side.
    /// </summary>
    public static bool IsUser(UserRecord user, RemoteSession session) =>
        user.LogonNames.Contains(session.UserName, StringComparer.OrdinalIgnoreCase);
}
