using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Net;
using System.Xml.Linq;

namespace SIRemote.Monitor;

/// <summary>
/// 4.10 (owner, 9 Dec 2026): floods are acted on, not only reported. Windows often writes failed Remote Desktop sign-ins (event 4625) WITHOUT the
/// caller's address (NLA). The address is then read from Microsoft-Windows-RemoteDesktopServices-RdpCoreTS/Operational:
///   event 140 "A connection from the client computer with an IP address of … failed because the user name or password is not correct" — paired with
///            the 4625 without an address written within 5 seconds of it (one failure is never counted twice: a 140 whose 4625 carried the address is skipped);
///   event 131 "The server accepted a new TCP connection from client …" — a 4625 without an address that no 140 explains is put on the one public address
///            that connected in the minute before it; when several did, it is left unexplained (an innocent address is never blamed).
/// An explained failure is counted for that address exactly like one with an address (BruteGuard.Record), so the normal rules apply: 5 wrong passwords in
/// 24 hours → blocked until an admin unblocks it; outside India → blocked at once; unknown or disabled names → blocked. Addresses inside a network never.
/// More than 100 failed sign-ins in 10 minutes e-mails the admins at once (alert "flood"), saying what was done: the addresses blocked, or that no
/// address could be found. Monitor only (BruteGuard's 30-second loop); never throws.
/// </summary>
internal static class FloodTrace
{
    public const string LogName = "Microsoft-Windows-RemoteDesktopServices-RdpCoreTS/Operational";
    const int FloodLimit = 100;
    static readonly TimeSpan PairWithin = TimeSpan.FromSeconds(5), Settle = TimeSpan.FromSeconds(20), Keep = TimeSpan.FromMinutes(15), AcceptedBefore = TimeSpan.FromSeconds(60);
    static readonly object Gate = new();

    sealed class NoIp { public DateTime When; public string User = ""; public bool Unknown; public bool Done; }
    sealed record Seen(DateTime When, string Ip);

    static readonly List<NoIp> noIp = new();          // 4625 without an address, waiting to be explained
    static readonly List<Seen> withIp = new();        // 4625 with an address (so its 140 is not counted again)
    static readonly List<Seen> wrong140 = new();      // RdpCoreTS 140, waiting until the 4625 scan has caught up
    static readonly List<Seen> accepted131 = new();   // RdpCoreTS 131: who connected when
    static readonly List<Seen> explained = new();     // failures put on an address (for the flood e-mail)
    static readonly List<DateTime> unexplained = new();
    static long lastRecord = -1;
    static bool readNoted;
    static DateTime? floodSince;
    static DateTime lastFloodAlert = DateTime.MinValue;

    /// <summary>BruteGuard's 4625 scan: a failure Windows wrote without an address. <paramref name="process"/>: the event's ProcessName.</summary>
    static readonly List<(DateTime When, string Kind)> noIpKinds = new();   // 4.14: every failure without an address, by logon type / package / process

    public static void NoteNoIp(DateTime when, string user, bool unknown, string? process, string? logonType = null, string? package = null, string? station = null)
    {
        var p = (process ?? "").Trim();
        {
            var lt = (logonType ?? "").Trim();
            var kind = "logon type " + (lt.Length > 0 ? lt : "?") + (lt switch { "3" => " (network)", "10" => " (Remote Desktop)", "8" => " (web)", _ => "" })
                + ((package ?? "").Trim() is { Length: > 0 } pk && pk != "-" ? ", " + pk : "")
                + (p.Length > 0 && p != "-" ? ", " + Path.GetFileName(p) : ", no process")
                + ((station ?? "").Trim() is { Length: > 0 } ws && ws != "-" ? ", workstation " + Offenders.Clean(ws, 30) : "");
            lock (Gate) { noIpKinds.Add((when, kind)); if (noIpKinds.Count > 20000) noIpKinds.RemoveRange(0, noIpKinds.Count - 20000); }
        }
        // SI Remote's own password check (the pre-check of the direct link) also fails without an address: only what Remote Desktop itself refused is used
        if (p.Length > 0 && p != "-")
        {
            var file = Path.GetFileName(p).ToLowerInvariant();
            if (file is not ("svchost.exe" or "lsass.exe" or "winlogon.exe")) return;
        }
        lock (Gate)
        {
            noIp.Add(new NoIp { When = when, User = user, Unknown = unknown });
            if (noIp.Count > 5000) noIp.RemoveRange(0, noIp.Count - 5000);
        }
    }

    /// <summary>BruteGuard's 4625 scan: a failure with an address (already counted for it).</summary>
    static readonly Dictionary<string, string> howOf = new(StringComparer.Ordinal);   // 4.12: address → "logon type 3, process …, workstation …" of its last failure

    public static void NoteWithIp(DateTime when, string ip, string? logonType = null, string? process = null, string? station = null)
    {
        lock (Gate)
        {
            var key = Plain(ip);
            if (key.Length > 0)
            {
                var bits = new List<string>();
                if (!string.IsNullOrWhiteSpace(logonType)) bits.Add("logon type " + logonType.Trim() + (logonType.Trim() switch { "3" => " (network: file sharing, a web or mail service, or Remote Desktop's NLA check)", "10" => " (Remote Desktop)", "8" => " (web sign-in, e.g. IIS/Exchange)", _ => "" }));
                var proc = (process ?? "").Trim();
                if (proc.Length > 0 && proc != "-") bits.Add("process " + Path.GetFileName(proc));
                var ws = (station ?? "").Trim();
                if (ws.Length > 0 && ws != "-") bits.Add("workstation " + Offenders.Clean(ws, 40));
                if (bits.Count > 0) { howOf[key] = string.Join(", ", bits); if (howOf.Count > 2000) howOf.Clear(); }
            }
            withIp.Add(new Seen(when, Plain(ip)));
            if (withIp.Count > 5000) withIp.RemoveRange(0, withIp.Count - 5000);
        }
    }

    public static void Tick(MonitorContext ctx)
    {
        try
        {
            ReadRdpCore();
            var records = Explain();
            foreach (var (ip, user, unknown, when) in records)
                BruteGuard.Record(BruteGuard.KeyFor(null, null, ip), user, true, null, null, ip, unknown, new DateTimeOffset(when));
            if (records.Count > 0) Log.Write($"floods: {records.Count} failed sign-ins without an address were put on {records.Select(r => r.Ip).Distinct().Count()} address(es) from the Remote Desktop logs");
            FloodAlert(ctx);
        }
        catch (Exception e) { Log.Write($"floods: {e.GetType().Name}: {e.Message}"); }
    }

    static void ReadRdpCore()
    {
        string filter;
        if (lastRecord >= 0) filter = $"*[System[(EventID=140 or EventID=131) and (EventRecordID > {lastRecord})]]";
        else
        {
            var from = DateTime.UtcNow.AddMinutes(-10).ToString("yyyy-MM-dd'T'HH:mm:ss'.000Z'", CultureInfo.InvariantCulture);
            filter = $"*[System[(EventID=140 or EventID=131) and TimeCreated[@SystemTime>='{from}']]]";
        }
        var newest = lastRecord;
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(LogName, PathType.LogName, filter));
            var n = 0;
            for (var r = reader.ReadEvent(); r is not null && n < 20000; r = reader.ReadEvent(), n++)
            {
                using (r)
                {
                    if (r.RecordId is long id && id > newest) newest = id;
                    try
                    {
                        var ip = IpOf(r);
                        if (ip.Length == 0 || Firewall.IsLan(ip)) continue;   // the SI Remote link (this computer) and the network: never
                        var when = r.TimeCreated ?? DateTime.Now;
                        lock (Gate)
                        {
                            if (r.Id == 140) wrong140.Add(new Seen(when, ip));
                            else accepted131.Add(new Seen(when, ip));
                        }
                    }
                    catch (Exception) { /* one odd event is not a reason to stop */ }
                }
            }
            lastRecord = newest;   // stays -1 while nothing was found: the next pass looks 10 minutes back again
        }
        catch (Exception e)
        {
            if (!readNoted) { readNoted = true; Log.Write("floods: the Remote Desktop log (RdpCoreTS) could not be read, so failures without an address cannot be traced (" + e.GetType().Name + ")"); }
        }
    }

    /// <summary>Pairs the waiting events. Returns the failures to count: (address, user, unknown name, when).</summary>
    static List<(string Ip, string User, bool Unknown, DateTime When)> Explain()
    {
        var outList = new List<(string, string, bool, DateTime)>();
        var now = DateTime.Now;
        lock (Gate)
        {
            // 1. event 140 (old enough that the 4625 scan has read its partner)
            foreach (var w in wrong140.Where(x => now - x.When >= Settle).OrderBy(x => x.When).ToList())
            {
                wrong140.Remove(w);
                var partner = noIp.Where(x => !x.Done && (x.When - w.When).Duration() <= PairWithin).OrderBy(x => (x.When - w.When).Duration()).FirstOrDefault();
                if (partner is not null)
                {
                    partner.Done = true;
                    outList.Add((w.Ip, partner.User, partner.Unknown, w.When));
                    explained.Add(new Seen(w.When, w.Ip));
                    continue;
                }
                if (withIp.Any(x => x.Ip == w.Ip && (x.When - w.When).Duration() <= PairWithin)) continue;   // its 4625 carried the address: counted already
                outList.Add((w.Ip, "", false, w.When));   // a failure Windows wrote no 4625 for that we could read
                explained.Add(new Seen(w.When, w.Ip));
            }
            // 2. 4625 without an address that no 140 explained: the one address that connected just before (event 131), if there was exactly one
            foreach (var f in noIp.Where(x => !x.Done && now - x.When >= Settle + Settle).ToList())
            {
                f.Done = true;
                var who = accepted131.Where(x => x.When <= f.When.AddSeconds(2) && f.When - x.When <= AcceptedBefore).Select(x => x.Ip).Distinct().ToList();
                if (who.Count == 1)
                {
                    outList.Add((who[0], f.User, f.Unknown, f.When));
                    explained.Add(new Seen(f.When, who[0]));
                }
                else unexplained.Add(f.When);
            }
            noIp.RemoveAll(x => now - x.When > Keep || (x.Done && now - x.When > TimeSpan.FromMinutes(2)));
            withIp.RemoveAll(x => now - x.When > TimeSpan.FromMinutes(2));
            accepted131.RemoveAll(x => now - x.When > TimeSpan.FromMinutes(5));
            wrong140.RemoveAll(x => now - x.When > Keep);
            explained.RemoveAll(x => now - x.When > Keep);
            unexplained.RemoveAll(x => now - x > Keep);
            noIpKinds.RemoveAll(x => now - x.When > Keep);
        }
        return outList;
    }

    /// <summary>
    /// What was done about the failed sign-ins of the last 15 minutes, in one sentence for the e-mails: the addresses SI Remote blocked, how many failures
    /// without an address were traced, and how many could not be.
    /// </summary>
    public static string ActionSummary(string? top = null)
    {
        try
        {
            var now = DateTimeOffset.Now;
            var rows = BadIps.Rows();
            var since = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            foreach (var r in rows)
                if (DateTimeOffset.TryParse(r.Since, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) since[r.Addr] = at;
                else since.TryAdd(r.Addr, DateTimeOffset.MinValue);
            var blocked = rows.Where(r => r.By == "SI Remote" && r.From is null && since.TryGetValue(r.Addr, out var at) && now - at <= Keep).Select(r => r.Addr).Distinct().ToList();
            int traced, notTraced;
            List<(string Ip, int N)> byAddr;
            lock (Gate)
            {
                traced = explained.Count;
                notTraced = unexplained.Count;
                byAddr = explained.GroupBy(x => x.Ip).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ToList();
            }
            // 4.10 (12 Dec 2026): what happened to every address the failures came from, so "nothing was blocked" is never left unexplained
            var addrs = byAddr.Select(x => x.Ip).ToList();
            var t = (top ?? "").Trim();
            var direct = new HashSet<string>(StringComparer.Ordinal);
            if (t.Length > 0) direct.Add(t);   // the scan of failed sign-ins: Windows wrote this address itself
            if (t.Length > 0 && !addrs.Contains(t)) addrs.Insert(0, t);
            var earlier = new List<string>();
            var spared = new List<string>();
            var counting = new List<string>();
            foreach (var a in addrs)
            {
                if (blocked.Contains(a)) continue;
                if (since.ContainsKey(a)) { earlier.Add(a); continue; }
                var why = BruteGuard.WhyNotBlocked(a);
                if (why is not null) spared.Add($"{a} ({why})");
                else counting.Add(a);
            }
            var parts = new List<string>();
            parts.Add(blocked.Count == 0
                ? "Action taken: no new address was blocked in the last 15 minutes"
                : $"Action taken: blocked {blocked.Count} {(blocked.Count == 1 ? "address" : "addresses")} until you unblock {(blocked.Count == 1 ? "it" : "them")} ({string.Join(", ", blocked.Take(10))}{(blocked.Count > 10 ? ", …" : "")})");
            if (earlier.Count > 0)
            {
                // 4.12: read the firewall back before blaming it: is the address really in an enabled block rule, and does anything override local rules?
                var missing = new List<string>();
                var notes = new HashSet<string>();
                bool anyUnknown = false;
                foreach (var a in earlier.Take(8))
                {
                    var (inRule, note) = Firewall.Verify(a);
                    if (inRule == false) missing.Add(a);
                    if (inRule is null) anyUnknown = true;
                    if (note.Length > 0) notes.Add(note);
                }
                var guess = earlier.Any(a => !direct.Contains(a)) ? " (traced from the Remote Desktop logs, so probably)" : "";
                parts.Add($"{earlier.Count} {(earlier.Count == 1 ? "address was" : "addresses were")} blocked earlier and still {(earlier.Count == 1 ? "tries" : "try")}{guess} ({string.Join(", ", earlier.Take(8))}{(earlier.Count > 8 ? ", …" : "")})");
                if (missing.Count > 0)
                {
                    parts.Add($"the firewall rule does NOT contain {string.Join(", ", missing)}: SI Remote writes it again now");
                    Firewall.ForceRewriteBlocked();
                }
                foreach (var n in notes) parts.Add(n);
                string? how;
                lock (Gate) how = earlier.Select(a => howOf.TryGetValue(a, out var h) ? a + ": " + h : null).FirstOrDefault(x => x is not null);
                if (how is not null) parts.Add("how they arrive — " + how);
                if (missing.Count == 0 && notes.Count == 0 && !anyUnknown)
                    parts.Add("the block rule is in place and in effect on this server, so the attempts reach Windows another way: look at the logon type and process in the Security log (type 3 = file sharing or a web/mail service on this server, 10 = Remote Desktop), an RD Gateway or web server that signs in for the attacker, or another firewall product");
            }
            if (spared.Count > 0) parts.Add("not blocked: " + string.Join("; ", spared.Take(5)) + (spared.Count > 5 ? "; …" : ""));
            // 4.14: per address what the rules actually see, instead of "below the limit (5 wrong tries in India)" for everything
            if (counting.Count > 0) parts.Add($"not blocked yet: " + string.Join("; ", counting.Take(8).Select(a => a + " (" + BruteGuard.Diagnose(a) + ")")) + (counting.Count > 8 ? "; …" : ""));
            if (!HomeCountry.Ready) parts.Add("WARNING: India's address list is NOT available on this server, so addresses abroad cannot be recognised and get India's 5 tries; SI Remote tries to get it every 10 minutes (ipdeny.com, then the SI Remote service)");
            else if (BruteGuard.IndiaOnly && Firewall.RuleEnabled(Firewall.ForeignRuleName) == false) parts.Add("WARNING: the firewall rule \"SI Remote - outside India\" is missing or disabled, so addresses abroad reach Remote Desktop");
            else if (!BruteGuard.IndiaOnly) parts.Add("note: \"Only India\" is switched OFF on this server (Security → Wrong passwords), so addresses abroad are not kept away");
            if (traced > 0) parts.Add($"{traced} {(traced == 1 ? "failure" : "failures")} without an address {(traced == 1 ? "was" : "were")} traced to {byAddr.Count} {(byAddr.Count == 1 ? "address" : "addresses")} in the Remote Desktop logs");
            if (notTraced > 0) parts.Add($"for {notTraced} {(notTraced == 1 ? "failure" : "failures")} no address could be found in the Windows logs, so nothing could be blocked for {(notTraced == 1 ? "it" : "them")}");
            List<(string Kind, int N)> kinds;
            lock (Gate) kinds = noIpKinds.GroupBy(x => x.Kind).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).Take(4).ToList();
            if (kinds.Count > 0) parts.Add("failures without an address, by kind: " + string.Join("; ", kinds.Select(k => $"{k.N}× {k.Kind}")));
            var off = Firewall.IsTurnedOff();
            if (off == true) parts.Add("WARNING: Windows Firewall is turned OFF on this server, so no block of SI Remote has any effect — turn it on in SI Remote (the server → Security → Turn on Windows Firewall)");

            return string.Join("; ", parts) + ".";
        }
        catch (Exception) { return ""; }
    }

    /// <summary>More than 100 failed sign-ins in 10 minutes: one e-mail at once (at most one an hour), a minute after the flood was first seen so the blocks are in it.</summary>
    static void FloodAlert(MonitorContext ctx)
    {
        var scan = SecurityManager.Current?.LastScan;
        if (scan is null) return;
        var now = DateTime.Now;
        if (scan.Failed10m <= FloodLimit) { floodSince = null; return; }
        floodSince ??= now;
        if (now - floodSince.Value < TimeSpan.FromSeconds(60) || now - lastFloodAlert < TimeSpan.FromHours(1)) return;
        lastFloodAlert = now;
        var text = $"{scan.Failed10m.ToString("N0", CultureInfo.InvariantCulture)} sign-ins failed within 10 minutes"
            + (scan.TopAddress10m.Length > 0 ? $", most of them from {scan.TopAddress10m}" : "") + ". " + ActionSummary(scan.TopAddress10m);
        ctx.Alerts.Raise("flood", text, TimeSpan.FromMinutes(30));
        ctx.Enforcer.Event("SI Remote", "Failed sign-ins", "Flood", text);
        Log.Write("floods: " + text);
    }

    /// <summary>The client address an RdpCoreTS event carries (event 140: "IPString"; 131: "ClientIP" as address:port), or "".</summary>
    static string IpOf(EventRecord r)
    {
        var doc = XDocument.Parse(r.ToXml());
        foreach (var e in doc.Descendants())
        {
            if (e.Name.LocalName != "Data") continue;
            var ip = Plain(e.Value);
            if (ip.Length > 0) return ip;
        }
        return "";
    }

    /// <summary>"1.2.3.4", "1.2.3.4:5678", "[::1]:5678" or "::ffff:1.2.3.4" → the plain address; "" when the text is not one.</summary>
    static string Plain(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0 || t.Length > 60) return "";
        if (t.StartsWith('['))
        {
            var close = t.IndexOf(']');
            if (close > 0) t = t.Substring(1, close - 1);
        }
        else if (t.Count(c => c == ':') == 1) t = t.Substring(0, t.IndexOf(':'));   // IPv4 with a port
        if (!IPAddress.TryParse(t, out var ip) || (t.Count(c => c == '.') != 3 && !t.Contains(':'))) return "";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return ip.ToString();
    }
}
