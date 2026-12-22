namespace SIRemote.Monitor;

/// <summary>
/// 4.10: the account-wide list of addresses outside India that may still connect. Edited by a super-admin in the web console (Console → Allowed abroad),
/// kept by the SI Remote service, and delivered to every server in its heartbeat answer ("foreignAllow"); the service adds the public addresses of every
/// server of the account itself, so the servers may reach each other. It is the ONLY thing that lets an address outside India through: the per-server
/// "Allowed addresses" (BruteGuard exceptions) and the port's own allowed list count for addresses in India and inside the network only.
/// Kept in <c>harden\foreign-allow.json</c>, so the link service reads it too. Until a service that knows the list has answered once (<see cref="Known"/>
/// false: the service is older than 4.10), the 4.9 behaviour stays (the per-server lists count), so updating a server before the service locks nobody out.
/// Both processes; never throws.
/// </summary>
internal static class ForeignAllow
{
    const string FileName = "foreign-allow.json";
    const int MaxItems = 1000;
    static readonly object Gate = new();
    static AllowFile? cache;
    static DateTime cacheAt = DateTime.MinValue;
    static volatile bool migrationSent;   // MigrationReport handed a list to the heartbeat now being sent (monitor only)

    internal sealed class AllowFile
    {
        public bool Known { get; set; }                         // a 4.10 service sent the list at least once
        public List<string> Items { get; set; } = new();        // single IPv4 addresses or ranges "a.b.c.d/nn", as the service sent them
        public string? At { get; set; }                         // when the list last changed here
        public bool Migrated { get; set; }                      // this server's own foreign entries were handed to the service once (MigrationReport)
    }

    static AllowFile Current()
    {
        lock (Gate)
        {
            if (cache is not null && DateTime.UtcNow - cacheAt < TimeSpan.FromSeconds(20)) return cache;
            AllowFile? f;
            try { f = HardenStore.ReadJson<AllowFile>(FileName); } catch (Exception) { f = null; }
            f ??= new AllowFile();
            f.Items ??= new List<string>();
            cache = f;
            cacheAt = DateTime.UtcNow;
            return f;
        }
    }

    static void Save(AllowFile f)
    {
        lock (Gate)
        {
            try { HardenStore.WriteJson(FileName, f); }
            catch (Exception e) { Log.Write($"allowed abroad: the list could not be saved ({e.GetType().Name})"); }
            cache = f;
            cacheAt = DateTime.UtcNow;
        }
    }

    /// <summary>True once a 4.10 service delivered the common list: from then on only that list lets an address outside India through.</summary>
    public static bool Known => Current().Known;

    /// <summary>True when the address (plain IPv4) lies in the common list.</summary>
    public static bool Contains(string? addr)
    {
        if (!Firewall.TryParseAddress((addr ?? "").Trim(), out var v)) return false;
        foreach (var a in Current().Items)
            if (Firewall.ParseV4(a) is { } r && r.Start <= v && v <= r.End) return true;
        return false;
    }

    /// <summary>The list as IPv4 ranges (for the India-only firewall rule).</summary>
    public static List<(uint Start, uint End)> Ranges()
    {
        var list = new List<(uint Start, uint End)>();
        foreach (var a in Current().Items) if (Firewall.ParseV4(a) is { } r) list.Add(r);
        return list;
    }

    public static List<string> Items() => new(Current().Items);

    /// <summary>Monitor, after an accepted heartbeat: the list the service answered with (null = an older service that sends none: nothing changes).</summary>
    public static void Apply(List<string>? fromService)
    {
        if (fromService is null) return;
        try
        {
            var clean = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in fromService)
            {
                var t = (raw ?? "").Trim();
                if (!Firewall.TryParseRange(t, out var range, out var canonical)) continue;
                if (!Firewall.IsPublic(range.Start) && !Firewall.IsPublic(range.End)) continue;   // inside a network: always allowed anyway
                if (seen.Add(canonical)) clean.Add(canonical);
                if (clean.Count >= MaxItems) break;
            }
            clean.Sort(StringComparer.Ordinal);
            var f = Current();
            var migrated = f.Migrated || migrationSent;
            if (f.Known && f.Migrated == migrated && f.Items.SequenceEqual(clean, StringComparer.Ordinal)) return;
            var changed = !f.Items.SequenceEqual(clean, StringComparer.Ordinal) || !f.Known;
            Save(new AllowFile { Known = true, Items = clean, At = changed ? DateTimeOffset.Now.ToString("o") : f.At, Migrated = migrated });
            if (changed) Log.Write($"allowed abroad: the account's list has {clean.Count} {(clean.Count == 1 ? "entry" : "entries")} now");
        }
        catch (Exception e) { Log.Write($"allowed abroad: the list could not be applied ({e.GetType().Name})"); }
    }

    /// <summary>
    /// What this server tells the service once, so that nothing that worked before is lost: the addresses outside India on its own lists (BruteGuard's
    /// allowed addresses and the port's allowed list). The service adds them to the common list. Null when there is nothing to tell (already handed over,
    /// or India's list is not loaded yet, so foreign entries cannot be told apart).
    /// </summary>
    public static List<string>? MigrationReport(IEnumerable<string>? portAllowFrom)
    {
        try
        {
            if (Current().Migrated || !HomeCountry.Ready) return null;
            var list = new List<string>();
            foreach (var a in BruteGuard.ExceptionAddresses().Concat(portAllowFrom ?? Array.Empty<string>()))
            {
                if (Firewall.ParseV4(a) is not { } r || !Firewall.IsPublic(r.Start)) continue;
                if (HomeCountry.IsForeign(Firewall.FormatV4(r.Start)) != true) continue;
                if (!list.Contains(a, StringComparer.Ordinal)) list.Add(a);
                if (list.Count >= 50) break;
            }
            migrationSent = true;   // the service that answers this heartbeat holds them now (Apply marks the file)
            return list;
        }
        catch (Exception) { return null; }
    }
}
