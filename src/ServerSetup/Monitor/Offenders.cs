namespace SIRemote.Monitor;

/// <summary>One outside address that keeps failing to sign in: the user names it tried (at most 5, most tried first), how often, first and last time.</summary>
internal sealed record OffenderRow(string Ip, List<string> Tried, int N, DateTime First, DateTime Last);

/// <summary>What the sign-in history of the last 24 hours says about failed sign-ins.</summary>
internal sealed class OffenderScan
{
    public int Failed24h { get; init; }                     // every failed sign-in in the last 24 hours
    public int Failed10m { get; init; }                     // … in the last 10 minutes
    public string TopAddress10m { get; init; } = "";        // the outside address with more than half of those, or ""
    public List<OffenderRow> Rows { get; init; } = new();   // 10 or more failures in 24 hours, most first
    public HashSet<string> SignedInFrom { get; init; } = new(StringComparer.Ordinal);   // outside addresses with a successful sign-in in the last 24 hours
}

/// <summary>
/// Finds repeat offenders in the sign-in history the monitor already keeps (Store reads Security event 4625 every minute):
/// outside IPv4 addresses with 10 or more failed sign-ins by Remote Desktop or network logon (logon types 10 and 3) in 24 hours.
/// Plain functions without state; SecurityManager decides what to do with the result.
/// </summary>
internal static class Offenders
{
    public const int Threshold = 10;
    const int MaxRows = Firewall.MaxBlocked, MaxTried = 5;

    sealed class Tally
    {
        public int N;
        public DateTime First = DateTime.MaxValue, Last = DateTime.MinValue;
        public readonly Dictionary<string, int> Users = new(StringComparer.OrdinalIgnoreCase);
    }

    public static OffenderScan Scan(IReadOnlyList<LoginEvent> events, DateTime now)
    {
        var cut24 = now.AddHours(-24);
        var cut10 = now.AddMinutes(-10);
        int failed24 = 0, failed10 = 0;
        var recent = new Dictionary<string, int>(StringComparer.Ordinal);
        var signedIn = new HashSet<string>(StringComparer.Ordinal);
        var tallies = new Dictionary<string, Tally>(StringComparer.Ordinal);

        foreach (var e in events)
        {
            if (e is null || e.Time < cut24) continue;
            if (e.Kind is "Logon" or "Reconnect")
            {
                if (Address(e.Address) is { } good) signedIn.Add(good);
                continue;
            }
            if (e.Kind != "Failed") continue;
            failed24++;
            var ip = Address(e.Address);
            if (e.Time >= cut10)
            {
                failed10++;
                if (ip is not null) recent[ip] = recent.GetValueOrDefault(ip) + 1;
            }
            if (ip is null || !RemoteLogon(e.Detail)) continue;
            if (!tallies.TryGetValue(ip, out var t)) tallies[ip] = t = new Tally();
            t.N++;
            if (e.Time < t.First) t.First = e.Time;
            if (e.Time > t.Last) t.Last = e.Time;
            var user = Clean(e.User, 40);
            if (user.Length > 0 && (t.Users.ContainsKey(user) || t.Users.Count < 50)) t.Users[user] = t.Users.GetValueOrDefault(user) + 1;
        }

        var rows = tallies
            .Where(x => x.Value.N >= Threshold)
            .OrderByDescending(x => x.Value.N).ThenByDescending(x => x.Value.Last)
            .Take(MaxRows)
            .Select(x => new OffenderRow(x.Key,
                x.Value.Users.OrderByDescending(u => u.Value).ThenBy(u => u.Key, StringComparer.OrdinalIgnoreCase).Take(MaxTried).Select(u => u.Key).ToList(),
                x.Value.N, x.Value.First, x.Value.Last))
            .ToList();
        var top = recent.OrderByDescending(x => x.Value).FirstOrDefault();
        return new OffenderScan
        {
            Failed24h = failed24,
            Failed10m = failed10,
            TopAddress10m = top.Key is not null && top.Value * 2 > failed10 ? top.Key : "",
            Rows = rows,
            SignedInFrom = signedIn,
        };
    }

    /// <summary>Remote Desktop (type 10) or network logon (type 3: Remote Desktop with NLA), as Store writes it into Detail.</summary>
    static bool RemoteLogon(string? detail) => detail is "remote desktop" or "network / NLA" or "type 10" or "type 3";

    /// <summary>The address as plain IPv4 text when it is an outside (public) IPv4 address, else null. Takes the form ::ffff:1.2.3.4 too.</summary>
    public static string? Address(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase)) t = t.Substring(7);
        return Firewall.TryParseAddress(t, out var v) && Firewall.IsPublic(v) ? Firewall.FormatV4(v) : null;
    }

    /// <summary>True when the address (plain IPv4) lies in one of the allowed addresses or ranges.</summary>
    public static bool IsAllowed(string ip, IEnumerable<string>? allowFrom)
    {
        if (allowFrom is null || !Firewall.TryParseAddress(ip, out var v)) return false;
        foreach (var a in allowFrom)
            if (Firewall.ParseV4(a) is { } r && r.Start <= v && v <= r.End) return true;
        return false;
    }

    /// <summary>Text from event logs and sessions, made safe to show: no control characters, at most <paramref name="max"/> characters.</summary>
    public static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var clean = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > max ? clean.Substring(0, max) : clean;
    }
}
