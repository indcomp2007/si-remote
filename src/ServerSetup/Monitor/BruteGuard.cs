using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace SIRemote.Monitor;

/// <summary>The thresholds of the wrong-password protection (CONTRACT-2.3.md, BruteGuard). Changed on the Security tab by the main administrator.</summary>
internal sealed class BruteSettings
{
    public bool On { get; set; } = true;
    public int PauseAfter { get; set; } = 5;          // wrong passwords ...
    public int PauseWindowMin { get; set; } = 10;     // ... within these minutes pause the PC ...
    public int PauseMin { get; set; } = 15;           // ... for this long (4.9: no longer used — nothing is paused or blocked for a time)
    public int BlockAfter { get; set; } = 5;          // 4.9: wrong passwords for one Windows user ...
    public int BlockWindowMin { get; set; } = 1440;   // ... within these minutes lock that user until an administrator unlocks it (the Windows lockout policy)
    public bool LockAccount { get; set; } = true;     // write that Windows lockout policy (threshold = BlockAfter, window = BlockWindowMin, duration = until unlocked)
    public int Rev { get; set; }                       // 4.9: settings older than 49 (or a file without it) get the 4.9 defaults once (see BruteGuard.Load)
    // 2.4: internet addresses only (never PCs or addresses inside the network)
    public int PermAfter { get; set; } = 5;           // wrong passwords ... (0 = off). 4.10 (owner, 12 Dec 2026): 5 for addresses in India
    public int PermWindowMin { get; set; } = 1440;    // ... within these minutes block the address at the firewall with no end
    public bool UnknownOn { get; set; } = true;       // block an address permanently that tries user names that do not exist ...
    public int UnknownNames { get; set; } = 2;        // ... this many different names, or ...
    public int UnknownTries { get; set; } = 3;        // ... this many attempts (within 24 hours)
    // 2.9: an internet address outside India is blocked with no end at its first wrong password (unless it is an exception or signed in lately)
    public bool ForeignBlock { get; set; } = true;
}

/// <summary>2.9: one line of the daily e-mail about sign-in attempts (what would have been an e-mail of its own before).</summary>
internal sealed class BruteDigestItem
{
    public string At { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>2.4: one attempt with a user name that does not exist (Security event 4625, status 0xC0000064), kept for 24 hours.</summary>
internal sealed class BruteUnknownTry
{
    public string At { get; set; } = "";
    public string Name { get; set; } = "";
}

/// <summary>One PC (by hardware id; fallback: certificate fingerprint, else address) and its wrong passwords.</summary>
internal sealed class BrutePcState
{
    public string Name { get; set; } = "";
    public string CertFp { get; set; } = "";
    public string Addr { get; set; } = "";
    public string LastUser { get; set; } = "";
    public string LastAt { get; set; } = "";
    public List<string> Failures { get; set; } = new();   // times ("o") of wrong passwords, newest last
    public string? PausedUntil { get; set; }
    public string? LastPause { get; set; }                // the pause counts only wrong passwords after this time again
    public bool Blocked { get; set; }                     // 2.4: written automatically for an address ("addr:...") only; for a PC it is true only together with AdminBlocked
    public string? BlockedUntil { get; set; }             // null = until unblocked (the only form 2.3 writes)
    public string BlockedAt { get; set; } = "";
    public bool Permanent { get; set; }                   // 2.4: an internet address blocked at the firewall with no end (until unblocked on the Security tab)
    public bool AdminBlocked { get; set; }                // 2.4: a PC blocked by an explicit action of the main administrator (the only way a PC is ever blocked)
    public string? KnownAlertAt { get; set; }             // 2.4: when the "known address, not blocked" alert was last written for this address (once an hour)
    public List<BruteUnknownTry> Unknown { get; set; } = new();   // 2.4: attempts with user names that do not exist (last 24 hours)
    public List<string> Tried { get; set; } = new();      // 4.10: the user names tried from here (the last 10 different ones)
    public string? LanAlertAt { get; set; }
    public string? LastBlockError { get; set; }           // 4.14: why the firewall refused the last block (for the flood e-mail)
    public string? RetryBlockAt { get; set; }             // 4.10: a permanent block the firewall refused is tried again after this time               // 4.10: when the "failed sign-ins from inside the network" alert was last raised (once a day)
}

internal sealed class BruteUserState
{
    public List<string> Failures { get; set; } = new();
    public string LastAt { get; set; } = "";
}

/// <summary>A pause or a block that happened in the link service: the monitor turns it into an alert for the administrators.</summary>
internal sealed class BruteNotice
{
    public string At { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>The Windows lockout policy as it was before SI Remote wrote it (NetUserModals level 3, seconds; 0xFFFFFFFF = never).</summary>
internal sealed class BruteLockout
{
    public bool Applied { get; set; }
    public uint OldThreshold { get; set; }
    public uint OldDuration { get; set; }
    public uint OldWindow { get; set; }
    public uint Threshold { get; set; }
    public uint Duration { get; set; }
    public uint Window { get; set; }
}

/// <summary>
/// A firewall block that is due for an internet address (a key "addr:..."): written by whichever process paused or blocked the address, carried out by
/// the usage monitor only (<see cref="BruteGuard.ApplyFirewall"/>), which is the one process that writes firewall rules. Minutes = how long; 0 = no end (2.4).
/// </summary>
internal sealed class BruteFirewallAction
{
    public string Addr { get; set; } = "";
    public int Minutes { get; set; }
    public string Reason { get; set; } = "";
    public string At { get; set; } = "";
}

/// <summary>The file <c>&lt;DataDir&gt;\harden\brute.json</c>.</summary>
internal sealed class BruteFile
{
    public BruteSettings Settings { get; set; } = new();
    public Dictionary<string, BrutePcState> Pcs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, BruteUserState> Users { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<BruteNotice> Notices { get; set; } = new();
    public BruteLockout? Lockout { get; set; }
    public List<BruteFirewallAction> Firewall { get; set; } = new();   // pending firewall actions (see BruteFirewallAction)
    public string? ExposedAlertAt { get; set; }                        // when the "exposed" alert was last raised (once a day at most)
    public Dictionary<string, string> Successes { get; set; } = new(StringComparer.Ordinal);   // 2.4: internet address → last successful sign-in (event 4624, or an enrolled PC over the direct link), kept 30 days
    public Dictionary<string, string> Exceptions { get; set; } = new(StringComparer.Ordinal);  // 2.9: address → who unblocked it by hand and when; never blocked automatically again
    public List<BruteDigestItem> Digest { get; set; } = new();          // 2.9: what happened since the last daily e-mail
    public string? DigestSentAt { get; set; }                           // 2.9: when the daily e-mail was last sent
}

/// <summary>
/// 2.3: protection against guessed passwords, per PC and per person (CONTRACT-2.3.md "BruteGuard"). Shared by two processes through
/// <c>harden\brute.json</c> under one named mutex: the link service counts the results of the in-band pre-check and refuses the certificate of a
/// blocked PC inside the handshake (<see cref="Refused"/>); the usage monitor counts the pre-checks of tunnel PCs (/api/authcheck), reads Security
/// event 4625, turns pauses and blocks into alerts, answers the Security tab and keeps the Windows lockout policy (tracked and put back).
/// An internet address (key "addr:...") that is paused or blocked is also blocked at the firewall for that time (24 hours for a block): the action is
/// queued in the file and carried out by the monitor alone (<see cref="ApplyFirewall"/>), through BadIps like a block made on the Security tab.
/// 2.4: an internet address is blocked with no end (<see cref="ApplyPermanent"/>, monitor only) after PermAfter wrong passwords in PermWindowMin minutes, or
/// after UnknownNames different user names that do not exist / UnknownTries such attempts in 24 hours (event 4625, status 0xC0000064) — unless the
/// address is on the allowed list of the port, or signed in successfully (event 4624) within 30 days. Such a block is shared with the other servers of
/// the account as permanent, and unblocking it on the Security tab lifts it everywhere.
/// 2.4 (known-good): an address that signed in successfully within 30 days, or is on the allowed list of the port, is never paused, blocked or written to
/// the firewall at all — the administrators only get an alert (once an hour per address), and a block it holds from before is lifted (<see cref="ReleaseKnownGood"/>).
/// Sign-ins over the direct link reach Windows from 127.0.0.1, so event 4624 never shows the office's address: the link service notes the address of every
/// enrolled PC that completes the handshake, and of every pre-check that passes, as a success itself (<see cref="NoteLinkSuccess"/>, both processes, at most once
/// in 10 minutes per address), and the monitor's next pass lifts any block that address holds.
/// A PC (a hardware id or a certificate) is only ever paused automatically: it is blocked solely by the main administrator (<see cref="Block"/>, AdminBlocked),
/// and only such a PC is refused at the handshake (<see cref="Refused"/>); an enrolled PC is never refused for a block of its address. A file from 2.3 with a
/// PC marked Blocked is read as not blocked.
/// Nothing here ever logs a password.
/// </summary>
internal static class BruteGuard
{
    const string FileName = "brute.json";
    const string MutexName = @"Global\SIRemote.Brute";
    const int MaxPcs = 2000, MaxUsers = 2000, MaxNotices = 50, MaxFailures = 1000, MaxFirewall = 100, MaxUnknown = 200, MaxSuccesses = 2000, MaxNamesShown = 5, MaxDigest = 3000, MaxExceptions = 500;
    static readonly TimeSpan UnknownKeep = TimeSpan.FromHours(24), SuccessKeep = TimeSpan.FromDays(30), KnownAlertEvery = TimeSpan.FromHours(1);
    static readonly TimeSpan LinkNoteEvery = TimeSpan.FromMinutes(10);   // NoteLinkSuccess writes the file at most this often per address
    static readonly Dictionary<string, DateTime> linkNoted = new(StringComparer.Ordinal);   // address → when NoteLinkSuccess last wrote it (this process; under Gate)
    const string UnknownStatus = "0xc0000064";   // STATUS_NO_SUCH_USER
    const string Me = "SI Remote";
    const string Permanently = " It stays blocked at the firewall until you unblock it on the Security tab.";   // 4.9: blocks are per server, not shared
    const string AddrPrefix = "addr:";
    static readonly object Gate = new();
    static Mutex? shared;
    static bool mutexTried;
    static BruteFile? cache;
    static DateTime cacheAt = DateTime.MinValue;
    static DateTime lastScanUtc = DateTime.MinValue;
    static long lastRecord = -1;
    static long lastSuccessRecord = -1;
    static bool scanNoted, successNoted;

    public sealed record Verdict(string State, int RetryAfter);   // ok | paused | blocked
    /// <summary>One line of the Security tab. Known (2.4) = an address that signed in lately or is on the allowed list: never blocked. AdminBlocked = a PC blocked by the main administrator.</summary>
    public sealed record PcRow(string Id, string Name, string CertFp8, string User, int Failures, string State, string? Until, bool Permanent, List<string> Names, bool Known, bool AdminBlocked);

    // ───────── the file ─────────

    static Mutex? SharedMutex()
    {
        lock (Gate)
        {
            if (mutexTried) return shared;
            mutexTried = true;
            try { shared = new Mutex(false, MutexName); }
            catch (Exception e)
            {
                Log.Write($"wrong passwords: the shared lock could not be made ({e.GetType().Name}); each service keeps its own count");
                shared = null;
            }
            return shared;
        }
    }

    /// <summary>Runs <paramref name="work"/> on the file: read, change, write when it returns true. One process at a time; never throws.</summary>
    static T Transact<T>(Func<BruteFile, (bool Save, T Result)> work, T fallback)
    {
        var m = SharedMutex();
        var held = false;
        try
        {
            if (m is not null)
            {
                try { held = m.WaitOne(3000); }
                catch (AbandonedMutexException) { held = true; }
            }
            BruteFile f;
            lock (Gate)
            {
                f = Load();
                var (save, result) = work(f);
                if (save)
                {
                    Trim(f);
                    try { HardenStore.WriteJson(FileName, f); }
                    catch (Exception e) { Log.Write($"wrong passwords: the file could not be written ({e.GetType().Name})"); }
                }
                cache = f;
                cacheAt = DateTime.UtcNow;
                return result;
            }
        }
        catch (Exception e)
        {
            Log.Write($"wrong passwords: {e.GetType().Name}: {e.Message}");
            return fallback;
        }
        finally
        {
            if (held)
            {
                try { m!.ReleaseMutex(); } catch (Exception) { /* not ours any more */ }
            }
        }
    }

    static BruteFile Load()
    {
        BruteFile? f = null;
        try { f = HardenStore.ReadJson<BruteFile>(FileName); }
        catch (Exception) { f = null; }
        f ??= new BruteFile();
        f.Settings ??= new BruteSettings();
        // 4.9 (owner, 23 Nov 2026): India only; IP blocked after 10 wrong passwords or 3 tries with a missing/disabled name; user locked after 5; all until an admin unblocks
        if (f.Settings.Rev < 49) f.Settings = new BruteSettings();   // Clean() stamps Rev 410
        // 4.10 (owner, 12 Dec 2026): an address in India is blocked for good after 5 wrong user names or passwords (was 10); once, a higher setting comes down to 5
        else if (f.Settings.Rev < 410 && (f.Settings.PermAfter <= 0 || f.Settings.PermAfter > 5)) f.Settings.PermAfter = 5;
        f.Settings = Clean(f.Settings);
        f.Pcs = new Dictionary<string, BrutePcState>(f.Pcs ?? new Dictionary<string, BrutePcState>(), StringComparer.OrdinalIgnoreCase);
        f.Users = new Dictionary<string, BruteUserState>(f.Users ?? new Dictionary<string, BruteUserState>(), StringComparer.OrdinalIgnoreCase);
        f.Notices ??= new List<BruteNotice>();
        f.Firewall ??= new List<BruteFirewallAction>();
        f.Firewall.RemoveAll(a => a is null || string.IsNullOrEmpty(a.Addr));
        foreach (var a in f.Firewall) { a.Reason ??= ""; a.At ??= ""; }
        foreach (var (key, p) in f.Pcs)
        {
            p.Failures ??= new List<string>();
            p.Unknown ??= new List<BruteUnknownTry>();
            p.Unknown.RemoveAll(t => t is null || string.IsNullOrEmpty(t.At));
            foreach (var t in p.Unknown) t.Name ??= "";
            p.Name ??= ""; p.CertFp ??= ""; p.Addr ??= ""; p.LastUser ??= ""; p.LastAt ??= ""; p.BlockedAt ??= "";
            // 2.4: a PC (not an address) is blocked only by the main administrator; a block 2.3 wrote automatically is read as no block
            if (!IsAddrKey(key))
            {
                p.Permanent = false;
                if (p.Blocked && !p.AdminBlocked) { p.Blocked = false; p.BlockedUntil = null; p.BlockedAt = ""; }
                if (p.AdminBlocked) p.Blocked = true;
            }
            else p.AdminBlocked = false;
        }
        foreach (var u in f.Users.Values) { u.Failures ??= new List<string>(); u.LastAt ??= ""; }
        f.Successes = new Dictionary<string, string>(f.Successes ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        f.Exceptions = new Dictionary<string, string>(f.Exceptions ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        f.Digest ??= new List<BruteDigestItem>();
        f.Digest.RemoveAll(d => d is null || string.IsNullOrEmpty(d.Text));
        return f;
    }

    /// <summary>A read that is good enough for a few seconds (the link service asks for every connection).</summary>
    static BruteFile Current()
    {
        lock (Gate)
        {
            if (cache is not null && (DateTime.UtcNow - cacheAt).TotalSeconds < 3) return cache;
        }
        return Transact(f => (false, f), new BruteFile());
    }

    static void Trim(BruteFile f)
    {
        var now = DateTimeOffset.Now;
        var keep = TimeSpan.FromMinutes(Math.Max(Math.Max(f.Settings.PauseWindowMin, f.Settings.BlockWindowMin), f.Settings.PermAfter > 0 ? f.Settings.PermWindowMin : 0) + 1);
        foreach (var p in f.Pcs.Values)
        {
            p.Failures.RemoveAll(t => !Parse(t, out var at) || now - at > keep);
            if (p.Failures.Count > MaxFailures) p.Failures.RemoveRange(0, p.Failures.Count - MaxFailures);
            p.Unknown.RemoveAll(t => !Parse(t.At, out var at) || now - at > UnknownKeep);
            if (p.Unknown.Count > MaxUnknown) p.Unknown.RemoveRange(0, p.Unknown.Count - MaxUnknown);
        }
        foreach (var key in f.Successes.Where(x => !Parse(x.Value, out var at) || now - at > SuccessKeep).Select(x => x.Key).ToList()) f.Successes.Remove(key);
        if (f.Successes.Count > MaxSuccesses)
            foreach (var key in f.Successes.OrderBy(x => x.Value, StringComparer.Ordinal).Take(f.Successes.Count - MaxSuccesses).Select(x => x.Key).ToList()) f.Successes.Remove(key);
        foreach (var u in f.Users.Values)
        {
            u.Failures.RemoveAll(t => !Parse(t, out var at) || now - at > keep);
            if (u.Failures.Count > MaxFailures) u.Failures.RemoveRange(0, u.Failures.Count - MaxFailures);
        }
        // forget PCs and people nothing is known about any more (not paused, not blocked, no failures, nothing seen for a day)
        foreach (var key in f.Pcs.Where(x => Idle(x.Value, now)).Select(x => x.Key).ToList()) f.Pcs.Remove(key);
        foreach (var key in f.Users.Where(x => x.Value.Failures.Count == 0 && (!Parse(x.Value.LastAt, out var at) || now - at > TimeSpan.FromDays(1))).Select(x => x.Key).ToList()) f.Users.Remove(key);
        if (f.Pcs.Count > MaxPcs)
            foreach (var key in f.Pcs.OrderBy(x => x.Value.Blocked || x.Value.AdminBlocked ? 1 : 0).ThenBy(x => x.Value.LastAt, StringComparer.Ordinal).Take(f.Pcs.Count - MaxPcs).Select(x => x.Key).ToList()) f.Pcs.Remove(key);
        if (f.Users.Count > MaxUsers)
            foreach (var key in f.Users.OrderBy(x => x.Value.LastAt, StringComparer.Ordinal).Take(f.Users.Count - MaxUsers).Select(x => x.Key).ToList()) f.Users.Remove(key);
        if (f.Notices.Count > MaxNotices) f.Notices.RemoveRange(0, f.Notices.Count - MaxNotices);
        if (f.Firewall.Count > MaxFirewall) f.Firewall.RemoveRange(0, f.Firewall.Count - MaxFirewall);
        if (f.Digest.Count > MaxDigest) f.Digest.RemoveRange(0, f.Digest.Count - MaxDigest);
        if (f.Exceptions.Count > MaxExceptions)
            foreach (var key in f.Exceptions.OrderBy(x => x.Value, StringComparer.Ordinal).Take(f.Exceptions.Count - MaxExceptions).Select(x => x.Key).ToList()) f.Exceptions.Remove(key);
    }

    /// <summary>The internet address behind a key "addr:...", in its plain form; null for any other key and for addresses inside the network or this server.</summary>
    static string? PublicAddress(string key) => IsAddrKey(key) ? Offenders.Address(key.Substring(AddrPrefix.Length)) : null;

    /// <summary>True for a key that stands for an address ("addr:..."), not a PC. The empty key "addr:" (a tunnel PC without an id) counts too.</summary>
    static bool IsAddrKey(string key) => key.StartsWith(AddrPrefix, StringComparison.Ordinal);

    /// <summary>The address text behind a key "addr:...", normalised when it is a public IPv4 address (the form <see cref="BruteFile.Successes"/> is keyed by); "" for a PC.</summary>
    static string AddressOf(string key)
    {
        if (!IsAddrKey(key)) return "";
        var raw = key.Substring(AddrPrefix.Length).Trim();
        return Offenders.Address(raw) ?? raw;
    }

    /// <summary>The allowed list of the Remote Desktop port, from the live rules (monitor) or policy.json (link service). Never throws.</summary>
    static List<string> AllowFrom()
    {
        try { return AuthCheck.PolicySource()?.Port?.AllowFrom ?? new List<string>(); }
        catch (Exception) { return new List<string>(); }
    }

    /// <summary>
    /// 2.4: true for an address that is known to be good: it signed in successfully (event 4624) within 30 days, or it is on the allowed list of the
    /// Remote Desktop port. Such an address is never paused, blocked or written to the firewall; only an alert is raised. False for every PC key.
    /// </summary>
    static bool KnownGood(BruteFile f, string key, DateTimeOffset now, List<string>? allowFrom)
    {
        if (!IsAddrKey(key)) return false;
        var addr = AddressOf(key);
        if (addr.Length == 0) return false;
        // 4.9 (owner, 9 Dec 2026): a successful sign-in no longer protects an address (348 wrong passwords from one that had signed in were never blocked):
        // only the list of allowed addresses (exceptions) or the port's allowed list does
        // 4.10: an address outside India only when it is on the account's common list (ForeignAllow); the per-server lists count for India only
        return SparedBy(f, addr, allowFrom ?? AllowFrom());
    }

    /// <summary>4.10: whether an address is never blocked automatically, given the file and the port's allowed list (see <see cref="Spared"/>).</summary>
    static bool SparedBy(BruteFile f, string addr, List<string> allowFrom)
    {
        if (Firewall.IsLan(addr)) return true;   // 4.10: inside a network or this computer: never blocked by any automatic rule
        if (ForeignAllow.Contains(addr)) return true;
        var local = f.Exceptions.ContainsKey(addr) || Offenders.IsAllowed(addr, allowFrom);
        if (!local) return false;
        return !ForeignAllow.Known || HomeCountry.IsForeign(addr) != true;   // a per-server entry no longer lets an address outside India through
    }

    /// <summary>
    /// 4.10: true for an address no automatic rule may block: inside a network or this computer, on the account's common list of allowed foreign addresses,
    /// or (in India, or while the service has not sent the common list yet) on this server's allowed addresses or the port's allowed list. Both processes.
    /// </summary>
    public static bool Spared(string? addr)
    {
        var raw = (addr ?? "").Trim();
        if (raw.Length == 0) return false;
        if (Firewall.IsLan(raw)) return true;
        try { return SparedBy(Current(), Offenders.Address(raw) ?? raw, AllowFrom()); }
        catch (Exception) { return false; }
    }

    /// <summary>4.10 (12 Dec 2026): why an address is never blocked automatically, in words for the flood e-mail; null when it may be blocked.</summary>
    public static string? WhyNotBlocked(string? addr)
    {
        var raw = (addr ?? "").Trim();
        if (raw.Length == 0) return null;
        if (Firewall.IsLan(raw)) return "it is inside the network (a router that forwards Remote Desktop from the internet makes attacks look like they come from it)";
        try
        {
            var a = Offenders.Address(raw) ?? raw;
            if (ForeignAllow.Contains(a)) return "it is on the account's list of addresses allowed abroad (or it is one of your servers)";
            if (!SparedBy(Current(), a, AllowFrom())) return null;
            return Current().Exceptions.ContainsKey(a) ? "an admin unblocked it by hand, so it is never blocked automatically (Security tab → allowed addresses)" : "it is on the Remote Desktop port's list of allowed addresses";
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// 4.14 (TSTALLY, 13 Dec 2026: Korean addresses were reported "below the limit (5 wrong tries in India)"): what the rules see for one address that is
    /// not blocked yet: the failures recorded for it, where it is (India / abroad / cannot be told) and what stops the block. For the flood e-mail.
    /// </summary>
    public static string Diagnose(string addr)
    {
        try
        {
            var f = Current();
            var s = f.Settings;
            if (!s.On) return "the wrong-password guard is switched OFF on this server, so nothing is counted or blocked";
            var now = DateTimeOffset.Now;
            f.Pcs.TryGetValue(AddrPrefix + addr, out var p);
            var n = p is null ? 0 : p.Failures.Count(t => Parse(t, out var at) && now - at <= TimeSpan.FromMinutes(s.PermWindowMin));
            var foreign = HomeCountry.IsForeign(addr);
            var where = foreign == true ? "outside India" : foreign == false ? "in India" : "country unknown (India's address list is not available)";
            var bits = new List<string> { $"{n} wrong {(n == 1 ? "try" : "tries")} recorded", where };
            if (p is not null && Parse(p.RetryBlockAt, out var retry) && retry > now)
                bits.Add($"the firewall REFUSED the block ({(p.LastBlockError ?? "no reason given")}); tried again at {retry:HH:mm}");
            else if (foreign == true && !s.ForeignBlock) bits.Add("\"block outside India at the first try\" is switched OFF");
            else if (p is not null && p.Permanent) bits.Add("marked blocked here but missing from the list of blocked addresses: blocked again within a minute" + (p.LastBlockError is { Length: > 0 } le ? $" (last refusal: {le})" : ""));
            else if (KnownGood(f, AddrPrefix + addr, now, AllowFrom())) bits.Add("on an allowed list, so never blocked automatically");
            else if (foreign == true || (s.PermAfter > 0 && n >= s.PermAfter)) bits.Add("due to be blocked at the next pass" + (p?.LastBlockError is { Length: > 0 } le2 ? $" (the last attempt was refused: {le2})" : ""));
            else bits.Add(s.PermAfter > 0 ? $"blocked at {s.PermAfter}" : "the limit is switched off");
            return string.Join(", ", bits);
        }
        catch (Exception) { return ""; }
    }

    /// <summary>4.10: the addresses on this server's list of allowed addresses (for the one-time hand-over of foreign entries to the common list).</summary>
    public static List<string> ExceptionAddresses() => Current().Exceptions.Keys.ToList();

    /// <summary>
    /// Whether this entry refuses sign-ins right now: a PC only when the main administrator blocked it; an address when it is blocked and not known-good.
    /// </summary>
    static bool BlockedNow(BruteFile f, string key, BrutePcState p, DateTimeOffset now, List<string>? allowFrom = null)
    {
        if (p.AdminBlocked) return true;
        if (!p.Blocked || !IsAddrKey(key)) return false;   // a PC is never blocked by the count alone
        return !KnownGood(f, key, now, allowFrom);
    }

    static bool Idle(BrutePcState p, DateTimeOffset now)
    {
        if (p.Blocked || p.AdminBlocked || p.Failures.Count > 0 || p.Unknown.Count > 0) return false;
        if (Parse(p.PausedUntil, out var pu) && pu > now) return false;
        return !Parse(p.LastAt, out var at) || now - at > TimeSpan.FromDays(1);
    }

    static bool Parse(string? text, out DateTimeOffset at)
    {
        at = default;
        return !string.IsNullOrEmpty(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
    }

    // ───────── settings ─────────

    public static BruteSettings Clean(BruteSettings s) => new()
    {
        On = s.On,
        PauseAfter = Math.Clamp(s.PauseAfter, 1, 100),
        PauseWindowMin = Math.Clamp(s.PauseWindowMin, 1, 1440),
        PauseMin = Math.Clamp(s.PauseMin, 1, 1440),
        BlockAfter = Math.Clamp(s.BlockAfter, 1, 999),
        BlockWindowMin = Math.Clamp(s.BlockWindowMin, 1, 10080),
        LockAccount = s.LockAccount,
        PermAfter = Math.Clamp(s.PermAfter, 0, 1000),
        PermWindowMin = Math.Clamp(s.PermWindowMin, 1, 10080),
        UnknownOn = s.UnknownOn,
        UnknownNames = Math.Clamp(s.UnknownNames, 1, 20),
        UnknownTries = Math.Clamp(s.UnknownTries, 1, 100),
        ForeignBlock = s.ForeignBlock,
        Rev = 410,
    };

    public static BruteSettings ReadSettings() => Current().Settings;

    /// <summary>Checks and stores new thresholds. Returns a sentence that says what is wrong, or null when it worked. The lockout policy follows (monitor only).</summary>
    public static string? SaveSettings(BruteSettings s, string who)
    {
        if (s.PauseAfter is < 1 or > 100) return "Pause after 1 to 100 wrong passwords.";
        if (s.PauseWindowMin is < 1 or > 1440) return "Count wrong passwords over 1 to 1440 minutes.";
        if (s.PauseMin is < 1 or > 1440) return "Pause for 1 to 1440 minutes.";
        if (s.BlockAfter is < 1 or > 999) return "Lock a Windows user after 1 to 999 wrong passwords.";
        if (s.BlockWindowMin is < 1 or > 10080) return "Count a user's wrong passwords over 1 to 10080 minutes.";
        if (s.PermAfter is < 0 or > 1000) return "Block an address permanently after 1 to 1000 wrong passwords, or 0 for never.";
        if (s.PermWindowMin is < 1 or > 10080) return "Count wrong passwords for the permanent block over 1 to 10080 minutes.";
        if (s.UnknownNames is < 1 or > 20) return "Block after 1 to 20 different user names that do not exist.";
        if (s.UnknownTries is < 1 or > 100) return "Block after 1 to 100 attempts with user names that do not exist.";
        var clean = Clean(s);
        Transact(f => { f.Settings = clean; return (true, true); }, false);
        Log.Write($"wrong passwords: settings changed by {who} ({(clean.On ? "on" : "off")}, pause after {clean.PauseAfter} in {clean.PauseWindowMin} min for {clean.PauseMin} min, block after {clean.BlockAfter} in {clean.BlockWindowMin} min, " +
            $"permanent after {(clean.PermAfter > 0 ? clean.PermAfter + " in " + clean.PermWindowMin + " min" : "never")}, unknown names {(clean.UnknownOn ? $"{clean.UnknownNames} names / {clean.UnknownTries} tries" : "off")}, Windows lockout {(clean.LockAccount ? "on" : "off")})");
        SyncLockout();
        return null;
    }

    public static JsonObject SettingsJson(BruteSettings s) => new()
    {
        ["on"] = s.On,
        ["pauseAfter"] = s.PauseAfter,
        ["pauseWindowMin"] = s.PauseWindowMin,
        ["pauseMin"] = s.PauseMin,
        ["blockAfter"] = s.BlockAfter,
        ["blockWindowMin"] = s.BlockWindowMin,
        ["lockAccount"] = s.LockAccount,
        ["permAfter"] = s.PermAfter,
        ["permWindowMin"] = s.PermWindowMin,
        ["unknownOn"] = s.UnknownOn,
        ["unknownNames"] = s.UnknownNames,
        ["unknownTries"] = s.UnknownTries,
        ["foreignBlock"] = s.ForeignBlock,
        ["rev"] = s.Rev,   // 4.9: the admin window shows the 4.9 rules (no pause, user lock until unlocked)
        ["homeCountry"] = HomeCountry.Name,
        ["homeListReady"] = HomeCountry.Ready,
    };

    // ───────── keys ─────────

    public static bool IsHardwareId(string? id) => id is not null && id.Length == 16 && id.All(char.IsAsciiHexDigit);

    static bool IsFingerprint(string? fp) => fp is not null && fp.Length == 64 && fp.All(char.IsAsciiHexDigit);

    /// <summary>The key a PC is counted under: its hardware id; else the id the service knows for its certificate; else the certificate; else the address.</summary>
    public static string KeyFor(string? pcId, string? certFp, string? addr)
    {
        if (IsHardwareId(pcId)) return pcId!.ToLowerInvariant();
        if (IsFingerprint(certFp))
        {
            try
            {
                var row = PcIdentity.Lookup(certFp);
                if (row is not null && IsHardwareId(row.Id)) return row.Id.ToLowerInvariant();
            }
            catch (Exception) { /* no description: the certificate itself is the key */ }
            return "fp:" + certFp!.ToLowerInvariant();
        }
        return "addr:" + (addr ?? "").Trim();
    }

    /// <summary>The name of the PC as the alerts and the list show it: "OFFICE-3 (ID ABCD-1234)", or what is known.</summary>
    static string Label(string key, BrutePcState p)
    {
        var name = p.Name;
        if (name.Length == 0 && IsHardwareId(key))
        {
            try { name = PcIdentity.All().FirstOrDefault(r => string.Equals(r.Id, key, StringComparison.OrdinalIgnoreCase))?.Name ?? ""; }
            catch (Exception) { name = ""; }
        }
        if (IsHardwareId(key))
        {
            var id = key.ToUpperInvariant();
            var shortId = id.Substring(0, 4) + "-" + id.Substring(4, 4);
            return name.Length > 0 ? $"PC {name} (ID {shortId})" : $"PC with ID {shortId}";
        }
        if (key.StartsWith("fp:", StringComparison.Ordinal)) return name.Length > 0 ? $"PC {name}" : "PC with certificate " + key.Substring(3, 8).ToUpperInvariant();
        if (IsAddrKey(key)) return "address " + key.Substring(AddrPrefix.Length);
        return name.Length > 0 ? "PC " + name : "PC " + key;
    }

    // ───────── the questions the pre-check asks ─────────

    /// <summary>
    /// ok, or paused / blocked with the seconds to wait (0 for a block, which lasts until an administrator unblocks the PC). A PC is "blocked" only when the
    /// main administrator blocked it (that holds even while the counting is off); an address only when it is blocked and not known-good. A known-good
    /// address is never paused.
    /// </summary>
    public static Verdict Check(string key, string? certFp = null)
    {
        try
        {
            var f = Current();
            var found = Find(f, key, certFp);
            if (found is null) return new Verdict("ok", 0);
            var (k, p) = found.Value;
            var now = DateTimeOffset.Now;
            if (p.AdminBlocked) return new Verdict("blocked", 0);
            if (!f.Settings.On) return new Verdict("ok", 0);
            var allowFrom = IsAddrKey(k) ? AllowFrom() : null;
            if (BlockedNow(f, k, p, now, allowFrom)) return new Verdict("blocked", 0);
            if (KnownGood(f, k, now, allowFrom)) return new Verdict("ok", 0);
            if (Parse(p.PausedUntil, out var until) && until > now)
                return new Verdict("paused", Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds)));
            return new Verdict("ok", 0);
        }
        catch (Exception) { return new Verdict("ok", 0); }
    }

    /// <summary>The entry for the key; failing that, an entry with the same certificate that is paused or blocked (the PC was counted under another key before).</summary>
    static (string Key, BrutePcState Pc)? Find(BruteFile f, string key, string? certFp)
    {
        if (f.Pcs.TryGetValue(key, out var p)) return (key, p);
        if (IsFingerprint(certFp))
        {
            var fp = certFp!.ToLowerInvariant();
            foreach (var (k, x) in f.Pcs)
                if (x.CertFp == fp && (x.Blocked || x.AdminBlocked || x.PausedUntil is not null)) return (k, x);
        }
        return null;
    }

    /// <summary>
    /// For the link service, inside the handshake: true only when the PC with this certificate was blocked by the main administrator (AdminBlocked), or,
    /// when there is no certificate to go by, when the address is blocked and not known-good. The count alone never refuses a PC here.
    /// 2.4: <paramref name="enrolled"/> = the certificate is on the allow-list of the direct link; such a PC is never refused for a block of its address
    /// (an office whose public address was blocked after wrong passwords over plain Remote Desktop is not a reason to shut out the enrolled PCs there).
    /// Never throws.
    /// </summary>
    public static bool Refused(string? certFp, string? addr, bool enrolled = false)
    {
        try
        {
            var f = Current();
            var found = Find(f, KeyFor(null, certFp, addr), certFp);
            if (found is null) return false;
            var (k, p) = found.Value;
            if (p.AdminBlocked) return true;
            if (!f.Settings.On || !IsAddrKey(k)) return false;
            if (enrolled) return false;   // 2.4: an address block never reaches an enrolled PC
            return BlockedNow(f, k, p, DateTimeOffset.Now);
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// 2.4: notes that a genuine SI Remote PC is at this internet address right now — an enrolled certificate completed the handshake of the direct link, or a
    /// pre-check passed — so that the address counts as known-good (<see cref="KnownGood"/>) like an address with a successful sign-in in event 4624, which the
    /// direct link never produces (Windows sees 127.0.0.1). Writes <see cref="BruteFile.Successes"/> under the shared lock, from either process; at most once in
    /// 10 minutes per address. Addresses inside the network, loopback and anything that is not an IPv4 address are ignored (they are never blocked anyway).
    /// The monitor's next pass (<see cref="ReleaseKnownGood"/>) then lifts any pause, block and firewall block the address holds. Never throws.
    /// </summary>
    public static void NoteLinkSuccess(string? addr)
    {
        try
        {
            var a = Offenders.Address(addr);
            if (a is null) return;
            lock (Gate)
            {
                var nowUtc = DateTime.UtcNow;
                if (linkNoted.TryGetValue(a, out var last) && nowUtc - last < LinkNoteEvery) return;
                if (linkNoted.Count >= MaxSuccesses) linkNoted.Clear();
                linkNoted[a] = nowUtc;
            }
            var stamp = DateTimeOffset.Now.ToString("o");
            Transact(f =>
            {
                f.Successes[a] = stamp;
                return (true, true);
            }, false);
        }
        catch (Exception) { /* a missed note costs nothing but the next one in 10 minutes */ }
    }

    /// <summary>
    /// Counts one result of a sign-in check. <paramref name="failed"/> = a wrong password (or a locked account); ok = the password was right (the
    /// PC's count and its pause end); null = neither (disabled, must change, hours, PC rule: only noted). When the thresholds are reached: a PC is paused
    /// (never blocked: only the main administrator blocks a PC, <see cref="Block"/>); an address is paused, then blocked, and written to the firewall —
    /// unless it is known-good (signed in within 30 days, or on the allowed list), when the administrators only get an alert, once an hour.
    /// <paramref name="unknownUser"/> (2.4): the user name does not exist (event 4625, status 0xC0000064); noted for an internet address, so that
    /// <see cref="ApplyPermanent"/> can block it with no end. <paramref name="time"/>: when the attempt happened (the event's time; now when left out).
    /// </summary>
    public static void Record(string key, string user, bool? failed, string? name = null, string? certFp = null, string? addr = null, bool unknownUser = false, DateTimeOffset? time = null)
    {
        if (string.IsNullOrEmpty(key)) return;
        var shortUser = Offenders.Clean(Identity.ShortName(user ?? ""), 64);
        var isAddr = IsAddrKey(key);
        var allowFrom = isAddr ? AllowFrom() : null;   // read outside the file lock
        Transact(f =>
        {
            if (!f.Settings.On) return (false, false);
            var now = DateTimeOffset.Now;
            var stamp = now.ToString("o");
            if (!f.Pcs.TryGetValue(key, out var p))
            {
                p = new BrutePcState();
                f.Pcs[key] = p;
            }
            if (!string.IsNullOrEmpty(name)) p.Name = Offenders.Clean(name, 63);
            if (IsFingerprint(certFp)) p.CertFp = certFp!.ToLowerInvariant();
            if (!string.IsNullOrEmpty(addr)) p.Addr = Offenders.Clean(addr, 45);
            if (shortUser.Length > 0) p.LastUser = shortUser;
            p.LastAt = stamp;
            if (failed is null) return (true, true);
            if (failed == false)
            {
                // the right password: the count starts again and a pause (running or over) is forgotten
                p.Failures.Clear();
                p.Unknown.Clear();
                p.PausedUntil = null;
                p.LastPause = null;
                return (true, true);
            }
            p.Failures.Add(stamp);
            if (shortUser.Length > 0)
            {
                p.Tried ??= new List<string>();
                p.Tried.RemoveAll(x => string.Equals(x, shortUser, StringComparison.OrdinalIgnoreCase));
                p.Tried.Add(shortUser);
                if (p.Tried.Count > 10) p.Tried.RemoveRange(0, p.Tried.Count - 10);
            }
            if (unknownUser && PublicAddress(key) is not null)
            {
                var when = time is { } given && given <= now && now - given <= UnknownKeep ? given : now;
                p.Unknown.Add(new BruteUnknownTry { At = when.ToString("o"), Name = shortUser });
                if (p.Unknown.Count > MaxUnknown) p.Unknown.RemoveRange(0, p.Unknown.Count - MaxUnknown);
            }
            if (shortUser.Length > 0)
            {
                if (!f.Users.TryGetValue(shortUser, out var u))
                {
                    u = new BruteUserState();
                    f.Users[shortUser] = u;
                }
                u.Failures.Add(stamp);
                u.LastAt = stamp;
            }
            var s = f.Settings;
            if (isAddr && AddressOf(key).Length == 0) return (true, true);   // a tunnel PC without an id: counted, never paused (one shared key must not pause everyone)
            if (p.AdminBlocked) return (true, true);                           // already blocked by the administrator: nothing more to decide

            // 2.4: a known-good address (signed in within 30 days, or on the allowed list) is never paused, blocked or written to the firewall: an alert only
            if (isAddr && KnownGood(f, key, now, allowFrom))
            {
                var inWindow = p.Failures.Count(t => Parse(t, out var at) && now - at <= TimeSpan.FromMinutes(s.PauseWindowMin));
                if (inWindow >= s.PauseAfter && !(Parse(p.KnownAlertAt, out var lastAlert) && now - lastAlert < KnownAlertEvery))
                {
                    p.KnownAlertAt = stamp;
                    var why = ForeignAllow.Contains(AddressOf(key)) ? "this address is on the account's list of addresses allowed abroad"
                        : f.Exceptions.ContainsKey(AddressOf(key)) ? "this address is on your list of allowed addresses" : "this address is on the allowed list of the Remote Desktop port";
                    f.Notices.Add(new BruteNotice { At = stamp, Text = $"{Label(key, p)}: {inWindow} wrong passwords in {s.PauseWindowMin} minutes — {why}, so it was not blocked." });
                    Log.Write($"wrong passwords: {Label(key, p)}: {inWindow} wrong passwords in {s.PauseWindowMin} minutes, not blocked ({why})");
                }
                return (true, true);
            }

            // 4.9: nothing is paused or blocked for a time any more: an address is blocked for good by ApplyPermanent, a person by the Windows lockout policy
            return (true, true);
        }, false);
    }

    /// <summary>Notes a firewall block to be written by the monitor (one pending action per address; a longer one replaces a shorter one; 0 minutes = no end, the longest).</summary>
    static void QueueFirewall(BruteFile f, string addr, int minutes, string reason, string stamp)
    {
        static long Length(int m) => m <= 0 ? long.MaxValue : m;
        f.Firewall.RemoveAll(a => a.Addr == addr && Length(a.Minutes) <= Length(minutes));
        if (f.Firewall.Any(a => a.Addr == addr)) return;
        f.Firewall.Add(new BruteFirewallAction { Addr = addr, Minutes = minutes, Reason = reason, At = stamp });
    }

    // ───────── the firewall (monitor process only) ─────────

    /// <summary>
    /// Carries out the pending firewall actions through the same path the Security tab uses (BadIps → SecurityManager → the firewall rule of the
    /// Remote Desktop port, mirrored to the direct link). Runs in the monitor's loop only: the link service never writes firewall rules. Never throws.
    /// </summary>
    static void ApplyFirewall(MonitorContext ctx)
    {
        if (SecurityManager.Current is null) return;   // not ready yet: the actions wait in the file
        var allowFrom = AllowFrom();
        var due = Transact(f =>
        {
            if (f.Firewall.Count == 0) return (false, new List<BruteFirewallAction>());
            var now = DateTimeOffset.Now;
            var take = new List<BruteFirewallAction>();
            foreach (var a in f.Firewall)
            {
                // 2.4: an address that turned out to be known-good since the action was queued is not written to the firewall
                if (KnownGood(f, AddrPrefix + a.Addr, now, allowFrom)) { Log.Write($"wrong passwords: firewall block of {a.Addr} dropped: the address signed in lately or is on the allowed list"); continue; }
                take.Add(a);
            }
            f.Firewall.Clear();
            return (true, take);
        }, new List<BruteFirewallAction>());
        foreach (var a in due)
        {
            try
            {
                var permanent = a.Minutes <= 0;
                var (ok, message) = BadIps.Add(ctx, a.Addr, permanent ? null : a.Minutes, Me, a.Reason);
                var how = permanent ? "until you unblock it" : "for " + (a.Minutes >= 60 ? a.Minutes / 60 + " hours" : a.Minutes + " minutes");
                if (ok) ctx.Enforcer.Event(Me, "Wrong passwords", "Blocked", $"{a.Addr} is blocked (every port) {how} after wrong passwords.");
                else if (permanent)
                {
                    // 4.10 (12 Dec 2026): a refused block used to leave the address marked "blocked permanently" for good, so it was never tried again
                    var addr = a.Addr;
                    Transact(f =>
                    {
                        if (!f.Pcs.TryGetValue(AddrPrefix + addr, out var p)) return (false, false);
                        p.Permanent = false; p.Blocked = false;
                        p.RetryBlockAt = DateTimeOffset.Now.AddMinutes(10).ToString("o");
                        p.LastBlockError = Offenders.Clean(message, 160);
                        return (true, true);
                    }, false);
                }
                Log.Write($"wrong passwords: firewall block of {a.Addr} ({(permanent ? "no end" : a.Minutes + " min")}): {(ok ? "done" : message)}");
            }
            catch (Exception e) { Log.Write($"wrong passwords: firewall block of {a.Addr} failed ({e.GetType().Name})"); }
        }
    }

    // ───────── 2.4: permanent blocks of internet addresses (monitor process only) ─────────

    /// <summary>
    /// Looks at every internet address with recent wrong passwords and blocks, with no end, the ones that reached PermAfter wrong passwords inside
    /// PermWindowMin minutes, or UnknownNames different user names that do not exist / UnknownTries such attempts in 24 hours. Left alone: an address on the
    /// allowed list of the Remote Desktop port, and one that signed in successfully within 30 days (the normal pause and block still apply to those).
    /// The firewall action is queued like any other and carried out by <see cref="ApplyFirewall"/>. Never throws.
    /// </summary>
    static DateTime lastHeal = DateTime.MinValue;

    static void ApplyPermanent(MonitorContext ctx)
    {
        var allowFrom = AllowFrom();
        // 4.15 (TSTALLY, 13 Dec 2026: addresses with 1,000 wrong passwords stayed unblocked): an address marked "blocked permanently" here but no longer in
        // the list of blocked addresses (the list used to keep only the newest 3,000, dropping the oldest without telling this file) is blocked again.
        // Once a minute; an address unblocked by hand is an exception and never comes back this way.
        HashSet<string>? inList = null;
        if (DateTime.UtcNow - lastHeal >= TimeSpan.FromMinutes(1))
        {
            lastHeal = DateTime.UtcNow;
            try
            {
                var rows = BadIps.Rows();
                if (rows.Count < Firewall.MaxBlocked - 100) inList = new HashSet<string>(rows.Select(r => r.Addr), StringComparer.Ordinal);
            }
            catch (Exception) { inList = null; }
        }
        Transact(f =>
        {
            var s = f.Settings;
            if (!s.On || (s.PermAfter <= 0 && !s.UnknownOn && !s.ForeignBlock)) return (false, false);
            var now = DateTimeOffset.Now;
            var stamp = now.ToString("o");
            var changed = false;
            var healed = 0;
            foreach (var (key, p) in f.Pcs)
            {
                if (p.Permanent)
                {
                    if (inList is null || healed >= 50) continue;
                    var a = PublicAddress(key);
                    if (a is null || inList.Contains(a) || f.Firewall.Any(x => x.Addr == a) || KnownGood(f, key, now, allowFrom)) continue;
                    healed++;
                    Log.Write($"wrong passwords: {a} is marked blocked but is not in the list of blocked addresses: blocking it again");
                    QueueFirewall(f, a, 0, "Wrong passwords: blocked again (it had dropped out of the list of blocked addresses)", stamp);
                    changed = true;
                    continue;
                }
                if (Parse(p.RetryBlockAt, out var retry) && retry > now) continue;   // 4.10: the firewall refused it lately
                var addr = PublicAddress(key);
                if (addr is null) continue;
                if (KnownGood(f, key, now, allowFrom)) continue;   // 2.4: never blocked at all
                string? reason = null, text = null;
                // 2.9: outside India: blocked with no end at the first wrong password
                if (s.ForeignBlock && p.Failures.Count > 0 && HomeCountry.IsForeign(addr) == true)
                {
                    var tries = p.Failures.Count;
                    var names = DistinctNames(p.Unknown);
                    if (p.LastUser.Length > 0 && !names.Contains(p.LastUser, StringComparer.OrdinalIgnoreCase)) names.Insert(0, p.LastUser);
                    var shown = names.Count > MaxNamesShown ? string.Join(", ", names.Take(MaxNamesShown)) + ", …" : string.Join(", ", names);
                    text = $"blocked permanently: outside {HomeCountry.Name}, {tries} wrong {(tries == 1 ? "password" : "passwords")}" + (shown.Length > 0 ? $" (user names {shown})" : "");
                    reason = $"Wrong password from outside {HomeCountry.Name}: blocked permanently";
                }
                if (text is null && s.PermAfter > 0)
                {
                    var inPerm = p.Failures.Count(t => Parse(t, out var at) && now - at <= TimeSpan.FromMinutes(s.PermWindowMin));
                    if (inPerm >= s.PermAfter)
                    {
                        text = $"blocked permanently after {inPerm} wrong passwords" + (p.LastUser.Length > 0 ? $" (last user name {p.LastUser})" : "");
                        reason = $"Wrong passwords at the Remote Desktop port: {inPerm} in {Duration(s.PermWindowMin)}, blocked permanently";
                    }
                }
                if (text is null && s.UnknownOn && p.Unknown.Count > 0)
                {
                    var recent = p.Unknown.Where(t => Parse(t.At, out var at) && now - at <= UnknownKeep).ToList();
                    var names = DistinctNames(recent);
                    if (names.Count >= s.UnknownNames || recent.Count >= s.UnknownTries)
                    {
                        var shown = names.Count > MaxNamesShown ? string.Join(", ", names.Take(MaxNamesShown)) + ", …" : string.Join(", ", names);
                        text = $"blocked permanently after {recent.Count} {(recent.Count == 1 ? "attempt" : "attempts")} with user names that do not exist or are disabled" + (shown.Length > 0 ? $" ({shown})" : "");
                        reason = $"User names that do not exist or are disabled, at the Remote Desktop port: {recent.Count} {(recent.Count == 1 ? "attempt" : "attempts")}" + (shown.Length > 0 ? $" ({shown})" : "") + ", blocked permanently";
                    }
                }
                if (text is null) continue;
                p.Blocked = true;
                p.Permanent = true;
                p.BlockedUntil = null;
                p.BlockedAt = stamp;
                p.PausedUntil = null;
                f.Notices.Add(new BruteNotice { At = stamp, Text = $"{Label(key, p)} {text}." + Permanently });
                Log.Write($"wrong passwords: {Label(key, p)} {text}");
                QueueFirewall(f, addr, 0, reason!, stamp);
                changed = true;
            }
            return (changed, changed);
        }, false);
    }

    const int LanAlertAfter = 5;

    /// <summary>
    /// 4.10 (owner, 12 Dec 2026): an address inside the network is never blocked, but 5 or more failed sign-ins from one such address within 24 hours
    /// e-mail the admins at once (alert "lan-attempts", sent immediately by the service): it can be malware or ransomware on an office PC trying passwords,
    /// or an old password saved in a program or backup job. At most once a day per address. Monitor only; never throws.
    /// </summary>
    static void LanWatch(MonitorContext ctx)
    {
        try
        {
            LanBlock.Sync();
            var allowFrom = AllowFrom();
            // first pass, under the file lock: who reached 5 failed sign-ins in 24 hours (the firewall is written outside the lock)
            var hits = Transact(f =>
            {
                var list = new List<(string Addr, string Name, List<string> Names, int Count, bool AlertDue)>();
                if (!f.Settings.On) return (false, list);
                var now = DateTimeOffset.Now;
                foreach (var (key, p) in f.Pcs)
                {
                    if (!IsAddrKey(key)) continue;
                    var a = AddressOf(key);
                    if (a.Length == 0 || !Firewall.IsLan(a) || a is "127.0.0.1" or "::1") continue;
                    var n = p.Failures.Count(t => Parse(t, out var at) && now - at <= TimeSpan.FromHours(24));
                    if (n < LanAlertAfter) continue;
                    var due = !(Parse(p.LanAlertAt, out var last) && now - last < TimeSpan.FromHours(24));
                    var names = (p.Tried ?? new List<string>()).AsEnumerable().Reverse().ToList();
                    if (names.Count == 0 && p.LastUser.Length > 0) names.Add(p.LastUser);
                    list.Add((a, p.Name, names, n, due));
                }
                return (false, list);
            }, new List<(string Addr, string Name, List<string> Names, int Count, bool AlertDue)>());
            foreach (var h in hits)
            {
                var pc = h.Addr + (h.Name.Length > 0 ? " (" + h.Name + ")" : "");
                var tried = h.Names.Count > 0 ? $" (user names tried: {string.Join(", ", h.Names)})" : "";
                const string why = " This can be malware or ransomware on that PC trying passwords, or an old password saved in a program, mapped drive, service or backup job. Check that PC now.";
                string? text = null;
                var never = LanBlock.NeverBlock(h.Addr, allowFrom);
                if (never is null && !LanBlock.IsBlocked(h.Addr))
                {
                    var (ok, msg) = LanBlock.Add(h.Addr, h.Name, string.Join(", ", h.Names), h.Count);
                    text = ok
                        ? $"{pc}, a computer inside your office network, made {h.Count} failed sign-ins in the last 24 hours{tried}. It is now BLOCKED on this server for every connection (Remote Desktop, file sharing and everything else) until an admin unblocks it on the Security tab (Blocked office PCs → Unblock).{why}"
                        : $"{pc}, a computer inside your office network, made {h.Count} failed sign-ins in the last 24 hours{tried}. It could NOT be blocked: {msg}{why}";
                }
                else if (never is not null && h.AlertDue)
                    text = $"{pc}, inside your office network, made {h.Count} failed sign-ins in the last 24 hours{tried}. It was not blocked because {never}.{why}";
                if (text is null) continue;
                var addr = h.Addr;
                Transact(f => { if (f.Pcs.TryGetValue(AddrPrefix + addr, out var p)) p.LanAlertAt = DateTimeOffset.Now.ToString("o"); return (true, true); }, false);
                ctx.Alerts.Raise("lan-attempts", text, TimeSpan.FromHours(24));
                ctx.Enforcer.Event(Me, "Failed sign-ins", "Office PC", text);
                Log.Write("wrong passwords: " + text);
            }
        }
        catch (Exception e) { Log.Write($"wrong passwords: the check of addresses inside the network failed ({e.GetType().Name})"); }
    }

    /// <summary>4.10: forgets the failed sign-ins of an address (an office PC an admin unblocked), so only 5 new ones block it again.</summary>
    public static void ForgetAddress(string addr)
    {
        Transact(f =>
        {
            if (!f.Pcs.TryGetValue(AddrPrefix + addr, out var p)) return (false, false);
            p.Failures.Clear(); p.Unknown.Clear(); p.LanAlertAt = null;
            return (true, true);
        }, false);
    }

    /// <summary>The different user names that do not exist, the most recent first (case does not matter), at most 20.</summary>
    static List<string> DistinctNames(IEnumerable<BruteUnknownTry> tries)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (var t in tries.Reverse())
        {
            if (t.Name.Length == 0 || !seen.Add(t.Name)) continue;
            names.Add(t.Name);
            if (names.Count >= 20) break;
        }
        return names;
    }

    /// <summary>
    /// 2.4: lifts the pause, the block and the firewall block of every address that is known-good now (it signed in successfully within 30 days, or is
    /// on the allowed list) — for example a block written before this version, or before the 30-day look-back of the first run filled
    /// <see cref="BruteFile.Successes"/>, or an office address an enrolled PC connected from over the direct link since (<see cref="NoteLinkSuccess"/>, written
    /// by the link service: read fresh from the file here, so it takes effect in the monitor's very next pass). Runs right after the 4624 scan, before anything
    /// is decided in the same pass. Monitor only; never throws.
    /// </summary>
    static void ReleaseKnownGood(MonitorContext ctx)
    {
        var allowFrom = AllowFrom();
        var released = Transact(f =>
        {
            var now = DateTimeOffset.Now;
            var stamp = now.ToString("o");
            var list = new List<string>();
            foreach (var (key, p) in f.Pcs)
            {
                if (!IsAddrKey(key) || !KnownGood(f, key, now, allowFrom)) continue;
                var held = p.Blocked || p.Permanent || (Parse(p.PausedUntil, out var pu) && pu > now);
                var addr = AddressOf(key);
                var pending = f.Firewall.RemoveAll(a => a.Addr == addr) > 0;
                if (!held && !pending) continue;
                p.Blocked = false;
                p.Permanent = false;
                p.BlockedUntil = null;
                p.PausedUntil = null;
                if (held)
                {
                    f.Notices.Add(new BruteNotice { At = stamp, Text = $"{Label(key, p)}: this address signed in successfully recently or is on the allowed list, so its block after wrong passwords was lifted." });
                    Log.Write($"wrong passwords: {Label(key, p)} unblocked: known-good address");
                    if (PublicAddress(key) is { } pub) list.Add(pub);
                }
            }
            return (list.Count > 0, list);
        }, new List<string>());
        if (SecurityManager.Current is null) return;
        foreach (var addr in released)
        {
            try
            {
                var (ok, message) = BadIps.Remove(ctx, addr, Me);
                if (!ok) Log.Write($"wrong passwords: the firewall block of {addr} could not be lifted: {message}");
            }
            catch (Exception e) { Log.Write($"wrong passwords: the firewall block of {addr} could not be lifted ({e.GetType().Name})"); }
        }
    }

    static string Duration(int minutes) => minutes % 1440 == 0 ? (minutes / 1440 == 1 ? "a day" : minutes / 1440 + " days")
        : minutes % 60 == 0 ? (minutes / 60 == 1 ? "an hour" : minutes / 60 + " hours") : minutes + " minutes";

    /// <summary>
    /// One alert "exposed" a day: at least three different internet addresses tried wrong passwords at the Remote Desktop port within 10 minutes while the
    /// port is open to the internet. Monitor only.
    /// </summary>
    static void CheckExposure(MonitorContext ctx)
    {
        var f = Current();
        if (!f.Settings.On || ctx.PortState != "open") return;
        var now = DateTimeOffset.Now;
        if (Parse(f.ExposedAlertAt, out var last) && now - last < TimeSpan.FromHours(24)) return;
        var window = TimeSpan.FromMinutes(10);
        var n = f.Pcs.Count(x => PublicAddress(x.Key) is not null && x.Value.Failures.Any(t => Parse(t, out var at) && now - at <= window));
        if (n < 3) return;
        var stamp = now.ToString("o");
        Transact(x => { x.ExposedAlertAt = stamp; return (true, true); }, false);
        ctx.Alerts.Raise("exposed", $"{n} different addresses on the internet tried wrong passwords at the Remote Desktop port within 10 minutes. The port is open to the internet: close it on the Security tab, so that only SI Remote connections get through.", TimeSpan.FromHours(24));
        Log.Write($"wrong passwords: {n} internet addresses within 10 minutes while the Remote Desktop port is open (alert raised)");
    }

    // ───────── the Security tab and /api/live ─────────

    public static List<PcRow> Rows()
    {
        var rows = new List<PcRow>();
        try
        {
            var f = Current();
            var now = DateTimeOffset.Now;
            var allowFrom = AllowFrom();
            foreach (var (key, p) in f.Pcs)
            {
                string state;
                string? until = null;
                var known = KnownGood(f, key, now, allowFrom);
                var blocked = BlockedNow(f, key, p, now, allowFrom);
                if (blocked) { state = "blocked"; until = p.BlockedUntil; }
                else if (!known && Parse(p.PausedUntil, out var pu) && pu > now) { state = "paused"; until = p.PausedUntil; }
                else state = "ok";
                var failures = p.Failures.Count(t => Parse(t, out var at) && now - at <= TimeSpan.FromMinutes(f.Settings.BlockWindowMin));
                var names = DistinctNames(p.Unknown.Where(t => Parse(t.At, out var at) && now - at <= UnknownKeep)).Take(MaxNamesShown).ToList();
                if (state == "ok" && failures == 0 && names.Count == 0) continue;
                var name = p.Name;
                if (name.Length == 0 && IsHardwareId(key))
                {
                    try { name = PcIdentity.All().FirstOrDefault(r => string.Equals(r.Id, key, StringComparison.OrdinalIgnoreCase))?.Name ?? ""; }
                    catch (Exception) { name = ""; }
                }
                if (name.Length == 0 && IsAddrKey(key)) name = key.Substring(AddrPrefix.Length);
                rows.Add(new PcRow(key, name, p.CertFp.Length >= 8 ? p.CertFp.Substring(0, 8) : "", p.LastUser, failures, state, until, blocked && p.Permanent, names, known, p.AdminBlocked));
            }
            rows.Sort((a, b) =>
            {
                static int Rank(string s) => s == "blocked" ? 0 : s == "paused" ? 1 : 2;
                var r = Rank(a.State).CompareTo(Rank(b.State));
                return r != 0 ? r : b.Failures.CompareTo(a.Failures);
            });
        }
        catch (Exception e) { Log.Write($"wrong passwords: the list could not be read ({e.GetType().Name})"); }
        return rows;
    }

    public static JsonArray RowsJson()
    {
        var a = new JsonArray();
        foreach (var r in Rows())
        {
            a.Add(new JsonObject
            {
                ["id"] = r.Id,
                ["name"] = r.Name,
                ["certFp8"] = r.CertFp8,
                ["user"] = r.User,
                ["failures"] = r.Failures,
                ["state"] = r.State,
                ["until"] = r.Until,
                ["permanent"] = r.Permanent,
                ["names"] = new JsonArray(r.Names.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
                ["known"] = r.Known,                 // 2.4: an address that signed in lately or is on the allowed list: never blocked
                ["adminBlocked"] = r.AdminBlocked,   // 2.4: a PC blocked by the main administrator
            });
        }
        return a;
    }

    /// <summary>
    /// 2.4: blocks one PC (a hardware id or a certificate key, never an address) by an explicit action of the main administrator: the PC is refused at the
    /// handshake and the pre-check answers "blocked" until Unblock. Returns a sentence that says what is wrong, or null when it worked.
    /// </summary>
    public static string? Block(string? id, string who)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0 || key.Length > 80) return "Say which PC to block.";
        if (IsAddrKey(key)) return "Addresses are blocked on the list of blocked addresses, not here.";
        if (!IsHardwareId(key) && !(key.StartsWith("fp:", StringComparison.Ordinal) && IsFingerprint(key.Substring(3)))) return "That is not a PC on the list.";
        key = key.ToLowerInvariant();
        var done = Transact(f =>
        {
            if (!f.Pcs.TryGetValue(key, out var p))
            {
                p = new BrutePcState();
                if (key.StartsWith("fp:", StringComparison.Ordinal)) p.CertFp = key.Substring(3);
                f.Pcs[key] = p;
            }
            var stamp = DateTimeOffset.Now.ToString("o");
            p.AdminBlocked = true;
            p.Blocked = true;
            p.Permanent = false;
            p.BlockedUntil = null;
            p.BlockedAt = stamp;
            p.PausedUntil = null;
            if (p.LastAt.Length == 0) p.LastAt = stamp;
            return (true, true);
        }, false);
        if (!done) return "The PC could not be blocked. Try again.";
        Log.Write($"wrong passwords: {key} blocked by {who}");
        return null;
    }

    /// <summary>
    /// Unblocks (and un-pauses) one PC by the id the list shows; an administrator's block (AdminBlocked) goes too. False when there is no such PC. With
    /// <paramref name="ctx"/> (the monitor), the firewall block of an internet address goes too; a pending firewall action for it is dropped either way.
    /// </summary>
    public static bool Unblock(string? id, string who, MonitorContext? ctx = null)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0 || key.Length > 80) return false;
        var addr = PublicAddress(key);
        var done = Transact(f =>
        {
            if (addr is not null) f.Firewall.RemoveAll(a => a.Addr == addr);
            if (!f.Pcs.TryGetValue(key, out var p)) return (addr is not null, false);
            p.Blocked = false;
            p.AdminBlocked = false;
            p.Permanent = false;
            p.BlockedUntil = null;
            p.PausedUntil = null;
            p.LastPause = null;
            p.Failures.Clear();
            p.Unknown.Clear();
            return (true, true);
        }, false);
        if (done) Log.Write($"wrong passwords: {key} unblocked by {who}");
        if (addr is not null && who != Me) AddException(addr, who);   // 2.9: unblocked by hand: never blocked automatically again
        if (done && addr is not null && ctx is not null)
        {
            try
            {
                var (ok, message) = BadIps.Remove(ctx, addr, who);
                if (!ok) Log.Write($"wrong passwords: the firewall block of {addr} could not be lifted: {message}");
            }
            catch (Exception e) { Log.Write($"wrong passwords: the firewall block of {addr} could not be lifted ({e.GetType().Name})"); }
        }
        return done;
    }

    /// <summary>{ paused, blocked } for /api/live.</summary>
    public static (int Paused, int Blocked) Counts()
    {
        try
        {
            var f = Current();
            var now = DateTimeOffset.Now;
            var allowFrom = AllowFrom();
            int blocked = 0, paused = 0;
            foreach (var (key, p) in f.Pcs)
            {
                if (BlockedNow(f, key, p, now, allowFrom)) blocked++;
                else if (!KnownGood(f, key, now, allowFrom) && Parse(p.PausedUntil, out var pu) && pu > now) paused++;
            }
            return (paused, blocked);
        }
        catch (Exception) { return (0, 0); }
    }

    public static JsonObject LiveInfo()
    {
        var (paused, blocked) = Counts();
        return new JsonObject { ["paused"] = paused, ["blocked"] = blocked };
    }

    // ───────── the monitor's side ─────────

    /// <summary>Starts the monitor's loop: alerts for pauses and blocks, Security event 4625, the Windows lockout policy, trimming. Returns at once.</summary>
    public static void StartMonitor(MonitorContext ctx, CancellationToken stop)
    {
        _ = Task.Run(() => MonitorLoop(ctx, stop));
    }

    // 4.13 (owner, 13 Dec 2026: "blocked IPs implemented in the firewall as soon as detected"): the Security log (4624/4625) and the Remote Desktop log
    // (RdpCoreTS 131/140) are watched; each new event wakes a fast pass (sign-ins judged, firewall written) within about a second. Fast passes run at most
    // once a second, so a flood cannot make the server rewrite its rules hundreds of times a minute. The full pass still runs every 30 seconds.
    static readonly SemaphoreSlim eventWake = new(0, 1);
    static readonly List<EventLogWatcher> watchers = new();

    static void WatchLogs()
    {
        void Watch(string log, string query)
        {
            try
            {
                var w = new EventLogWatcher(new EventLogQuery(log, PathType.LogName, query));
                w.EventRecordWritten += (_, e) => { try { e.EventRecord?.Dispose(); } catch { } WakeFast(); };
                w.Enabled = true;
                watchers.Add(w);
            }
            catch (Exception e) { Log.Write($"wrong passwords: cannot watch {log} ({e.GetType().Name}); the 30-second pass still runs"); }
        }
        Watch("Security", "*[System[(EventID=4624 or EventID=4625)]]");
        Watch(FloodTrace.LogName, "*[System[(EventID=131 or EventID=140)]]");
    }

    /// <summary>4.13: something to judge now (a sign-in event, a block to write).</summary>
    public static void WakeFast()
    {
        try { if (eventWake.CurrentCount == 0) eventWake.Release(); } catch (SemaphoreFullException) { }
    }

    static void FastPass(MonitorContext ctx)
    {
        ScanSuccessfulSignIns();
        ReleaseKnownGood(ctx);
        ForeignGuard.Check(ctx);
        ScanFailedSignIns();
        FloodTrace.Tick(ctx);
        ApplyPermanent(ctx);
        ApplyFirewall(ctx);
    }

    static async Task MonitorLoop(MonitorContext ctx, CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(25), stop); } catch (OperationCanceledException) { return; }
        WatchLogs();
        var lastLockout = DateTime.MinValue;
        var nextFull = DateTime.UtcNow;
        while (!stop.IsCancellationRequested)
        {
            if (DateTime.UtcNow < nextFull)
            {
                // between full passes: a fast pass per burst of events, at most once a second
                try
                {
                    var wait = nextFull - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero && await eventWake.WaitAsync(wait, stop))
                    {
                        await Task.Delay(1000, stop);   // gathers the burst
                        try { FastPass(ctx); } catch (Exception e) { Log.Write($"wrong passwords (fast): {e.GetType().Name}: {e.Message}"); }
                        continue;
                    }
                }
                catch (OperationCanceledException) { break; }
            }
            nextFull = DateTime.UtcNow.AddSeconds(30);
            try
            {
                // 2.4: first who signed in from the internet lately (the first pass looks 30 days back), so that every decision in this pass knows the
                // known-good addresses; then any block such an address still holds is lifted; only then are wrong passwords counted and judged
                ScanSuccessfulSignIns();
                ReleaseKnownGood(ctx);
                ForeignGuard.Check(ctx);   // 4.10: a successful sign-in from outside India (not on the account's list): blocked, signed out, e-mailed at once
                ScanFailedSignIns();
                FloodTrace.Tick(ctx);      // 4.10: failures without an address are traced in the Remote Desktop logs and counted; floods e-mailed with the action
                ApplyPermanent(ctx);       // 2.4: internet addresses blocked with no end
                SharedBlocks.Sync();       // 4.13: the "blocked on other servers" rule (cheap when unchanged)
                FirewallOn.Tick(ctx);      // 4.13: the 10-minute safety net after Windows Firewall was turned on
                LanWatch(ctx);             // 4.10: 5 failed sign-ins from one address inside the network: blocked (all ports) and an e-mail at once
                foreach (var n in DrainNotices()) ctx.Alerts.Raise("brute", n.Text, TimeSpan.FromMinutes(1));   // 2.9: these go into the daily e-mail (AlertQueue → DigestAdd)
                _ = HomeCountry.EnsureAsync(stop);   // 2.9: the list of India's addresses (once a week)
                DigestTick(ctx);                      // 2.9: one e-mail a day about sign-in attempts
                ApplyFirewall(ctx);    // the firewall is written here, in the monitor, and nowhere else
                ApplyIndiaOnly(ctx);   // 4.9
                BadIps.MakePermanent(ctx);   // 4.9: a timed block SI Remote made (before this version) stays until an admin unblocks it
                UserGuard.Check(ctx);        // 4.9: Windows users made outside SI Remote are disabled
                UserGuard.CheckAdmins(ctx);  // 4.10: members added to Administrators outside SI Remote are taken out again
                CheckExposure(ctx);
                if ((DateTime.UtcNow - lastLockout).TotalMinutes >= 10)
                {
                    lastLockout = DateTime.UtcNow;
                    SyncLockout();
                }
            }
            catch (Exception e) { Log.Write($"wrong passwords: {e.GetType().Name}: {e.Message}"); }
        }
        foreach (var w in watchers) try { w.Enabled = false; w.Dispose(); } catch { }
    }

    // ───────── 4.9: India only ─────────

    /// <summary>4.9: true while addresses outside India are kept away (the switch on the Wrong passwords card; on by default). Both processes.</summary>
    public static bool IndiaOnly { get { var s = Current().Settings; return s.On && s.ForeignBlock; } }

    /// <summary>
    /// An address outside India that may still connect. 4.10: only the account's common list (ForeignAllow); until the service has sent that list once,
    /// the 4.9 rule (this server's allowed addresses or the port's allowed list). Both processes.
    /// </summary>
    public static bool ForeignAllowed(string addr)
    {
        if (ForeignAllow.Contains(addr)) return true;
        if (ForeignAllow.Known) return false;
        return Current().Exceptions.ContainsKey(addr) || Offenders.IsAllowed(addr, AllowFrom());
    }

    static string lastIndiaMessage = "";

    /// <summary>4.9: keeps the firewall rule that shuts every address outside India (except the allowed ones) out of the Remote Desktop port. Monitor only.</summary>
    static void ApplyIndiaOnly(MonitorContext ctx)
    {
        List<(uint Start, uint End)>? allowed = null;   // null = no rule (switched off, or India's list is not there yet: never shut India out by mistake)
        if (IndiaOnly && HomeCountry.Ready)
        {
            allowed = HomeCountry.Ranges();
            allowed.AddRange(ForeignAllow.Ranges());   // 4.10: the account's common list (the servers' own addresses included)
            if (!ForeignAllow.Known)                   // 4.10: per-server entries let foreign addresses through only until the service sends the common list
                foreach (var a in Current().Exceptions.Keys)
                    if (Firewall.ParseV4(a) is { } r) allowed.Add(r);
        }
        var (_, message) = Firewall.ApplyForeign(allowed, ctx.Enforcer.Snapshot().Port, !ForeignAllow.Known);
        if (message != lastIndiaMessage) { lastIndiaMessage = message; Log.Write("india only: " + message); }
    }

    // ───────── 2.9: exceptions and the daily e-mail ─────────

    /// <summary>An address unblocked by hand: it is never blocked automatically again (no pause, no block, no shared block) until the exception is removed.</summary>
    public static void AddException(string addr, string who)
    {
        var a = Offenders.Address(addr);
        if (a is null) return;
        Transact(f => { f.Exceptions[a] = DateTimeOffset.Now.ToString("o") + "|" + Offenders.Clean(who, 80); return (true, true); }, false);
        Log.Write($"wrong passwords: {a} is an exception now ({who})");
    }

    public static bool RemoveException(string? addr, string who)
    {
        var a = Offenders.Address(addr ?? "") ?? (addr ?? "").Trim();
        var done = Transact(f => { var r = f.Exceptions.Remove(a); return (r, r); }, false);
        if (done) Log.Write($"wrong passwords: exception for {a} removed by {who}");
        return done;
    }

    /// <summary>
    /// 4.13: whether the wrong passwords from an internet address look like an attack rather than a real user mistyping: 3 or more different user names,
    /// or 20 or more wrong passwords within an hour (a flood). Used to share a "wrong passwords" block with the other servers in "attackers only" mode.
    /// </summary>
    public static bool LooksLikeAttack(string addr)
    {
        try
        {
            var f = Current();
            if (!f.Pcs.TryGetValue(AddrPrefix + addr, out var p)) return false;
            if (p.Tried.Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 3) return true;
            var now = DateTimeOffset.Now;
            return p.Failures.Count(t => Parse(t, out var at) && now - at <= TimeSpan.FromHours(1)) >= 20;
        }
        catch (Exception) { return false; }
    }

    public static bool IsException(string addr) { var a = Offenders.Address(addr) ?? addr; return Current().Exceptions.ContainsKey(a); }

    public static JsonArray ExceptionsJson()
    {
        var arr = new JsonArray();
        foreach (var (addr, v) in Current().Exceptions.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var bar = v.IndexOf('|');
            arr.Add(new JsonObject { ["addr"] = addr, ["at"] = bar < 0 ? v : v[..bar], ["by"] = bar < 0 ? "" : v[(bar + 1)..] });
        }
        return arr;
    }

    /// <summary>Keeps an alert about sign-in attempts for the daily e-mail instead of sending it now (AlertQueue calls this for brute, failed-signins, exposed, direct-attack).</summary>
    public static void DigestAdd(string kind, string text)
    {
        Transact(f => { f.Digest.Add(new BruteDigestItem { At = DateTimeOffset.Now.ToString("o"), Kind = kind, Text = text }); return (true, true); }, false);
    }

    /// <summary>Once a day, from 9 in the morning (this server's clock): one e-mail with everything since the last one. Nothing is sent when nothing happened.</summary>
    static void DigestTick(MonitorContext ctx)
    {
        var now = DateTimeOffset.Now;
        if (now.Hour < 9) return;
        var take = Transact(f =>
        {
            if (Parse(f.DigestSentAt, out var last) && last.LocalDateTime.Date == now.LocalDateTime.Date) return (false, new List<BruteDigestItem>());
            if (f.Digest.Count == 0) return (false, new List<BruteDigestItem>());
            var items = new List<BruteDigestItem>(f.Digest);
            f.Digest.Clear();
            f.DigestSentAt = now.ToString("o");
            return (true, items);
        }, new List<BruteDigestItem>());
        if (take.Count == 0) return;
        var perm = take.Count(i => i.Text.Contains("blocked permanently", StringComparison.OrdinalIgnoreCase));
        var foreign = take.Count(i => i.Text.Contains("outside " + HomeCountry.Name, StringComparison.OrdinalIgnoreCase));
        var lines = take.GroupBy(i => i.Text).Select(g => (g.Count() > 1 ? g.Count() + " × " : "") + g.Key + "  (" + (Parse(g.Last().At, out var at) ? at.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture) : "") + ")")
            .Reverse().Take(60).ToList();
        var summary = $"Sign-in attempts since the last e-mail: {take.Count} {(take.Count == 1 ? "event" : "events")}, {perm} {(perm == 1 ? "address" : "addresses")} blocked permanently ({foreign} outside {HomeCountry.Name}).";
        ctx.Alerts.Raise("signin-digest", summary, TimeSpan.Zero, lines);
        Log.Write($"wrong passwords: daily e-mail with {take.Count} events");
    }

    static List<BruteNotice> DrainNotices()
    {
        return Transact(f =>
        {
            if (f.Notices.Count == 0) return (false, new List<BruteNotice>());
            var take = new List<BruteNotice>(f.Notices);
            f.Notices.Clear();
            return (true, take);
        }, new List<BruteNotice>());
    }

    /// <summary>
    /// Security event 4625 (a failed sign-in Windows saw itself, for example a wrong password typed into Remote Desktop). From 127.0.0.1 with a port the
    /// link service handed to Remote Desktop → that PC; from another address → that address; with no address ("-": a check made by a program on this
    /// server, such as the pre-check itself) → not counted again.
    /// </summary>
    static void ScanFailedSignIns()
    {
        if (!Current().Settings.On) return;
        var nowUtc = DateTime.UtcNow;
        string filter;
        if (lastRecord >= 0) filter = $"*[System[(EventID=4625) and (EventRecordID > {lastRecord})]]";
        else
        {
            var from = (lastScanUtc == DateTime.MinValue ? nowUtc.AddMinutes(-2) : lastScanUtc).ToString("yyyy-MM-dd'T'HH:mm:ss'.000Z'", CultureInfo.InvariantCulture);
            filter = $"*[System[(EventID=4625) and TimeCreated[@SystemTime>='{from}']]]";
        }
        lastScanUtc = nowUtc;
        List<DirectStore.ConnRecord>? conns = null;
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("Security", PathType.LogName, filter));
            var n = 0;
            for (var r = reader.ReadEvent(); r is not null && n < 2000; r = reader.ReadEvent(), n++)
            {
                using (r)
                {
                    if (r.RecordId is long id && id > lastRecord) lastRecord = id;
                    try
                    {
                        var data = Fields(r);
                        data.TryGetValue("TargetUserName", out var user);
                        user = (user ?? "").Trim();
                        if (user.Length == 0 || user == "-" || user.EndsWith("$", StringComparison.Ordinal)) continue;
                        data.TryGetValue("IpAddress", out var ip);
                        ip = (ip ?? "").Trim();
                        data.TryGetValue("WorkstationName", out var station);
                        var when = r.TimeCreated ?? DateTime.Now;
                        data.TryGetValue("SubStatus", out var sub);
                        data.TryGetValue("Status", out var status);
                        if (ip.Length == 0 || ip == "-")
                        {
                            // 4.10: no address (NLA floods): FloodTrace looks for it in the Remote Desktop logs and counts it for that address
                            data.TryGetValue("ProcessName", out var process);
                            data.TryGetValue("LogonType", out var ltype);
                            data.TryGetValue("AuthenticationPackageName", out var pkg);
                            if (IsWrongPassword(sub) || IsWrongPassword(status) || IsUnknownUser(sub) || IsUnknownUser(status))
                                FloodTrace.NoteNoIp(when, user, IsUnknownUser(sub) || IsUnknownUser(status), process, ltype, pkg, station);
                            continue;
                        }
                        if (ip != "127.0.0.1" && ip != "::1")
                        {
                            data.TryGetValue("LogonType", out var lt);
                            data.TryGetValue("ProcessName", out var pn);
                            FloodTrace.NoteWithIp(when, ip, lt, pn, station);   // 4.12: how the failures arrive, for the flood e-mail
                        }
                        if (ip == "127.0.0.1" || ip == "::1")
                        {
                            // 2.4: like the pre-check, only a wrong password, a wrong name or a locked account counts against a PC (not a disabled or
                            // expired account, hours, a workstation rule or a logon type Windows refused: those are not guesses)
                            if (!IsWrongPassword(sub) && !IsWrongPassword(status)) continue;
                            data.TryGetValue("IpPort", out var portText);
                            if (!int.TryParse((portText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port)) continue;
                            conns ??= DirectStore.LoadConns();
                            var fp = CertFor(conns, port, when);
                            if (fp.Length == 0) continue;   // the tunnel, or a connection the link service did not carry: the pre-check counts it
                            Record(KeyFor(null, fp, ""), user, true, PcIdentity.Lookup(fp)?.Name ?? station, fp, "");
                        }
                        else
                        {
                            // 2.4: 0xC0000064 = the user name does not exist (in SubStatus, or in Status when there is no SubStatus)
                            var unknown = IsUnknownUser(sub) || IsUnknownUser(status);
                            Record(KeyFor(null, null, ip), user, true, station, null, ip, unknown, new DateTimeOffset(when));
                        }
                    }
                    catch (Exception) { /* one odd event is not a reason to stop */ }
                }
            }
        }
        catch (Exception e)
        {
            if (!scanNoted)
            {
                scanNoted = true;
                Log.Write("wrong passwords: the sign-in log could not be read, so only the pre-check counts (" + e.GetType().Name + ")");
            }
        }
    }

    /// <summary>True for the NTSTATUS "no such user" (0xC0000064) as the event writes it (hex text, any case, with or without leading zeros).</summary>
    static bool IsUnknownUser(string? status) => Ntstatus(status) is var n && (n == UnknownStatus.Substring(2) || n == "c0000072");   // 4.9: a disabled account (0xC0000072) counts like one that does not exist

    /// <summary>
    /// 2.4: true when the status of event 4625 means a guess: a wrong password (0xC000006A), a user name that does not exist (0xC0000064), the general
    /// "user name or password is wrong" (0xC000006D), or a locked account (0xC0000234) — the same results the pre-check counts.
    /// </summary>
    static bool IsWrongPassword(string? status) => Ntstatus(status) is "c000006a" or "c0000064" or "c000006d" or "c0000234";

    /// <summary>The hex digits of an NTSTATUS as the event writes it, lower case, leading zeros dropped; "" when it is not one.</summary>
    static string Ntstatus(string? status)
    {
        var t = (status ?? "").Trim().ToLowerInvariant();
        if (!t.StartsWith("0x", StringComparison.Ordinal)) return "";
        return t.Substring(2).TrimStart('0');
    }

    /// <summary>
    /// 2.4: Security event 4624 (a successful sign-in) by Remote Desktop or network logon from an internet address: the address and the time go into the
    /// file, so that such an address is never blocked permanently for 30 days (a person who signs in from there mistyping a password is not an attacker).
    /// The first pass looks 30 days back (the newest 5000 such events); after that only new records are read.
    /// </summary>
    static void ScanSuccessfulSignIns()
    {
        if (!Current().Settings.On) return;
        string filter;
        var first = lastSuccessRecord < 0;
        const string Remote = "EventData[(Data[@Name='LogonType']='10' or Data[@Name='LogonType']='3') and Data[@Name='IpAddress']!='127.0.0.1' and Data[@Name='IpAddress']!='::1' and Data[@Name='IpAddress']!='-']";
        if (!first) filter = $"*[System[(EventID=4624) and (EventRecordID > {lastSuccessRecord})] and {Remote}]";
        else
        {
            var from = DateTime.UtcNow.Subtract(SuccessKeep).ToString("yyyy-MM-dd'T'HH:mm:ss'.000Z'", CultureInfo.InvariantCulture);
            filter = $"*[System[(EventID=4624) and TimeCreated[@SystemTime>='{from}']] and {Remote}]";
        }
        var found = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var newest = lastSuccessRecord;
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("Security", PathType.LogName, filter) { ReverseDirection = first });
            var n = 0;
            for (var r = reader.ReadEvent(); r is not null && n < 5000; r = reader.ReadEvent(), n++)
            {
                using (r)
                {
                    if (r.RecordId is long id && id > newest) newest = id;
                    try
                    {
                        var data = Fields(r);
                        data.TryGetValue("IpAddress", out var ip);
                        var addr = Offenders.Address(ip);
                        if (addr is null) continue;   // inside the network, or this server: never blocked anyway
                        var when = new DateTimeOffset(r.TimeCreated ?? DateTime.Now);
                        if (!found.TryGetValue(addr, out var cur) || when > cur) found[addr] = when;
                    }
                    catch (Exception) { /* one odd event is not a reason to stop */ }
                }
            }
            lastSuccessRecord = newest;   // stays -1 while nothing was found: the (empty) 30-day question is asked again next time
        }
        catch (Exception e)
        {
            if (!successNoted)
            {
                successNoted = true;
                Log.Write("wrong passwords: successful sign-ins could not be read, so no address is spared the permanent block for signing in (" + e.GetType().Name + ")");
            }
            return;
        }
        if (found.Count == 0) return;
        Transact(f =>
        {
            var changed = false;
            foreach (var (addr, when) in found)
            {
                var stamp = when.ToString("o");
                if (f.Successes.TryGetValue(addr, out var old) && Parse(old, out var at) && at >= when) continue;
                f.Successes[addr] = stamp;
                changed = true;
            }
            return (changed, changed);
        }, false);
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

    static string CertFor(List<DirectStore.ConnRecord> conns, int port, DateTime when)
    {
        var cert = "";
        var best = DateTime.MinValue;
        foreach (var c in conns)
        {
            if (c.Port != port || !DateTimeOffset.TryParse(c.At, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            var local = at.LocalDateTime;
            if (local > when.AddSeconds(10) || (when - local).TotalMinutes > 15) continue;
            if (local > best) { best = local; cert = c.CertFp; }
        }
        return cert.Length == 64 ? cert : "";
    }

    // ───────── the Windows lockout policy (tracked and put back) ─────────

    /// <summary>Writes the lockout policy while the protection is on with "lock the account", and puts the old one back otherwise. Monitor only; never throws.</summary>
    public static void SyncLockout()
    {
        try
        {
            var f = Current();
            var want = f.Settings.On && f.Settings.LockAccount;
            if (want)
            {
                // 4.9: locked until an administrator unlocks the account (Windows users page → Unlock); TIMEQ_FOREVER also lifts the window ≤ duration limit
                var threshold = (uint)f.Settings.BlockAfter;
                const uint duration = 0xFFFFFFFFu;
                var window = (uint)f.Settings.BlockWindowMin * 60u;
                var rc = PasswordPolicy.ReadLockout(out var curDuration, out var curWindow, out var curThreshold);
                if (rc != 0) { Log.Write($"wrong passwords: the Windows lockout policy could not be read ({rc})"); return; }
                var l = f.Lockout;
                if (l is { Applied: true } && l.Threshold == threshold && l.Duration == duration && l.Window == window &&
                    curThreshold == threshold && curDuration == duration && curWindow == window) return;
                var remembered = l is { Applied: true } ? l : new BruteLockout { OldThreshold = curThreshold, OldDuration = curDuration, OldWindow = curWindow };
                var set = PasswordPolicy.WriteLockout(duration, window, threshold);
                if (set != 0) { Log.Write($"wrong passwords: the Windows lockout policy could not be written ({set})"); return; }
                remembered.Applied = true;
                remembered.Threshold = threshold;
                remembered.Duration = duration;
                remembered.Window = window;
                Transact(x => { x.Lockout = remembered; return (true, true); }, false);
                Log.Write($"wrong passwords: Windows locks an account after {threshold} wrong passwords within {window / 60} minutes, until an administrator unlocks it (the earlier policy is remembered)");
            }
            else RevertLockout();
        }
        catch (Exception e) { Log.Write($"wrong passwords: lockout policy: {e.GetType().Name}: {e.Message}"); }
    }

    /// <summary>Puts the lockout policy back as it was, when SI Remote wrote it and nobody changed it since. Never throws.</summary>
    public static void RevertLockout()
    {
        try
        {
            var f = Current();
            var l = f.Lockout;
            if (l is not { Applied: true }) return;
            var rc = PasswordPolicy.ReadLockout(out var curDuration, out var curWindow, out var curThreshold);
            var untouched = rc == 0 && curThreshold == l.Threshold && curDuration == l.Duration && curWindow == l.Window;
            if (untouched)
            {
                var set = PasswordPolicy.WriteLockout(l.OldDuration, l.OldWindow, l.OldThreshold);
                if (set != 0) { Log.Write($"wrong passwords: the Windows lockout policy could not be put back ({set})"); return; }
                Log.Write("wrong passwords: the Windows lockout policy was put back as it was");
            }
            else Log.Write("wrong passwords: the Windows lockout policy was changed by somebody else since; it is left as it is");
            Transact(x => { x.Lockout = null; return (true, true); }, false);
        }
        catch (Exception e) { Log.Write($"wrong passwords: lockout policy: {e.GetType().Name}: {e.Message}"); }
    }

    /// <summary>Uninstall: the lockout policy goes back; the file itself goes with the harden folder.</summary>
    public static void RemoveAll()
    {
        RevertLockout();
        HardenStore.DeleteFile(FileName);
    }
}
