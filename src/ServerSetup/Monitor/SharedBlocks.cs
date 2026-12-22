using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.Json;

namespace SIRemote.Monitor;

/// <summary>4.13: one address another server of the account blocked, as the SI Remote service handed it over.</summary>
internal sealed class SharedItem
{
    public string Addr { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Reason { get; set; } = "";
    public string From { get; set; } = "";
    public long At { get; set; }            // ms since 1970, when the first server blocked it
    public bool Force { get; set; }         // a super-admin chose "block on all servers anyway" although a server saw it sign in
}

internal sealed class SharedFile
{
    public string Epoch { get; set; } = "";
    public long Rev { get; set; }
    public bool ServiceOk { get; set; }                                    // the service answered "attackers" once (a 4.12 service keeps the field in its 4 KB stats: only an empty report then)
    public List<SharedItem> Items { get; set; } = new();
    public Dictionary<string, string> Sent { get; set; } = new();          // "addr|since" of own blocks already reported → when
    public List<string> Unshare { get; set; } = new();                     // unblocked here "on all servers": told to the service at the next report
    public Dictionary<string, string> Except { get; set; } = new();        // unblocked here "on this server only" → when
    public Dictionary<string, string> ManualAll { get; set; } = new();     // blocked by hand with "on all servers" → when
    public Dictionary<string, string> Conflicts { get; set; } = new();     // shared, but signed in successfully here within 24 h → told to the service once
}

/// <summary>
/// 4.13 (owner, 13 Dec 2026: "if an IP is attacking and is blocked for one server, it must be blocked for all servers"; scope "attackers only").
/// Each server reports the addresses it blocked (with a kind: foreign, names, flood, direct, manual, wrong); the service keeps one account-wide list and
/// decides by its scope setting which kinds go to every server (attackers only = everything but "wrong", the 5 wrong passwords of a real user name).
/// Here the list lives in harden\shared-blocked.json with its own cap (<see cref="Max"/>) and its own firewall rule "SI Remote - blocked on other
/// servers" (every port), so it can never crowd out this server's own blocks. Never applied to: addresses inside a network, the account's common
/// "allowed abroad" list, this server's allowed addresses and exceptions, emergency access, addresses unblocked here "on this server only", and
/// addresses that signed in successfully here within 24 hours (reported back to the service, which flags them for a super-admin instead).
/// Monitor process only; never throws.
/// </summary>
internal static class SharedBlocks
{
    public const int Max = 5000;
    const string FileName = "shared-blocked.json";
    const int MaxReport = 40;   // keeps the heartbeat well below the service's 16 KB limit
    static readonly object Gate = new();
    static (string Sig, object Payload)? pending;

    // ───────── 4.13: the quick route (POST /api/agent/attackers), so a block reaches the other servers in seconds, not at the next 5-minute report ─────────
    static readonly SemaphoreSlim wake = new(0, 1);
    static DateTime fastOkAt = DateTime.MinValue;
    static long seenRev;
    static string seenEpoch = "";

    /// <summary>True while the service answered the quick route within the last 15 minutes (the heartbeat then carries no attacker list).</summary>
    public static bool FastWorks => DateTime.UtcNow - fastOkAt < TimeSpan.FromMinutes(15);

    /// <summary>Something to send or fetch now.</summary>
    public static void Wake() { try { if (wake.CurrentCount == 0) wake.Release(); } catch (SemaphoreFullException) { } }

    /// <summary>From the fast poll: the account-wide list changed after what this server holds.</summary>
    public static void Noticed(long rev, string? epoch)
    {
        if (rev <= 0 && string.IsNullOrEmpty(epoch)) return;
        long mine; string myEpoch;
        lock (Gate) { var f = Load(); mine = f.Rev; myEpoch = f.Epoch; }
        if (rev > mine || (!string.IsNullOrEmpty(epoch) && epoch != myEpoch)) Wake();
    }

    public static void Start(Agent agent, CancellationToken stop) => _ = Task.Run(() => Loop(agent, stop));

    static async Task Loop(Agent agent, CancellationToken stop)
    {
        var missing = DateTime.MinValue;
        try { await Task.Delay(TimeSpan.FromSeconds(20), stop); } catch (OperationCanceledException) { return; }
        Wake();
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await wake.WaitAsync(TimeSpan.FromMinutes(5), stop);
                await Task.Delay(1000, stop);   // gathers a burst of blocks into one request
                if (DateTime.UtcNow - missing < TimeSpan.FromMinutes(30)) continue;   // an older service: the heartbeat carries the list
                for (var round = 0; round < 5; round++)
                {
                    var payload = Report();
                    var ok = await agent.AttackersAsync(payload, stop);
                    if (ok is null) { missing = DateTime.UtcNow; fastOkAt = DateTime.MinValue; break; }
                    if (ok == false) break;
                    fastOkAt = DateTime.UtcNow;
                    Reported(payload);
                    if (!More()) break;   // more own blocks waiting, or more of the list to fetch: again at once
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) { Log.Write($"shared blocks: {e.GetType().Name}: {e.Message}"); }
        }
    }

    static bool moreToFetch;
    static int sentThisRound;
    static bool More()
    {
        if (moreToFetch) return true;
        lock (Gate)
        {
            var f = Load();
            if (!f.ServiceOk) return false;
            return f.Unshare.Count > 0 || f.Conflicts.Any(x => x.Value != "sent")
                || (sentThisRound > 0 && BadIps.Rows().Any(r => r.From is null && !f.Sent.ContainsKey(r.Addr + "|" + r.Since)));
        }
    }

    /// <summary>4.17: the addresses blocked here because another server blocked them (for the Find box).</summary>
    public static List<SharedItem> Items() { lock (Gate) return Load().Items.ToList(); }

    static SharedFile Load() { try { return HardenStore.ReadJson<SharedFile>(FileName) ?? new SharedFile(); } catch (Exception) { return new SharedFile(); } }
    static void Save(SharedFile f) { try { HardenStore.WriteJson(FileName, f); } catch (Exception e) { Log.Write($"shared blocks: could not save ({e.GetType().Name})"); } }

    /// <summary>The kind of an own block, from its reason; null = not shared at all.</summary>
    static string? KindOf(BadIps.Row r, SharedFile f)
    {
        if (f.ManualAll.ContainsKey(r.Addr)) return "manual";
        var t = r.Reason;
        if (t.StartsWith("Signed in successfully from outside", StringComparison.Ordinal) || t.StartsWith("Wrong password from outside", StringComparison.Ordinal)) return "foreign";
        if (t.StartsWith("User names that do not exist", StringComparison.Ordinal)) return "names";
        if (t.StartsWith("Many refused connections to the direct link", StringComparison.Ordinal)) return "direct";
        if (t.StartsWith("Wrong passwords", StringComparison.Ordinal) || t == "Repeated failed sign-ins")
            return BruteGuard.LooksLikeAttack(r.Addr) ? "flood" : "wrong";
        return null;   // blocked by hand (not marked "all servers"), ransomware shield, …
    }

    /// <summary>The "attackers" part of the heartbeat: { epoch, rev, add, unshare, conflict }. Commit with <see cref="Reported"/> after the service accepted it.</summary>
    public static object Report()
    {
        try
        {
            lock (Gate)
            {
                var f = Load();
                var rows = BadIps.Rows();
                var live = new HashSet<string>(rows.Select(r => r.Addr + "|" + r.Since), StringComparer.Ordinal);
                foreach (var k in f.Sent.Keys.Where(k => !live.Contains(k)).ToList()) f.Sent.Remove(k);   // unblocked here since: reported again when blocked again
                var add = new List<object>();
                var keys = new List<string>();
                if (!f.ServiceOk) { pending = null; return new { epoch = "", rev = 0L }; }   // until the service shows it knows the list
                // at most 400 an hour from this server (the service takes 500): a backlog of old blocks goes over a few hours, nothing is dropped
                var hourAgo = DateTimeOffset.Now.AddHours(-1);
                var room = 400 - f.Sent.Values.Count(v => v != "x" && DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) && t > hourAgo);
                var maxAdd = Math.Min(MaxReport, Math.Max(0, room));
                foreach (var r in rows)
                {
                    if (r.From is not null) continue;
                    var key = r.Addr + "|" + r.Since;
                    if (f.Sent.ContainsKey(key)) continue;
                    if (Offenders.Address(r.Addr) is null || Firewall.IsLan(r.Addr) || ForeignAllow.Contains(r.Addr)) { f.Sent[key] = "x"; continue; }
                    var kind = KindOf(r, f);
                    if (kind is null) { f.Sent[key] = "x"; continue; }
                    if (add.Count >= maxAdd) continue;
                    add.Add(new { addr = r.Addr, kind, reason = Offenders.Clean(r.Reason, 80) });
                    keys.Add(key);
                }
                Save(f);
                var payload = new { epoch = f.Epoch, rev = f.Rev, add, unshare = f.Unshare.Take(50).ToList(), conflict = f.Conflicts.Where(x => x.Value != "sent").Select(x => x.Key).Take(50).ToList() };
                pending = (string.Join(",", keys), payload);
                sentThisRound = keys.Count;
                return payload;
            }
        }
        catch (Exception e) { Log.Write($"shared blocks: report failed ({e.GetType().Name})"); return new { epoch = "", rev = 0L, add = Array.Empty<object>() }; }
    }

    /// <summary>The service accepted the report: the own blocks, unblocks and conflicts in it are not sent again.</summary>
    public static void Reported(object payload)
    {
        try
        {
            lock (Gate)
            {
                if (pending is not { } p || !ReferenceEquals(p.Payload, payload)) return;
                var f = Load();
                foreach (var k in p.Sig.Split(',', StringSplitOptions.RemoveEmptyEntries)) f.Sent[k] = Now();
                var sentUnshare = f.Unshare.Take(50).ToList();
                f.Unshare.RemoveAll(sentUnshare.Contains);
                foreach (var k in f.Conflicts.Where(x => x.Value != "sent").Select(x => x.Key).Take(50).ToList()) f.Conflicts[k] = "sent";
                Save(f);
                pending = null;
            }
        }
        catch (Exception) { /* sent again next time */ }
    }

    /// <summary>Applies the "attackers" answer: { epoch, rev, full, add:[{addr,kind,reason,from,at,force}], remove:[addr] }. An older service sends none.</summary>
    public static void Apply(JsonElement root)
    {
        try
        {
            if (!root.TryGetProperty("attackers", out var a) || a.ValueKind != JsonValueKind.Object) return;
            lock (Gate)
            {
                var f = Load();
                var full = a.TryGetProperty("full", out var fu) && fu.ValueKind == JsonValueKind.True;
                var map = full ? new Dictionary<string, SharedItem>(StringComparer.Ordinal) : f.Items.ToDictionary(x => x.Addr, StringComparer.Ordinal);
                if (a.TryGetProperty("remove", out var rm) && rm.ValueKind == JsonValueKind.Array)
                    foreach (var x in rm.EnumerateArray())
                        if (x.ValueKind == JsonValueKind.String) map.Remove(x.GetString() ?? "");
                if (a.TryGetProperty("add", out var ad) && ad.ValueKind == JsonValueKind.Array)
                    foreach (var x in ad.EnumerateArray())
                    {
                        if (x.ValueKind != JsonValueKind.Object) continue;
                        var addr = Offenders.Address(Str(x, "addr", 45));
                        if (addr is null) continue;
                        map[addr] = new SharedItem
                        {
                            Addr = addr, Kind = Str(x, "kind", 20), Reason = Str(x, "reason", 120), From = Str(x, "from", 60),
                            At = x.TryGetProperty("at", out var at) && at.TryGetInt64(out var atv) ? atv : 0,
                            Force = x.TryGetProperty("force", out var fo) && fo.ValueKind == JsonValueKind.True,
                        };
                    }
                f.Items = map.Values.OrderByDescending(x => x.At).Take(Max).ToList();
                f.ServiceOk = true;
                if (a.TryGetProperty("epoch", out var ep) && ep.ValueKind == JsonValueKind.String) f.Epoch = ep.GetString() ?? "";
                if (a.TryGetProperty("rev", out var rv) && rv.TryGetInt64(out var rev)) f.Rev = rev;
                moreToFetch = a.TryGetProperty("more", out var mo) && mo.ValueKind == JsonValueKind.True;
                Save(f);
            }
            Sync();
        }
        catch (Exception e) { Log.Write($"shared blocks: the list could not be applied ({e.GetType().Name}: {e.Message})"); }
    }

    /// <summary>Why a shared address is not blocked here, or null when it is.</summary>
    static string? NotHere(SharedItem x, SharedFile f, List<string> allowFrom, string? emergency, HashSet<string> signedIn)
    {
        if (Firewall.IsLan(x.Addr)) return "inside a network";
        if (ForeignAllow.Contains(x.Addr)) return "on the Allowed abroad list";
        if (f.Except.ContainsKey(x.Addr)) return "unblocked on this server";
        if (BruteGuard.IsException(x.Addr) || Offenders.IsAllowed(x.Addr, allowFrom)) return "on this server's allowed addresses";
        if (emergency == x.Addr) return "has emergency access";
        if (!x.Force && signedIn.Contains(x.Addr)) return "signed in successfully here within 24 hours";
        return null;
    }

    /// <summary>Writes the firewall rule from the list (every 30 seconds from BruteGuard's loop, and after each answer). Cheap when nothing changed.</summary>
    public static void Sync()
    {
        try
        {
            SharedFile f;
            lock (Gate) f = Load();
            var allowFrom = SecurityManager.Current is null ? new List<string>() : AllowFrom();
            var emergency = SecurityManager.Current?.EmergencyAddress();
            var signedIn = SignedInLately();
            var block = new List<string>();
            var newConflicts = new List<string>();
            foreach (var x in f.Items)
            {
                var why = NotHere(x, f, allowFrom, emergency, signedIn);
                if (why is null) block.Add(x.Addr);
                else if (why.StartsWith("signed in", StringComparison.Ordinal) && !f.Conflicts.ContainsKey(x.Addr)) newConflicts.Add(x.Addr);
            }
            if (newConflicts.Count > 0)
                lock (Gate)
                {
                    var g = Load();
                    foreach (var c in newConflicts) g.Conflicts[c] = Now();
                    if (g.Conflicts.Count > 1000) foreach (var k in g.Conflicts.Keys.Take(g.Conflicts.Count - 1000).ToList()) g.Conflicts.Remove(k);
                    Save(g);
                    Wake();
                }
            var (ok, message) = Firewall.ApplyOtherServers(block);
            if (!ok) Log.Write("shared blocks: " + message);
        }
        catch (Exception e) { Log.Write($"shared blocks: sync failed ({e.GetType().Name})"); }
    }

    static List<string> AllowFrom()
    {
        try { return AuthCheck.PolicySource()?.Port?.AllowFrom ?? new List<string>(); }
        catch (Exception) { return new List<string>(); }
    }

    /// <summary>For the Security tab: the shared blocks (newest first, at most 300 shown) and why any is not blocked here.</summary>
    public static object View()
    {
        try
        {
            SharedFile f;
            lock (Gate) f = Load();
            var allowFrom = AllowFrom();
            var emergency = SecurityManager.Current?.EmergencyAddress();
            var signedIn = SignedInLately();
            return new
            {
                count = f.Items.Count, max = Max,
                items = f.Items.Take(300).Select(x => new { ip = x.Addr, kind = x.Kind, reason = x.Reason, from = x.From, at = x.At, notHere = NotHere(x, f, allowFrom, emergency, signedIn) }).ToList(),
                except = f.Except.Keys.Take(100).ToList(),
            };
        }
        catch (Exception) { return new { count = 0, max = Max, items = Array.Empty<object>() }; }
    }

    public static bool Has(string addr) { lock (Gate) return Load().Items.Any(x => x.Addr == addr) || Load().Except.ContainsKey(addr); }

    /// <summary>Unblocks a shared address here; <paramref name="allServers"/> also tells the service, which lifts it on every server.</summary>
    public static (bool Ok, string Message) Unblock(MonitorContext ctx, string addr, bool allServers, string who)
    {
        lock (Gate)
        {
            var f = Load();
            var had = f.Items.Any(x => x.Addr == addr);
            if (allServers)
            {
                f.Items.RemoveAll(x => x.Addr == addr);
                f.Except.Remove(addr);
                if (!f.Unshare.Contains(addr)) f.Unshare.Add(addr);
                f.ManualAll.Remove(addr);
            }
            else
            {
                if (!had && !f.Except.ContainsKey(addr)) return (false, "That address is not on the list of addresses blocked on other servers.");
                f.Except[addr] = Now();
                if (f.Except.Count > 2000) foreach (var k in f.Except.OrderBy(x => x.Value).Take(f.Except.Count - 2000).Select(x => x.Key).ToList()) f.Except.Remove(k);
            }
            Save(f);
        }
        Sync();
        ctx.ReportSoon = true;
        Wake();
        var text = allServers ? $"{addr} is unblocked on all servers (they lift it at their next report, within about 5 minutes)." : $"{addr} is unblocked on this server only. The other servers keep blocking it.";
        ctx.Enforcer.Event(who, "Blocked on other servers", "Unblocked", text);
        return (true, text);
    }

    /// <summary>A block made by hand with "on all servers": reported with kind "manual".</summary>
    public static void MarkManualAll(string addr)
    {
        lock (Gate)
        {
            var f = Load(); f.ManualAll[addr] = Now(); if (f.ManualAll.Count > 2000) f.ManualAll.Remove(f.ManualAll.Keys.First());
            foreach (var k in f.Sent.Keys.Where(k => k.StartsWith(addr + "|", StringComparison.Ordinal)).ToList()) f.Sent.Remove(k);   // reported again, now as "manual"
            Save(f);
        }
        Wake();
    }

    static string Now() => DateTimeOffset.Now.ToString("o");

    static string Str(JsonElement o, string key, int max)
    {
        if (!o.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String) return "";
        var s = (v.GetString() ?? "").Trim();
        return s.Length <= max ? s : s[..max];
    }

    // addresses that signed in successfully (4624) within 24 hours, refreshed every 10 minutes
    static HashSet<string> signedInCache = new(StringComparer.Ordinal);
    static DateTime signedInAt = DateTime.MinValue;

    static HashSet<string> SignedInLately()
    {
        lock (Gate)
        {
            if ((DateTime.UtcNow - signedInAt).TotalMinutes < 10) return signedInCache;
            signedInAt = DateTime.UtcNow;
        }
        var set = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var q = new EventLogQuery("Security", PathType.LogName, "*[System[EventID=4624 and TimeCreated[timediff(@SystemTime) <= 86400000]]]") { ReverseDirection = true };
            using var reader = new EventLogReader(q);
            var n = 0;
            for (var e = reader.ReadEvent(); e is not null && n < 20000; e = reader.ReadEvent(), n++)
                using (e)
                {
                    // IpAddress is property 18 of 4624
                    if (e.Properties.Count > 18 && e.Properties[18].Value is string ip && Offenders.Address(ip) is { } a) set.Add(a);
                }
        }
        catch (Exception) { /* keep what was read */ }
        lock (Gate) signedInCache = set;
        return set;
    }
}
