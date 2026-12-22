using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;

namespace SIRemote.Monitor;

/// <summary>
/// 4.10 (owner, 9 Dec 2026): a SUCCESSFUL sign-in from an address outside India — Security event 4624 by Remote Desktop (logon type 10), network logon
/// (type 3: Remote Desktop with NLA, file sharing) or unlock/reconnect (type 7), straight to this server or through the SI Remote direct link (Windows
/// logs those as 127.0.0.1; the link service's connection record gives the PC's real address) — blocks that address at once, until an administrator
/// unblocks it, signs out the session it opened and e-mails the admins immediately (alert "foreign-signin"). The only exception is the account's common
/// list of allowed foreign addresses (<see cref="ForeignAllow"/>; it holds every SI Remote server's own address too); not even emergency access.
/// Addresses inside a network and IPv6 (which
/// cannot be placed in a country) are never touched. Runs in BruteGuard's 30-second loop (monitor only); never throws.
/// </summary>
internal static class ForeignGuard
{
    const string Me = "SI Remote";
    static long lastRecord = -1;
    static bool readNoted;
    static DateTime lastRelease = DateTime.MinValue;
    static readonly TimeSpan FirstLookBack = TimeSpan.FromMinutes(15), SignOutFor = TimeSpan.FromMinutes(5);

    /// <summary>A blocked address whose sessions are still being signed out (a session can appear a moment after the sign-in event).</summary>
    sealed class Pending
    {
        public string Addr = "", User = "";
        public DateTime When, Until;
        public readonly HashSet<int> Done = new();
    }
    static readonly List<Pending> pending = new();
    static readonly Dictionary<string, DateTime> acted = new(StringComparer.OrdinalIgnoreCase);   // "addr|user" → when it was last blocked and reported (NLA logs type 3, then type 10)

    public static void Check(MonitorContext ctx)
    {
        try
        {
            ReleaseAllowed(ctx);
            if (!HomeCountry.Ready) return;   // nothing can be placed in a country yet; the first pass after the list is loaded looks 15 minutes back
            foreach (var hit in ReadNew()) Act(ctx, hit.Addr, hit.User, hit.When, hit.Via);
            SignOutPending(ctx);
        }
        catch (Exception e) { Log.Write($"sign-ins from abroad: {e.GetType().Name}: {e.Message}"); }
    }

    sealed record Hit(string Addr, string User, DateTime When, string Via);

    /// <summary>New successful remote sign-ins from public IPv4 addresses outside India that the common list does not allow.</summary>
    static List<Hit> ReadNew()
    {
        var hits = new List<Hit>();
        const string Types = "EventData[Data[@Name='LogonType']='10' or Data[@Name='LogonType']='3' or Data[@Name='LogonType']='7']";
        string filter;
        if (lastRecord >= 0) filter = $"*[System[(EventID=4624) and (EventRecordID > {lastRecord})] and {Types}]";
        else
        {
            var from = DateTime.UtcNow.Subtract(FirstLookBack).ToString("yyyy-MM-dd'T'HH:mm:ss'.000Z'", CultureInfo.InvariantCulture);
            filter = $"*[System[(EventID=4624) and TimeCreated[@SystemTime>='{from}']] and {Types}]";
        }
        List<DirectStore.ConnRecord>? conns = null;
        var newest = lastRecord;
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("Security", PathType.LogName, filter));
            var n = 0;
            for (var r = reader.ReadEvent(); r is not null && n < 5000; r = reader.ReadEvent(), n++)
            {
                using (r)
                {
                    if (r.RecordId is long id && id > newest) newest = id;
                    try
                    {
                        var data = Fields(r);
                        data.TryGetValue("TargetUserName", out var user);
                        user = (user ?? "").Trim();
                        if (user.Length == 0 || user == "-" || user.EndsWith("$", StringComparison.Ordinal) || user.Equals("ANONYMOUS LOGON", StringComparison.OrdinalIgnoreCase)) continue;
                        data.TryGetValue("IpAddress", out var ip);
                        ip = (ip ?? "").Trim();
                        var when = r.TimeCreated ?? DateTime.Now;
                        var via = "Remote Desktop";
                        if (ip == "127.0.0.1" || ip == "::1")
                        {
                            // through the direct link: the link service noted which address the connection with this local port came from
                            data.TryGetValue("IpPort", out var portText);
                            if (!int.TryParse((portText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port)) continue;
                            conns ??= DirectStore.LoadConns();
                            ip = AddrFor(conns, port, when);
                            via = "the SI Remote direct link";
                            if (ip.Length == 0) continue;   // the hosted tunnel, or a connection the link service did not note
                        }
                        if (Firewall.IsLan(ip)) continue;               // inside a network: never
                        var addr = Offenders.Address(ip);
                        if (addr is null) continue;                     // IPv6 and anything else that cannot be placed in a country
                        if (HomeCountry.IsForeign(addr) != true) continue;
                        if (BruteGuard.ForeignAllowed(addr)) continue;  // the account's common list (4.9 rules until the service sent it)
                        hits.Add(new Hit(addr, Identity.ShortName(user), when, via));
                    }
                    catch (Exception) { /* one odd event is not a reason to stop */ }
                }
            }
            lastRecord = newest;   // stays -1 while nothing was found: the next pass looks 15 minutes back again
        }
        catch (Exception e)
        {
            if (!readNoted) { readNoted = true; Log.Write("sign-ins from abroad: the sign-in log could not be read (" + e.GetType().Name + ")"); }
        }
        return hits;
    }

    static void Act(MonitorContext ctx, string addr, string user, DateTime when, string via)
    {
        // 4.10 (owner, 9 Dec 2026): no exception for emergency access either — only the account's common list (the servers' own addresses included)
        var key = addr + "|" + user;
        var p0 = pending.FirstOrDefault(x => x.Addr == addr && string.Equals(x.User, user, StringComparison.OrdinalIgnoreCase));
        if (acted.TryGetValue(key, out var last) && DateTime.Now - last < TimeSpan.FromMinutes(10) && p0 is not null)
        {
            p0.Until = DateTime.Now + SignOutFor;   // the same sign-in seen again (or the next step of it): only the sessions are looked at again
            SignOut(ctx, p0);
            return;
        }
        acted[key] = DateTime.Now;
        foreach (var old in acted.Where(x => DateTime.Now - x.Value > TimeSpan.FromHours(1)).Select(x => x.Key).ToList()) acted.Remove(old);
        var already = BadIps.Rows().Any(x => x.Addr == addr && x.Until is null);
        var ok = already;
        var message = "";
        if (!already)
        {
            try { (ok, message) = BadIps.Add(ctx, addr, null, Me, $"Signed in successfully from outside {HomeCountry.Name} ({Offenders.Clean(user, 40)}): blocked until you unblock it", null, null, foreign: true); }
            catch (Exception e) { ok = false; message = e.GetType().Name; }
        }
        var p = p0;
        if (p is null) { p = new Pending { Addr = addr, User = user, When = when }; pending.Add(p); }
        p.Until = DateTime.Now + SignOutFor;
        if (pending.Count > 200) pending.RemoveRange(0, pending.Count - 200);
        var signedOut = SignOut(ctx, p);
        var block = ok ? (already ? "The address was already blocked" : "The address is blocked until you unblock it on the Security tab")
                       : "The address could NOT be blocked (" + Offenders.Clean(message, 120) + ")";
        var session = signedOut > 0 ? $"{signedOut} {(signedOut == 1 ? "session was" : "sessions were")} signed out"
                                    : $"no session of {user} from there is open now; any it opens in the next {SignOutFor.TotalMinutes:0} minutes is signed out";
        var text = $"{user} signed in successfully from {addr}, outside {HomeCountry.Name}, through {via} ({when:dd MMM HH:mm}). {block}; {session}. Only addresses on the account's list of addresses allowed abroad (Console → Allowed abroad) may sign in from outside {HomeCountry.Name}.";
        ctx.Alerts.Raise("foreign-signin", text, TimeSpan.FromMinutes(10));
        ctx.Enforcer.Event(Me, "Sign-in from abroad", ok ? "Blocked" : "Not blocked", text);
        Log.Write($"sign-ins from abroad: {user} from {addr} via {via}: {(ok ? "blocked" : "not blocked: " + message)}, {signedOut} signed out");
    }

    /// <summary>Signs out the sessions of this person that came from that address (or started at the time of that sign-in). Returns how many.</summary>
    static int SignOut(MonitorContext ctx, Pending p)
    {
        var count = 0;
        try
        {
            foreach (var s in Native.Sessions())
            {
                if (p.Done.Contains(s.Id) || s.Id < 1) continue;
                if (!string.Equals(Identity.ShortName(s.User), p.User, StringComparison.OrdinalIgnoreCase)) continue;
                var (origin, address) = SessionOrigin.Of(ctx.Store, s.Id, s.User);
                var fromThere = origin == "direct" && Offenders.Address(address) == p.Addr;
                var startedThen = s.LogonTime is DateTime lt && lt >= p.When.AddMinutes(-2) && lt <= p.When.AddMinutes(5);
                if (!fromThere && !startedThen) continue;
                var done = SessionTools.LogOff(s.Id) || SessionTools.Disconnect(s.Id);
                if (done) { p.Done.Add(s.Id); count++; }
                Log.Write($"sign-ins from abroad: session {s.Id} of {p.User} ({p.Addr}): {(done ? "signed out" : "could not be signed out")}");
            }
        }
        catch (Exception e) { Log.Write($"sign-ins from abroad: sessions could not be signed out ({e.GetType().Name})"); }
        return count;
    }

    static void SignOutPending(MonitorContext ctx)
    {
        pending.RemoveAll(x => x.Until <= DateTime.Now);
        foreach (var p in pending)
        {
            var n = SignOut(ctx, p);
            if (n > 0) ctx.Enforcer.Event(Me, "Sign-in from abroad", "Signed out", $"{n} {(n == 1 ? "session" : "sessions")} of {p.User} from {p.Addr} (outside {HomeCountry.Name}) signed out.");
        }
    }

    /// <summary>
    /// Every 5 minutes: an address SI Remote blocked by itself that is on the account's common list now (for example another SI Remote server, or an address a
    /// super-admin allowed abroad) is unblocked — that list is the account's decision that it may connect.
    /// </summary>
    static void ReleaseAllowed(MonitorContext ctx)
    {
        if (DateTime.UtcNow - lastRelease < TimeSpan.FromMinutes(5) || SecurityManager.Current is null || !ForeignAllow.Known) return;
        lastRelease = DateTime.UtcNow;
        foreach (var r in BadIps.Rows().Where(x => x.By == Me && ForeignAllow.Contains(x.Addr)).ToList())
        {
            var (ok, message) = BadIps.Remove(ctx, r.Addr, Me);
            Log.Write($"allowed abroad: {r.Addr} is on the account's list, so SI Remote's block of it was lifted: {(ok ? "done" : message)}");
            if (ok) ctx.Enforcer.Event(Me, "Blocked addresses", "Unblocked", $"{r.Addr} was unblocked: it is on the account's list of addresses allowed abroad.");
        }
    }

    static string AddrFor(List<DirectStore.ConnRecord> conns, int port, DateTime when)
    {
        var addr = "";
        var best = DateTime.MinValue;
        foreach (var c in conns)
        {
            if (c.Port != port || string.IsNullOrEmpty(c.Addr) || !DateTimeOffset.TryParse(c.At, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            var local = at.LocalDateTime;
            if (local > when.AddSeconds(10) || (when - local).TotalMinutes > 15) continue;
            if (local > best) { best = local; addr = c.Addr!; }
        }
        return addr;
    }

    static Dictionary<string, string> Fields(EventRecord r)
    {
        var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var doc = XDocument.Parse(r.ToXml());
        foreach (var e in doc.Descendants())
        {
            if (e.Name.LocalName != "Data") continue;
            var name = (string?)e.Attribute("Name");
            if (!string.IsNullOrEmpty(name)) data[name] = e.Value ?? "";
        }
        return data;
    }
}
