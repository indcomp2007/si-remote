using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.ServiceProcess;
using System.Text.Json;

namespace SIRemote.Monitor;

/// <summary>What SecurityManager keeps in security-state.json, so that a restart of the monitor changes nothing.</summary>
internal sealed class SecuritySaved
{
    public DateTime? PendingUntil { get; set; }                                     // a tested closing waits for "Keep it closed" until then
    public string PendingBy { get; set; } = "";
    public SecurityEmergency? Emergency { get; set; }
    public Dictionary<string, SecurityMark> Manual { get; set; } = new();           // blocked by hand: when and by whom (the list itself is Policy.Security.Blocked)
    public Dictionary<string, SecurityMark> Auto { get; set; } = new();             // blocked automatically, until Until
    public Dictionary<string, DateTime> Exempt { get; set; } = new();               // unblocked by hand: not blocked automatically again before then
    public Dictionary<string, SecurityOffender> OffenderTimes { get; set; } = new(); // repeat offenders: first and last failure, how many
    public DateTime? LinkDownSince { get; set; }
    public DateTime? LinkUpSince { get; set; }
    public DateTime? LinkCheckedAt { get; set; }
    public bool LinkDownAlerted { get; set; }
    public DateTime? RuleCheckedAt { get; set; }
    public bool RuleInEffect { get; set; } = true;
    public List<string> DirectAlerted { get; set; } = new();                        // sessions already reported as signed in without SI Remote ("id|logon ticks")
    public DateTime? FailedAlertAt { get; set; }
}

internal sealed class SecurityEmergency
{
    public string Address { get; set; } = "";   // a public IPv4 address, or "any"
    public DateTime Since { get; set; }
    public DateTime Until { get; set; }
    public bool Notify { get; set; }
    public string By { get; set; } = "";
}

internal sealed class SecurityMark
{
    public DateTime At { get; set; }
    public DateTime? Until { get; set; }
    public string By { get; set; } = "";
    public int N { get; set; }
}

internal sealed class SecurityOffender
{
    public DateTime First { get; set; }
    public DateTime Last { get; set; }
    public int N { get; set; }
}

/// <summary>One session signed in without SI Remote (straight to the Remote Desktop port).</summary>
internal sealed record SecurityDirect(string User, string Pc, string Address, DateTime? Since, int SessionId, string Key);

/// <summary>
/// The Security tab's state machine (CONTRACT-1.6-api.md §2.8 and §3.4): closing the Remote Desktop port with a test and 5 minutes to confirm,
/// emergency access, the link watchdog, the 10-minute check of the port rule, repeat offenders and blocked addresses, and sign-ins without SI Remote.
/// Policy.Port stays the source of truth (changed only through Enforcer.Mutate). What lasts only a while (a closing to confirm, emergency access,
/// automatic blocks) lives in security-state.json and reaches the firewall through <see cref="Firewall.Effective"/> and the blocked-addresses rule.
/// Locking: one lock (gate) for this object's state. It is never held while calling the firewall, the rules, the alert queue, the sign-in store,
/// the network or a service; the firewall takes it briefly through EffectiveFor while it holds its own lock.
/// </summary>
internal sealed class SecurityManager
{
    const int PendingMinutes = 5, LinkAlertMinutes = 5, WatchdogMinutes = 10, RuleCheckMinutes = 10, MaxManual = Firewall.MaxBlocked, MaxShown = 100;   // 4.9: MaxManual was 200
    const string Me = "SI Remote";
    const string Skip = "\u0001";   // returned by a rules change that turned out not to be needed
    // X.224 Connection Request with an RDP negotiation request (TLS and CredSSP), as a Remote Desktop client sends it first
    static readonly byte[] X224Request = { 0x03, 0x00, 0x00, 0x13, 0x0E, 0xE0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x08, 0x00, 0x03, 0x00, 0x00, 0x00 };
    static readonly JsonSerializerOptions FileJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    static readonly HttpClient Probe = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };

    readonly MonitorContext ctx;
    readonly object gate = new();
    readonly string path = Path.Combine(ServerConfig.DataDir, "security-state.json");
    SecuritySaved state;                              // gate
    OffenderScan scan = new();                        // gate: the last look at the sign-in history
    List<SecurityDirect> direct = new();              // gate
    bool dirty;                                       // gate: figures changed that are not saved yet
    DateTime savedAt = DateTime.MinValue;             // gate
    int closing, restarting;                          // 1 while a closing or a restart of the link runs (Interlocked)

    // used by the background loop only
    DateTime lastSample = DateTime.MinValue;
    int linkMisses;
    DateTime firstMiss;
    bool? linkWasUp;
    readonly Dictionary<string, DateTime> warned = new();

    /// <summary>2.1: the manager of this monitor, for the bad-address list of HardenApi (which reuses Block and Unblock). Null until the monitor has started.</summary>
    internal static volatile SecurityManager? Current;

    /// <summary>2.1: one blocked address as the list shows it: by hand (Until null) or automatic (Until = when the block ends).</summary>
    internal sealed record BlockedEntry(string Addr, string By, DateTime? Since, DateTime? Until, bool Auto);

    public SecurityManager(MonitorContext ctx)
    {
        this.ctx = ctx;
        Current = this;
        state = Load();
        lock (gate)
        {
            if (!File.Exists(path)) SaveLocked();   // made by the monitor itself, so nobody else owns the file
        }
        Firewall.ForgetRemovalNote();
        Firewall.Effective = EffectiveFor;
    }

    // ───────── saved state ─────────

    SecuritySaved Load()
    {
        try
        {
            if (File.Exists(path))
            {
                var s = JsonSerializer.Deserialize<SecuritySaved>(File.ReadAllText(path), FileJson);
                if (s is not null) return Tidy(s, DateTime.Now);
            }
        }
        catch (Exception e)
        {
            Log.Write($"could not read {path}: {e.Message}");
            try { File.Copy(path, path + ".bad", true); } catch { }
        }
        return new SecuritySaved();
    }

    /// <summary>Checks a loaded state: unknown addresses are dropped, and times stay within what the monitor itself would ever set.</summary>
    static SecuritySaved Tidy(SecuritySaved s, DateTime now)
    {
        s.PendingBy ??= "";
        if (s.PendingUntil is DateTime pu && pu > now.AddMinutes(PendingMinutes)) s.PendingUntil = now.AddMinutes(PendingMinutes);
        if (s.Emergency is { } em)
        {
            em.By ??= "";
            if (em.Address != "any" && Offenders.Address(em.Address) != em.Address) s.Emergency = null;
            else if (em.Until > now.AddMinutes(60)) em.Until = now.AddMinutes(60);
        }
        s.Manual = Valid(s.Manual);
        s.Auto = Valid(s.Auto);
        foreach (var m in s.Auto.Values)
            if (m.Until is not DateTime mu || mu > now.AddHours(24)) m.Until = now.AddHours(24);
        s.Exempt = (s.Exempt ?? new()).Where(x => Offenders.Address(x.Key) == x.Key)
            .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        s.OffenderTimes = (s.OffenderTimes ?? new()).Where(x => x.Value is not null && Offenders.Address(x.Key) == x.Key)
            .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        s.DirectAlerted = (s.DirectAlerted ?? new()).Where(x => x is not null).Take(500).ToList();
        return s;
    }

    static Dictionary<string, SecurityMark> Valid(Dictionary<string, SecurityMark>? marks) =>
        (marks ?? new()).Where(x => x.Value is not null && Offenders.Address(x.Key) == x.Key)
            .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);

    /// <summary>Writes security-state.json; call while holding the gate. The old file stays in place until the new one is complete.</summary>
    bool SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(ServerConfig.DataDir);
            var tmp = path + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);   // never write into a file somebody else made
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, FileJson));
            File.Move(tmp, path, true);
            dirty = false;
            savedAt = DateTime.Now;
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"could not save {path}: {e.Message}");
            return false;
        }
    }

    // ───────── background ─────────

    public void Start(CancellationToken stop)
    {
        try { CatchUp(); }
        catch (Exception e) { Log.Write($"security start: {e.Message}"); }
        _ = Task.Run(() => LoopAsync(stop));
    }

    /// <summary>
    /// Right after a start: a closing that was not confirmed in time is undone at once, emergency access that ran out ends,
    /// and link times are forgotten when the monitor was not watching for more than 3 minutes.
    /// </summary>
    void CatchUp()
    {
        lock (gate)
        {
            if (state.LinkCheckedAt is not DateTime at || DateTime.Now - at > TimeSpan.FromMinutes(3))
            {
                state.LinkDownSince = null;
                state.LinkUpSince = null;
                state.LinkDownAlerted = false;
            }
        }
        Deadlines(DateTime.Now);
        ctx.PortState = StateOf(ctx.Enforcer.Snapshot());
    }

    /// <summary>The one loop of this module: every 5 seconds, with the link every 15 s, the sign-in history every minute and the port rule every 10 minutes.</summary>
    async Task LoopAsync(CancellationToken stop)
    {
        var nextLink = DateTime.MinValue;
        var nextScan = DateTime.MinValue;
        DateTime nextRule;
        lock (gate)
        {
            var now0 = DateTime.Now;
            nextRule = state.RuleCheckedAt is DateTime last && last <= now0 && now0 - last < TimeSpan.FromMinutes(RuleCheckMinutes)
                ? last.AddMinutes(RuleCheckMinutes)
                : now0.AddMinutes(1);   // first let the rules be applied after the start
        }
        try { await Task.Delay(2000, stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            var now = DateTime.Now;
            Guard("deadline", () => Deadlines(now));
            if (now >= nextLink) { nextLink = now.AddSeconds(15); Guard("link", () => LinkStep(now)); }
            if (now >= nextScan) { nextScan = now.AddSeconds(60); Guard("sign-in", () => ScanStep(now)); }
            Guard("session", DirectStep);
            if (now >= nextRule) { nextRule = now.AddMinutes(RuleCheckMinutes); Guard("port rule", () => RuleCheck(Me)); }
            Guard("firewall", Sync);
            Guard("state", Publish);
            try { await Task.Delay(5000, stop); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Runs one step of the loop. A failure is logged (at most every 10 minutes for each step) and the loop goes on.</summary>
    void Guard(string what, Action step)
    {
        try { step(); }
        catch (Exception e)
        {
            if (!warned.TryGetValue(what, out var at) || DateTime.Now - at > TimeSpan.FromMinutes(10))
            {
                warned[what] = DateTime.Now;
                Log.Write($"security {what} check failed: {e.Message}");
            }
        }
    }

    /// <summary>A closing not confirmed within 5 minutes is undone; emergency access ends at its time.</summary>
    void Deadlines(DateTime now)
    {
        DateTime? pending;
        SecurityEmergency? em;
        lock (gate)
        {
            pending = state.PendingUntil;
            em = state.Emergency;
        }
        if (pending is DateTime deadline && deadline <= now) ReopenUnconfirmed(deadline);
        if (em is not null && em.Until <= now) EndEmergency(em, Me);
    }

    void ReopenUnconfirmed(DateTime deadline)
    {
        if (ctx.Enforcer.Snapshot().Port.Mode != "open")
        {
            var error = ctx.Enforcer.Mutate(c => { c.Port.Mode = "open"; return null; }, Me,
                "Remote Desktop port: open again, because the closing was not confirmed within 5 minutes");
            if (error is not null)
            {
                // the firewall lets everyone in anyway (EffectiveFor opens the port once the time is up); try the rules again next time
                Log.Write($"could not open the port again in the rules: {error}");
                return;
            }
        }
        lock (gate)
        {
            if (state.PendingUntil == deadline)
            {
                state.PendingUntil = null;
                state.PendingBy = "";
                SaveLocked();
            }
        }
        ApplyAndLog(Me);
        ctx.Alerts.Raise("port-open", "The port was opened again because the closing was not confirmed.");
        Log.Write("the closing of the Remote Desktop port was not confirmed in time; the port is open again");
    }

    /// <summary>Ends emergency access (at its time, or when an admin ends it) and puts the port rule back to what the rules say.</summary>
    void EndEmergency(SecurityEmergency em, string who)
    {
        lock (gate)
        {
            if (!ReferenceEquals(state.Emergency, em)) return;   // ended or replaced meanwhile
            state.Emergency = null;
            SaveLocked();
        }
        var (ok, _) = ApplyAndLog(who);
        Sync();
        var text = $"Emergency access for {Whom(em.Address)} ended." + (ok ? "" : " The firewall could not be changed back yet; SI Remote tries again shortly.");
        ctx.Enforcer.Event(who, "Emergency access", "Ended", text);
        if (em.Notify) ctx.Alerts.Raise("emergency-end", text);
        Log.Write($"emergency access for {Whom(em.Address)} ended");
    }

    static string Whom(string address) => address == "any" ? "any address" : address;

    /// <summary>Applies the rules to the firewall now and writes what happened into the log of rule actions.</summary>
    (bool Ok, string Message) ApplyAndLog(string who)
    {
        var r = Firewall.ApplyNow(ctx.Enforcer.Snapshot().Port);
        if (r.Changed) ctx.Enforcer.Event(who, "Remote Desktop port", r.Ok ? "Changed" : "Failed", r.Message);
        return (r.Ok, r.Message);
    }

    /// <summary>
    /// The port rule to apply now (Firewall.Effective): the stored rule, opened once a closing was not confirmed in time,
    /// plus the emergency address while emergency access lasts. Called by the firewall while it holds its lock: only reads state here.
    /// </summary>
    RdpPortPolicy EffectiveFor(RdpPortPolicy p)
    {
        DateTime? pending;
        SecurityEmergency? em;
        lock (gate)
        {
            pending = state.PendingUntil;
            em = state.Emergency;
        }
        var now = DateTime.Now;
        var mode = p.Mode is "allowlist" or "closed" ? p.Mode : "open";
        var allow = new List<string>(p.AllowFrom ?? new List<string>());
        if (mode != "open" && pending is DateTime until && until <= now) mode = "open";   // not confirmed in time: open now, even before the rules say so
        if (mode != "open" && em is not null && em.Until > now)
        {
            if (em.Address == "any") mode = "open";
            else if (mode == "closed") { mode = "allowlist"; allow = new List<string> { em.Address }; }
            else if (!allow.Contains(em.Address)) allow.Add(em.Address);
        }
        return new RdpPortPolicy { Mode = mode, AllowFrom = allow };
    }

    // ───────── the link ─────────

    /// <summary>Every 15 seconds: is the link service running and connected? Keeps "link up since", raises the 5-minute alert, runs the watchdog.</summary>
    void LinkStep(DateTime now)
    {
        var service = LinkInstaller.TunnelState();
        var connections = service == "running" ? ReadyConnections() : 0;
        if (connections > 0) linkMisses = 0;
        else if (linkMisses++ == 0) firstMiss = now;
        // One missed answer is not an outage. The 1.4 link service has no health port to ask (SIRemoteLink always writes one before it starts),
        // so a running service without a stored port counts as up: otherwise a server whose move to the new link failed would be called "down",
        // refuse every close and, after 10 minutes, have the watchdog open the port although the old link works.
        var up = connections > 0 || (service == "running" && (linkMisses < 2 || ServerConfig.LoadLinkHealthPort() <= 0));
        Firewall.LinkNotReady = !up;
        ctx.LinkState = up ? "up" : "down";
        if (linkWasUp != up)
        {
            Log.Write(up ? (connections > 0 ? $"SI Remote link is up ({connections} connections)" : "SI Remote link is up") : $"SI Remote link is down (service {service})");
            linkWasUp = up;
        }
        var alert = false;
        var watchdog = false;
        lock (gate)
        {
            state.LinkCheckedAt = now;
            dirty = true;
            if (up)
            {
                if (state.LinkUpSince is null || state.LinkDownSince is not null)
                {
                    state.LinkUpSince = now;
                    state.LinkDownSince = null;
                    state.LinkDownAlerted = false;
                    SaveLocked();
                }
            }
            else
            {
                if (state.LinkDownSince is null)
                {
                    state.LinkDownSince = service == "running" ? firstMiss : now;
                    state.LinkUpSince = null;
                    SaveLocked();
                }
                var down = now - (state.LinkDownSince ?? now);
                if (down >= TimeSpan.FromMinutes(LinkAlertMinutes) && !state.LinkDownAlerted)
                {
                    state.LinkDownAlerted = true;
                    alert = true;
                    SaveLocked();
                }
                watchdog = down >= TimeSpan.FromMinutes(WatchdogMinutes);
            }
        }
        if (alert) ctx.Alerts.Raise("link-down", "The SI Remote link has been down for 5 minutes");
        if (watchdog) Watchdog();
    }

    /// <summary>
    /// The link has been down for 10 minutes: a closed port switches to "only allowed addresses" (or open when no address is allowed),
    /// so nobody stays locked out. It never closes the port again by itself.
    /// </summary>
    void Watchdog()
    {
        var p = ctx.Enforcer.Snapshot();
        if (!p.Security.LinkWatchdog || p.Port.Mode == "open") return;
        if (p.Port.Mode == "allowlist" && p.Port.AllowFrom.Count > 0) return;   // already only the allowed addresses
        var target = "";
        var error = ctx.Enforcer.Mutate(c =>
        {
            if (c.Port.Mode == "open" || (c.Port.Mode == "allowlist" && c.Port.AllowFrom.Count > 0)) return Skip;
            c.Port.Mode = c.Port.AllowFrom.Count > 0 ? "allowlist" : "open";
            target = c.Port.Mode;
            return null;
        }, Me, p.Port.AllowFrom.Count > 0
            ? "Remote Desktop port: only allowed addresses, because the SI Remote link was down for 10 minutes"
            : "Remote Desktop port: open, because the SI Remote link was down for 10 minutes");
        if (error == Skip) return;
        if (error is not null)
        {
            Log.Write($"link watchdog could not change the port: {error}");
            return;
        }
        ClearPending();
        ApplyAndLog(Me);
        ctx.Alerts.Raise("link-down", target == "allowlist"
            ? "The SI Remote link has been down for 10 minutes, so the port was switched to only allowed addresses."
            : "The SI Remote link has been down for 10 minutes, so the port was switched to open.");
        Log.Write($"link watchdog: the link is down, so the Remote Desktop port was switched to {(target == "allowlist" ? "only allowed addresses" : "open")}");
    }

    /// <summary>Live connections the link reports on its local health port: 0 when it is not connected or does not answer within 2 seconds.</summary>
    static int ReadyConnections()
    {
        var port = ServerConfig.LoadLinkHealthPort();
        if (port is <= 0 or > 65535) return 0;
        try
        {
            using var r = Probe.GetAsync($"http://127.0.0.1:{port}/ready").GetAwaiter().GetResult();
            if ((int)r.StatusCode != 200) return 0;
            var body = r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (body.Length > 4000) return 0;
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("readyConnections", out var n)
                && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var count) ? Math.Max(0, count) : 0;
        }
        catch { return 0; }   // not up, or no answer in time (logged when the link state changes)
    }

    // ───────── sign-ins ─────────

    /// <summary>Every minute: failed sign-ins of the last 24 hours, repeat offenders, automatic blocks, and the alert for many failures at once.</summary>
    void ScanStep(DateTime now)
    {
        var s = Offenders.Scan(ctx.Store.Logins(1, int.MaxValue), now);   // every event of the day: a flood of failures must not be cut off
        var p = ctx.Enforcer.Snapshot();
        var byHand = new HashSet<string>(p.Security.Blocked, StringComparer.Ordinal);
        var newly = new List<string>();
        var alertFailed = false;
        lock (gate)
        {
            scan = s;
            var em = state.Emergency is { } e && e.Until > now ? e.Address : "";
            foreach (var row in s.Rows)
            {
                if (!state.OffenderTimes.TryGetValue(row.Ip, out var o)) state.OffenderTimes[row.Ip] = o = new SecurityOffender { First = row.First };
                if (row.First < o.First) o.First = row.First;
                o.Last = row.Last;
                o.N = row.N;
            }
            foreach (var key in state.OffenderTimes.Where(x => x.Value.Last < now.AddHours(-24)).Select(x => x.Key).ToList()) state.OffenderTimes.Remove(key);
            foreach (var key in state.Auto.Where(x => x.Value.Until is not DateTime u || u <= now).Select(x => x.Key).ToList()) state.Auto.Remove(key);
            foreach (var key in state.Exempt.Where(x => x.Value <= now).Select(x => x.Key).ToList()) state.Exempt.Remove(key);
            if (p.Security.AutoBlock)
            {
                foreach (var row in s.Rows)
                {
                    if (byHand.Count + state.Auto.Count >= Firewall.MaxBlocked) break;
                    if (state.Auto.ContainsKey(row.Ip) || state.Exempt.ContainsKey(row.Ip) || byHand.Contains(row.Ip) || BruteGuard.Spared(row.Ip)) continue;   // 2.9: an exception is never blocked again
                    // never blocked automatically: an address that signed in successfully, an allowed address, the emergency address
                    // (addresses inside the network and this computer are never offenders)
                    if (s.SignedInFrom.Contains(row.Ip) || row.Ip == em || Offenders.IsAllowed(row.Ip, p.Port.AllowFrom)) continue;
                    state.Auto[row.Ip] = new SecurityMark { At = now, Until = now.AddHours(24), By = Me, N = row.N };
                    newly.Add(row.Ip);
                }
            }
            if (s.Failed10m >= 20 && (state.FailedAlertAt is not DateTime fa || now - fa >= TimeSpan.FromHours(1)))
            {
                state.FailedAlertAt = now;
                alertFailed = true;
            }
            if (newly.Count > 0 || alertFailed) SaveLocked();
            else dirty = true;
        }
        if (newly.Count > 0)
        {
            Sync();
            ctx.Enforcer.Event(Me, "Repeat offenders", "Blocked", $"Blocked for 24 hours after repeated failed sign-ins: {Names(newly)}.");
            Log.Write($"blocked for 24 hours after repeated failed sign-ins: {Names(newly)}");
        }
        if (alertFailed)
            ctx.Alerts.Raise("failed-signins", $"{s.Failed10m.ToString("N0", CultureInfo.InvariantCulture)} sign-ins failed within 10 minutes"
                + (s.TopAddress10m.Length > 0 ? $", most of them from {s.TopAddress10m}" : "") + ". " + FloodTrace.ActionSummary());   // 4.10: says what was done
    }

    static string Names(List<string> items) =>
        items.Count <= 10 ? string.Join(", ", items) : string.Join(", ", items.Take(10)) + $" and {items.Count - 10} more";

    /// <summary>On each new sample: sessions signed in straight to the Remote Desktop port, and one alert for each such session.</summary>
    void DirectStep()
    {
        var snap = ctx.Latest();
        if (snap is null || snap.Time == lastSample) return;
        lastSample = snap.Time;
        var rows = new List<SecurityDirect>();
        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in snap.Users)
        {
            var key = $"{u.SessionId}|{u.LogonTime?.Ticks ?? 0}";
            live.Add(key);
            try
            {
                var (via, address) = SessionOrigin.Of(ctx.Store, u.SessionId, u.User);
                if (via != "direct") continue;
                rows.Add(new SecurityDirect(Offenders.Clean(u.User, 64), Offenders.Clean(u.Client, 64), Offenders.Clean(address, 64), u.LogonTime, u.SessionId, key));
            }
            catch (Exception e)
            {
                if (!warned.TryGetValue("origin", out var at) || DateTime.Now - at > TimeSpan.FromMinutes(10))
                {
                    warned["origin"] = DateTime.Now;
                    Log.Write($"could not tell how session {u.SessionId} connected: {e.Message}");
                }
            }
        }
        var news = new List<SecurityDirect>();
        lock (gate)
        {
            direct = rows;
            var before = state.DirectAlerted.Count;
            state.DirectAlerted = state.DirectAlerted.Where(k => live.Contains(k)).ToList();
            foreach (var r in rows)
            {
                if (state.DirectAlerted.Contains(r.Key)) continue;
                state.DirectAlerted.Add(r.Key);
                news.Add(r);
            }
            if (news.Count > 0 || state.DirectAlerted.Count != before) SaveLocked();
        }
        foreach (var r in news) ctx.Alerts.Raise("direct-signin", $"{r.User} signed in without SI Remote from {r.Address}");
    }

    // ───────── the port rule ─────────

    /// <summary>Every 10 minutes and on "Check now": is the port rule really in effect? Puts it back when an update or a domain policy removed it.</summary>
    (bool InEffect, DateTime At) RuleCheck(string who)
    {
        var p = ctx.Enforcer.Snapshot();
        bool inEffect;
        if (Firewall.RuleInEffect()) inEffect = true;
        else if (!Firewall.UpToDate)
        {
            // the rule asked for never came into effect (the link was down, or the firewall did not take it): try again quietly;
            // a link that stays down is handled by the link watchdog
            inEffect = ApplyAndLog(who).Ok;
        }
        else
        {
            var (ok, message) = Firewall.Repair(p.Port);
            inEffect = ok;
            var text = ok
                ? "The Remote Desktop rule had been removed and was put back."
                : LinkDown()
                    ? "The Remote Desktop rule had been removed. SI Remote could not put it back because the SI Remote link is down, so Remote Desktop is open to the internet."
                    : "The Remote Desktop rule had been removed. SI Remote could not put it back, so Remote Desktop is open to the internet.";
            ctx.Enforcer.Event(who, "Remote Desktop port", ok ? "Put back" : "Failed", ok ? text : text + " " + message);
            ctx.Alerts.Raise("port-open", text);
            Log.Write(ok ? "the Remote Desktop rule had been removed; it was put back" : $"the Remote Desktop rule had been removed and could not be put back: {message}");
        }
        if (Firewall.RepairBlocked())
            ctx.Enforcer.Event(who, "Repeat offenders", "Put back", "The rule for blocked addresses had been removed and was put back.");
        var at = DateTime.Now;
        lock (gate)
        {
            state.RuleCheckedAt = at;
            state.RuleInEffect = inEffect;
            SaveLocked();
        }
        return (inEffect, at);
    }

    static bool LinkDown() => LinkInstaller.TunnelState() != "running" || Firewall.LinkNotReady;

    /// <summary>Every 5 seconds and after changes: the blocked addresses, and the port rule when something else changed it. Cheap when nothing changed.</summary>
    void Sync()
    {
        var p = ctx.Enforcer.Snapshot();
        Firewall.ApplyBlocked(BlockedNow(p, DateTime.Now));
        var r = Firewall.Apply(p.Port);
        if (r is { } fw) ctx.Enforcer.Event(Me, "Remote Desktop port", fw.Ok ? "Changed" : "Failed", fw.Message);
    }

    (bool Ok, string Message) SyncBlocked() => Firewall.ApplyBlocked(BlockedNow(ctx.Enforcer.Snapshot(), DateTime.Now));

    /// <summary>
    /// The addresses for the rule "SI Remote - blocked addresses": blocked by hand first, then automatic blocks (newest first, only while
    /// "Block automatically" is on). Never an allowed address, the emergency address, or anything but an outside IPv4 address. At most 400.
    /// </summary>
    List<string> BlockedNow(Policy p, DateTime now)
    {
        string em;
        List<string> auto;
        lock (gate)
        {
            em = state.Emergency is { } e && e.Until > now ? e.Address : "";
            auto = p.Security.AutoBlock
                ? state.Auto.Where(x => x.Value.Until is DateTime u && u > now).OrderByDescending(x => x.Value.At).Select(x => x.Key).ToList()
                : new List<string>();
        }
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ip in p.Security.Blocked.Concat(auto))
        {
            if (list.Count >= Firewall.MaxBlocked) break;
            var a = Offenders.Address(ip);
            if (a is null || a == em || !seen.Add(a) || Offenders.IsAllowed(a, p.Port.AllowFrom)) continue;
            list.Add(a);
        }
        return list;
    }

    /// <summary>2.1: every address blocked now, by hand first, then automatic blocks that have not ended. For the list in HardenApi.</summary>
    internal List<BlockedEntry> BlockedEntries()
    {
        var p = ctx.Enforcer.Snapshot();
        var now = DateTime.Now;
        var list = new List<BlockedEntry>();
        lock (gate)
        {
            foreach (var ip in p.Security.Blocked)
            {
                state.Manual.TryGetValue(ip, out var mark);
                list.Add(new BlockedEntry(ip, mark?.By ?? "", mark?.At, null, false));
            }
            if (p.Security.AutoBlock)
            {
                foreach (var x in state.Auto)
                    if (x.Value.Until is DateTime until && until > now) list.Add(new BlockedEntry(x.Key, x.Value.By, x.Value.At, until, true));
            }
        }
        return list;
    }

    /// <summary>Keeps the port state of the heartbeat current, and saves changed figures (at most once a minute).</summary>
    void Publish()
    {
        ctx.PortState = StateOf(ctx.Enforcer.Snapshot());
        lock (gate)
        {
            if (dirty && DateTime.Now - savedAt >= TimeSpan.FromMinutes(1)) SaveLocked();
        }
    }

    /// <summary>open | allowlist | closed | pending. When a closed or narrowed rule is not in effect (refused while the link was down, or removed), "open".</summary>
    string StateOf(Policy p)
    {
        bool waiting;
        lock (gate) waiting = state.PendingUntil is DateTime until && until > DateTime.Now;
        if (waiting) return "pending";
        var mode = p.Port.Mode is "allowlist" or "closed" ? p.Port.Mode : "open";
        if (mode != "open" && Firewall.CurrentMode == "open") return "open";
        return mode;
    }

    // ───────── answers ─────────

    /// <summary>GET /api/security.</summary>
    public MonitorReply Get()
    {
        var p = ctx.Enforcer.Snapshot();
        var now = DateTime.Now;
        OffenderScan s;
        List<SecurityDirect> d;
        SecurityEmergency? em;
        DateTime? upSince, downSince, checkedAt;
        bool ruleOk;
        var marks = new Dictionary<string, SecurityMark>(StringComparer.Ordinal);
        lock (gate)
        {
            s = scan;
            d = direct;
            em = state.Emergency is { } e && e.Until > now ? e : null;
            upSince = state.LinkUpSince;
            downSince = state.LinkDownSince;
            checkedAt = state.RuleCheckedAt;
            ruleOk = state.RuleInEffect;
            foreach (var (ip, mark) in state.Manual) marks[ip] = mark;
            foreach (var (ip, mark) in state.Auto) marks.TryAdd(ip, mark);
        }
        var blockedList = BlockedNow(p, now);
        var blocked = new HashSet<string>(blockedList, StringComparer.Ordinal);
        var eff = EffectiveFor(p.Port);
        var shut = eff.Mode != "open" && Firewall.CurrentMode != "open";   // a closed port already keeps outside addresses away
        var linkUp = ctx.LinkState == "up";
        var mail = p.Security.Mail ?? new MailKinds();
        // the worst offenders, then every other address that is blocked now, so that each block can be seen and lifted
        var rows = s.Rows.Take(MaxShown).ToList();
        var listed = new HashSet<string>(rows.Select(r => r.Ip), StringComparer.Ordinal);
        foreach (var ip in blockedList)
        {
            if (rows.Count >= 300) break;
            if (!listed.Add(ip)) continue;
            var row = s.Rows.FirstOrDefault(r => r.Ip == ip);
            var at = marks.TryGetValue(ip, out var mark) ? mark.At : now;
            rows.Add(row ?? new OffenderRow(ip, new List<string>(), mark?.N ?? 0, at, at));
        }
        return MonitorContext.JsonReply(new
        {
            port = PortJson(p),
            failed24h = s.Failed24h,
            safety = new
            {
                testBeforeClosing = p.Security.TestBeforeClosing,
                watchdog = new { on = p.Security.LinkWatchdog, linkUp, since = linkUp ? upSince : null, downSince = linkUp ? null : downSince },
                ruleCheck = new { inEffect = ruleOk && Firewall.UpToDate, checkedAt },
                emergency = new { on = em is not null, until = em?.Until, address = em?.Address ?? "" },
            },
            autoBlock = p.Security.AutoBlock,
            firewall = FirewallOn.Status(),
            india = new { list = HomeCountry.Status(), only = BruteGuard.IndiaOnly, rule = BruteGuard.IndiaOnly ? Firewall.RuleEnabled(Firewall.ForeignRuleName) : null, error = Firewall.ForeignNote },   // 4.14; 4.15: the error when it could not be written
            sharedBlocked = SharedBlocks.View(),   // 4.13: attackers blocked on the other servers of the account   // 4.13: Windows Firewall per profile, and the safety net after turning it on
            lanBlocked = LanBlock.List().Select(x => new { ip = x.Addr, at = x.At, name = x.Name, users = x.Users, n = x.Count }).ToList(),   // 4.10: office PCs blocked after 5 failed sign-ins
            offenders = rows.Select(r => new
            {
                ip = r.Ip,
                tried = r.Tried,
                n = r.N,
                last = r.Last,
                status = shut && !(eff.Mode == "allowlist" && Offenders.IsAllowed(r.Ip, eff.AllowFrom)) ? "port-closed"
                    : blocked.Contains(r.Ip) ? "blocked" : "not-blocked",
            }).ToList(),
            direct = d.Select(x => new { user = x.User, pc = x.Pc, address = x.Address, since = x.Since, sessionId = x.SessionId }).ToList(),
            mail = new { m1 = mail.M1, m2 = mail.M2, m3 = mail.M3, m4 = mail.M4, m5 = mail.M5 },
            mailTo = mail.To is { Count: > 0 } ? mail.To : ctx.Agent.MailTo(),
            mailOwn = mail.To ?? new List<string>(),   // 4.6: the addresses chosen for this server (empty = the admins)
        });
    }

    /// <summary>The "port" object of GET and of the POST answers. Also keeps the heartbeat's port state current.</summary>
    object PortJson(Policy p)
    {
        DateTime? until;
        lock (gate) until = state.PendingUntil;
        var waiting = until is DateTime u && u > DateTime.Now;
        var st = StateOf(p);
        ctx.PortState = st;
        var rdpPort = Firewall.RdpPort();
        var applied = Firewall.LastResult.Length > 0
            ? Firewall.LastResult
            : p.Port.Mode == "open" ? $"Port {rdpPort} is open to the internet." : "The firewall rule has not been applied yet.";
        return new
        {
            mode = p.Port.Mode,
            state = st,
            rdpPort,
            allowFrom = p.Port.AllowFrom,
            pendingUntil = waiting ? until : null,
            applied,
        };
    }

    /// <summary>4.13: Windows Firewall on (never off), see <see cref="FirewallOn"/>.</summary>
    public MonitorReply FirewallTurnOn(List<string>? keep, string who)
    {
        var (ok, message) = FirewallOn.TurnOn(ctx, keep, who);
        return ok ? Answer(message) : Refuse(message);
    }
    /// <summary>4.13: a block made by hand "on all servers too".</summary>
    public void ShareManual(string addr) { SharedBlocks.MarkManualAll(addr); ctx.ReportSoon = true; }
    /// <summary>4.13: unblocks an address blocked on another server, here only or on every server.</summary>
    public MonitorReply SharedUnblock(string addr, bool all, string who)
    {
        var (ok, message) = SharedBlocks.Unblock(ctx, addr, all, who);
        return ok ? Answer(message) : Refuse(message);
    }
    public MonitorReply FirewallKeep(string who)
    {
        var (ok, message) = FirewallOn.Keep(ctx, who);
        return ok ? Answer(message) : Refuse(message);
    }

    MonitorReply Answer(string? message = null) =>
        MonitorContext.JsonReply(new { ok = true, message, port = PortJson(ctx.Enforcer.Snapshot()) });

    MonitorReply Refuse(string error) =>
        MonitorContext.JsonReply(new { ok = false, error, port = PortJson(ctx.Enforcer.Snapshot()) }, 400);

    // ───────── actions (POST /api/security) ─────────

    /// <summary>close: with the test, four checks, then closed with 5 minutes to confirm; without it, closed at once (still refused while the link service is not running).</summary>
    public MonitorReply Close(bool? test, string who)
    {
        if (Interlocked.Exchange(ref closing, 1) == 1) return Refuse("Another admin is closing the port right now. Try again in a minute.");
        try { return CloseNow(test, who); }
        finally { Interlocked.Exchange(ref closing, 0); }
    }

    MonitorReply CloseNow(bool? test, string who)
    {
        var p = ctx.Enforcer.Snapshot();
        var withTest = test ?? p.Security.TestBeforeClosing;
        bool waiting;
        lock (gate) waiting = state.PendingUntil is DateTime pu && pu > DateTime.Now;
        if (waiting) return Answer("Remote Desktop is closed. Confirm that you can still connect.");
        if (p.Port.Mode == "closed" && Firewall.UpToDate && Firewall.CurrentMode != "open") return Answer("Remote Desktop is already closed to the internet.");

        var steps = new List<object>();
        if (withTest)
        {
            var service = LinkInstaller.TunnelState();
            if (service != "running")
                return TestFailed(steps, service == "missing" ? "The SI Remote link is not installed on this server" : "The SI Remote link is not running",
                    "Remote Desktop was left open because the SI Remote link is not running.");
            steps.Add(Step(true, "The SI Remote link is running"));

            var n = ReadyConnections();
            if (n < 1)
                return TestFailed(steps, "The SI Remote link is not connected", "Remote Desktop was left open because the SI Remote link is not connected.");
            steps.Add(Step(true, $"The SI Remote link is connected ({n} {(n == 1 ? "connection" : "connections")})"));
            Firewall.LinkNotReady = false;   // just seen connected

            var (rdpOk, seconds) = RdpHandshake(Firewall.RdpPort());
            if (!rdpOk)
                return TestFailed(steps, "A test connection to Remote Desktop did not work",
                    "Remote Desktop was left open because a test connection to Remote Desktop did not work.");
            var shown = Math.Max(0.1, Math.Round(seconds, 1)).ToString("0.0", CultureInfo.InvariantCulture);
            steps.Add(Step(true, $"A test connection to Remote Desktop worked ({shown} seconds)"));

            var (fwOk, fwStep, fwReason) = Firewall.CheckReady();
            if (!fwOk) return TestFailed(steps, fwStep, $"Remote Desktop was left open because {fwReason}.");
            steps.Add(Step(true, fwStep));
        }
        else
        {
            var service = LinkInstaller.TunnelState();
            if (service != "running")
                return Refuse(service == "missing"
                    ? "Not applied: the SI Remote link service is not installed."
                    : "Not applied: the SI Remote link service is not running, so closing the port could lock everyone out.");
        }

        var before = new RdpPortPolicy { Mode = p.Port.Mode, AllowFrom = new List<string>(p.Port.AllowFrom) };
        if (withTest)
        {
            // the safety timer is saved before anything closes, so even a restart of the monitor opens the port again if nobody confirms
            bool saved;
            lock (gate)
            {
                state.PendingUntil = DateTime.Now.AddMinutes(PendingMinutes);
                state.PendingBy = who;
                saved = SaveLocked();
                if (!saved)
                {
                    state.PendingUntil = null;
                    state.PendingBy = "";
                }
            }
            if (!saved)
                return TestFailed(steps, "The safety timer could not be saved", "Remote Desktop was left open because SI Remote could not save its safety timer.");
        }
        else ClearPending();

        var error = ctx.Enforcer.Mutate(c => { c.Port.Mode = "closed"; return null; }, who,
            withTest ? "Remote Desktop port: closed, to be confirmed within 5 minutes" : "Remote Desktop port: closed");
        if (error is not null)
        {
            ClearPending();
            var why = "Remote Desktop was left open because the setting could not be saved. " + error;
            return withTest ? TestFailed(steps, "The port could not be closed", why) : Refuse(why);
        }

        var (ok, message) = ApplyAndLog(who);
        if (!ok)
        {
            // take it back: opening or widening is always allowed, so the port is reachable as before
            ctx.Enforcer.Mutate(c => { c.Port.Mode = before.Mode; c.Port.AllowFrom = new List<string>(before.AllowFrom); return null; }, Me,
                "Remote Desktop port: closing taken back, because the firewall rule could not be applied");
            ClearPending();
            ApplyAndLog(Me);
            Log.Write($"closing the Remote Desktop port did not work: {message}");
            var why = Because("Remote Desktop was left open", message);
            return withTest ? TestFailed(steps, "The port could not be closed", why) : Refuse(why);
        }
        Log.Write(withTest ? $"Remote Desktop port closed by {who}; waiting for confirmation" : $"Remote Desktop port closed by {who}");
        return MonitorContext.JsonReply(new { ok = true, steps, port = PortJson(ctx.Enforcer.Snapshot()) });
    }

    MonitorReply TestFailed(List<object> steps, string step, string error)
    {
        steps.Add(Step(false, step));
        Log.Write($"closing the Remote Desktop port stopped: {step}");
        return MonitorContext.JsonReply(new { ok = false, steps, error, port = PortJson(ctx.Enforcer.Snapshot()) });
    }

    static object Step(bool ok, string text) => new { ok, text };

    /// <summary>"Remote Desktop was left open because …" from the firewall's message.</summary>
    static string Because(string start, string firewallMessage)
    {
        const string NotApplied = "Not applied: ";
        if (firewallMessage.StartsWith(NotApplied, StringComparison.Ordinal)) return $"{start} because {firewallMessage.Substring(NotApplied.Length)}";
        if (firewallMessage.StartsWith("Could not", StringComparison.Ordinal)) return $"{start} because the firewall did not accept the rule.";
        return $"{start}. {firewallMessage}";
    }

    void ClearPending()
    {
        lock (gate)
        {
            if (state.PendingUntil is null && state.PendingBy.Length == 0) return;
            state.PendingUntil = null;
            state.PendingBy = "";
            SaveLocked();
        }
    }

    /// <summary>
    /// Connects to Remote Desktop on this computer and sends the first message a Remote Desktop client sends (X.224 Connection Request).
    /// Ok when a Connection Confirm comes back within 3 seconds.
    /// </summary>
    static (bool Ok, double Seconds) RdpHandshake(int port)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.SendTimeout = 3000;
            socket.ReceiveTimeout = 3000;
            var connect = socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port));
            if (!connect.Wait(3000))
            {
                Log.Write("the Remote Desktop test connection did not connect within 3 seconds");
                return (false, watch.Elapsed.TotalSeconds);
            }
            socket.Send(X224Request);
            var reply = new byte[64];
            var got = 0;
            while (got < 6 && watch.Elapsed < TimeSpan.FromSeconds(3))
            {
                var n = socket.Receive(reply, got, reply.Length - got, SocketFlags.None);
                if (n <= 0) break;
                got += n;
            }
            var seconds = watch.Elapsed.TotalSeconds;
            var ok = got >= 6 && reply[0] == 0x03 && reply[1] == 0x00 && (reply[5] & 0xF0) == 0xD0 && seconds <= 3.5;   // TPKT, then Connection Confirm
            if (!ok) Log.Write($"the Remote Desktop test connection got no proper answer ({got} bytes)");
            return (ok, seconds);
        }
        catch (Exception e)
        {
            Log.Write($"the Remote Desktop test connection failed: {e.Message}");
            return (false, watch.Elapsed.TotalSeconds);
        }
    }

    /// <summary>keep: "Keep it closed" within the 5 minutes.</summary>
    public MonitorReply Keep(string who)
    {
        DateTime? until;
        lock (gate) until = state.PendingUntil;
        if (until is not DateTime deadline)
            return ctx.Enforcer.Snapshot().Port.Mode == "closed"
                ? Answer("Remote Desktop is already closed to the internet.")
                : Refuse("There is no closing to confirm.");
        if (deadline <= DateTime.Now)
            return Refuse("The 5 minutes to confirm have run out, so the port opens again. Close it again to try once more.");
        lock (gate)
        {
            if (state.PendingUntil == deadline)
            {
                state.PendingUntil = null;
                state.PendingBy = "";
                SaveLocked();
            }
        }
        ctx.Enforcer.Event(who, "Remote Desktop port", "Confirmed", "Remote Desktop stays closed. Only SI Remote can reach this server.");
        Log.Write($"closing of the Remote Desktop port confirmed by {who}");
        return Answer("Remote Desktop stays closed. Only SI Remote can reach this server.");
    }

    /// <summary>reopen: Remote Desktop open to the internet again. Ends a closing that waits for confirmation, and emergency access.</summary>
    public MonitorReply Reopen(string who)
    {
        if (ctx.Enforcer.Snapshot().Port.Mode != "open")
        {
            var error = ctx.Enforcer.Mutate(c => { c.Port.Mode = "open"; return null; }, who, "Remote Desktop port: open to the internet");
            if (error is not null) return Refuse(error);
        }
        SecurityEmergency? ended;
        lock (gate)
        {
            ended = state.Emergency;
            state.Emergency = null;
            state.PendingUntil = null;
            state.PendingBy = "";
            SaveLocked();
        }
        ApplyAndLog(who);
        Sync();
        if (ended is not null && ended.Until > DateTime.Now)
        {
            var text = $"Emergency access for {Whom(ended.Address)} ended.";
            ctx.Enforcer.Event(who, "Emergency access", "Ended", text);
            if (ended.Notify) ctx.Alerts.Raise("emergency-end", text);
        }
        Log.Write($"Remote Desktop port opened by {who}");
        return Answer("Remote Desktop is open to the internet again.");
    }

    /// <summary>allowlist: Remote Desktop open only to these addresses (at least one; plain addresses or ranges like 45.249.164.0/24, at most 50).</summary>
    public MonitorReply AllowList(List<string>? addresses, string who)
    {
        const string Example = "like 45.249.164.48 or 45.249.164.0/24";
        if (addresses is null) return Refuse($"Add at least one address, {Example}.");
        if (addresses.Count > 50) return Refuse("Up to 50 allowed addresses.");
        var list = new List<string>();
        foreach (var raw in addresses)
        {
            var text = (raw ?? "").Trim();
            if (text.Length == 0) continue;
            if (!Firewall.TryParseRange(text, out _, out var canonical))
                return Refuse($"\"{Offenders.Clean(text, 24)}\" is not an IPv4 address or range {Example}.");
            if (!list.Contains(canonical)) list.Add(canonical);
        }
        if (list.Count == 0) return Refuse($"Add at least one address, {Example}.");

        var p = ctx.Enforcer.Snapshot();
        var before = new RdpPortPolicy { Mode = p.Port.Mode, AllowFrom = new List<string>(p.Port.AllowFrom) };
        var error = ctx.Enforcer.Mutate(c => { c.Port.Mode = "allowlist"; c.Port.AllowFrom = new List<string>(list); return null; }, who,
            "Remote Desktop port: only from " + string.Join(", ", list));
        if (error is not null) return Refuse(error);
        var (ok, message) = ApplyAndLog(who);
        if (!ok)
        {
            ctx.Enforcer.Mutate(c => { c.Port.Mode = before.Mode; c.Port.AllowFrom = new List<string>(before.AllowFrom); return null; }, Me,
                "Remote Desktop port: allowed addresses taken back, because the firewall rule could not be applied");
            ApplyAndLog(Me);
            return Refuse(Because("The allowed addresses were not applied", message));
        }
        ClearPending();
        Sync();   // allowed addresses are never blocked
        return Answer($"Remote Desktop is open only to {string.Join(", ", list)}.");
    }

    /// <summary>
    /// emergency: Remote Desktop accepts one outside address for 1–60 minutes (30 by default), then closes by itself; works without the link.
    /// "any" instead of an address (the server's own window offers "Any address") opens it to everyone for that time.
    /// </summary>
    public MonitorReply Emergency(bool on, string? address, int? minutes, bool notify, string who)
    {
        if (!on)
        {
            SecurityEmergency? current;
            lock (gate) current = state.Emergency;
            if (current is null) return Answer("Emergency access is not open.");
            EndEmergency(current, who);
            return Answer("Emergency access ended.");
        }
        var text = (address ?? "").Trim();
        string addr;
        if (text.Equals("any", StringComparison.OrdinalIgnoreCase)) addr = "any";
        else
        {
            if (!Firewall.TryParseAddress(text, out var v)) return Refuse("Enter the address you will connect from, like 49.36.112.20.");
            if (!Firewall.IsPublic(v))
                return Refuse("That address is not on the internet (it is a local, private or reserved address). Enter the public address you connect from.");
            addr = Firewall.FormatV4(v);
        }
        var mins = minutes ?? 30;
        if (mins is < 1 or > 60) return Refuse("Emergency access can be open for 1 to 60 minutes.");
        var now = DateTime.Now;
        var em = new SecurityEmergency { Address = addr, Since = now, Until = now.AddMinutes(mins), Notify = notify, By = who };
        bool saved;
        lock (gate)
        {
            state.Emergency = em;
            saved = SaveLocked();
        }
        if (!saved) Log.Write("emergency access is open but could not be saved; a restart of the monitor would end it early");
        var (ok, message) = ApplyAndLog(who);
        Sync();   // the address is never blocked while it has emergency access
        var until = Clock(em.Until);
        ctx.Enforcer.Event(who, "Emergency access", "Opened", $"Remote Desktop accepts {Whom(addr)} until {until}.");
        if (notify) ctx.Alerts.Raise("emergency-open", $"Emergency access opened for {Whom(addr)} until {until}.");
        Log.Write($"emergency access opened for {Whom(addr)} until {until} by {who}");
        return Answer(ok
            ? $"Emergency access is open to {Whom(addr)} until {until}."
            : $"Emergency access is on, but the firewall did not take the change yet. {message}");
    }

    static string Clock(DateTime t) => t.ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant();

    /// <summary>check: checks the port rule now.</summary>
    public MonitorReply Check(string who)
    {
        var (inEffect, at) = RuleCheck(who);
        return MonitorContext.JsonReply(new { ok = true, inEffect = inEffect && Firewall.UpToDate, checkedAt = at });
    }

    /// <summary>restart-link: stops and starts the link service. PCs reconnect within a minute.</summary>
    public MonitorReply RestartLink(string who)
    {
        if (Interlocked.Exchange(ref restarting, 1) == 1) return LinkError("The link is already restarting. Wait a moment.");
        try
        {
            var name = ServiceThere(LinkInstaller.ServiceName) ? LinkInstaller.ServiceName
                : ServiceThere(LinkInstaller.EarlierServiceName) ? LinkInstaller.EarlierServiceName : null;
            if (name is null) return LinkError("The SI Remote link is not installed on this server.");
            using (var s = new ServiceController(name))
            {
                s.Refresh();
                if (s.Status != ServiceControllerStatus.Stopped)
                {
                    if (s.Status != ServiceControllerStatus.StopPending) s.Stop();
                    s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                }
                s.Start();
                s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            }
            ctx.Enforcer.Event(who, "SI Remote link", "Restarted", "The SI Remote link was restarted. PCs reconnect within a minute.");
            Log.Write($"SI Remote link restarted by {who}");
            return MonitorContext.JsonReply(new { ok = true });
        }
        catch (Exception e)
        {
            Log.Write($"restarting the link failed: {e.Message}");
            return LinkError("The SI Remote link could not be restarted. Try again in a minute, or restart the server.");
        }
        finally { Interlocked.Exchange(ref restarting, 0); }
    }

    static MonitorReply LinkError(string error) => MonitorContext.JsonReply(new { ok = false, error }, 400);

    static bool ServiceThere(string name)
    {
        try
        {
            using var s = new ServiceController(name);
            _ = s.Status;   // throws when the service does not exist
            return true;
        }
        catch { return false; }
    }

    /// <summary>settings: the switches of the Security tab. Only the ones sent change.</summary>
    public MonitorReply Settings(bool? testBeforeClosing, bool? watchdog, bool? autoBlock, Dictionary<string, bool> mail, string who, List<string>? mailTo = null)
    {
        var parts = new List<string>();
        if (testBeforeClosing is bool tbc) parts.Add("test before closing " + OnOff(tbc));
        if (watchdog is bool wd) parts.Add("link watchdog " + OnOff(wd));
        if (autoBlock is bool ab) parts.Add("block automatically " + OnOff(ab));
        foreach (var (key, on) in mail) parts.Add($"e-mail {MailName(key)} {OnOff(on)}");
        List<string>? to = null;
        if (mailTo is not null)
        {
            to = MailKinds.CleanTo(mailTo);
            if (to.Count != mailTo.Count(x => !string.IsNullOrWhiteSpace(x))) return Refuse("Type up to 5 e-mail addresses like name@example.com, separated by commas.");
            parts.Add(to.Count == 0 ? "e-mails go to the admins" : "e-mails go to " + string.Join(", ", to));
        }
        if (parts.Count == 0) return Refuse("Nothing to change.");
        var error = ctx.Enforcer.Mutate(c =>
        {
            if (testBeforeClosing is bool t1) c.Security.TestBeforeClosing = t1;
            if (watchdog is bool w1) c.Security.LinkWatchdog = w1;
            if (autoBlock is bool a1) c.Security.AutoBlock = a1;
            c.Security.Mail ??= new MailKinds();
            foreach (var (k1, v1) in mail)
            {
                switch (k1)
                {
                    case "m1": c.Security.Mail.M1 = v1; break;
                    case "m2": c.Security.Mail.M2 = v1; break;
                    case "m3": c.Security.Mail.M3 = v1; break;
                    case "m4": c.Security.Mail.M4 = v1; break;
                    case "m5": c.Security.Mail.M5 = v1; break;
                }
            }
            if (to is not null) c.Security.Mail.To = to;
            return null;
        }, who, "Security settings: " + string.Join(", ", parts));
        if (error is not null) return Refuse(error);
        Sync();   // automatic blocks come and go with "Block automatically"
        return Answer(null);
    }

    static string OnOff(bool on) => on ? "on" : "off";

    static string MailName(string key) => key switch
    {
        "m1" => "when Remote Desktop is open",
        "m2" => "for sign-ins without SI Remote",
        "m3" => "for many failed sign-ins",
        "m4" => "when the link is down",
        "m5" => "before a PC key expires",
        _ => key,
    };

    /// <summary>block: blocks one outside address at the Remote Desktop port until it is unblocked.</summary>
    /// <summary>4.10: the address that has emergency access now, or "" (none, or "any").</summary>
    public string EmergencyAddress()
    {
        lock (gate) return state.Emergency is { } e && e.Until > DateTime.Now ? e.Address : "";
    }

    /// <summary>4.10: the last scan of failed sign-ins (every minute), or null before the first one.</summary>
    public OffenderScan? LastScan { get { lock (gate) return scan; } }

    /// <summary>4.10: <paramref name="foreign"/> = a block for an address outside India that is not on the account's common list: the port's own allowed list does not save it.</summary>
    public MonitorReply Block(string? ip, string who, bool foreign = false)
    {
        var addr = Offenders.Address(ip);
        if (addr is null)
            return Refuse(Firewall.TryParseAddress((ip ?? "").Trim(), out _)
                ? "Addresses inside your own network, and this server itself, cannot be blocked here."
                : "That is not an address like 88.214.25.124.");
        var p = ctx.Enforcer.Snapshot();
        if (!foreign && Offenders.IsAllowed(addr, p.Port.AllowFrom)) return Refuse("That address is on the list of allowed addresses. Remove it there first.");
        bool emergencyAddress;
        lock (gate) emergencyAddress = state.Emergency is { } e && e.Until > DateTime.Now && e.Address == addr;
        if (emergencyAddress) return Refuse("That address has emergency access now. End emergency access first.");
        var added = false;
        if (!p.Security.Blocked.Contains(addr))
        {
            if (p.Security.Blocked.Count >= MaxManual && who == Me)
            {
                // 4.15 (TSTALLY, 13 Dec 2026: every new automatic block was refused once 3,000 addresses were blocked): the oldest automatic blocks
                // make room (200 at a time). Blocks made by hand are never dropped this way.
                List<string> drop;
                lock (gate) drop = p.Security.Blocked.Where(a => state.Manual.TryGetValue(a, out var m) && m.By == Me).OrderBy(a => state.Manual[a].At).Take(200).ToList();
                if (drop.Count > 0)
                {
                    var set = new HashSet<string>(drop, StringComparer.Ordinal);
                    ctx.Enforcer.Mutate(c => { c.Security.Blocked.RemoveAll(set.Contains); return null; }, Me, $"{drop.Count} oldest automatic blocks dropped to make room (the list holds {MaxManual})");
                    lock (gate) { foreach (var a in drop) state.Manual.Remove(a); SaveLocked(); }
                    Log.Write($"blocked addresses: the list was full ({MaxManual}); the {drop.Count} oldest automatic blocks were dropped");
                    p = ctx.Enforcer.Snapshot();
                }
            }
            if (p.Security.Blocked.Count >= MaxManual) return Refuse($"Up to {MaxManual} addresses can be blocked by hand. Unblock some first.");
            var error = ctx.Enforcer.Mutate(c =>
            {
                if (c.Security.Blocked.Contains(addr)) return Skip;
                c.Security.Blocked.Add(addr);
                return null;
            }, who, $"Blocked {addr} at the Remote Desktop port");
            if (error is not null && error != Skip) return Refuse(error);
            added = error is null;
        }
        lock (gate)
        {
            state.Manual[addr] = new SecurityMark { At = DateTime.Now, By = who };
            state.Exempt.Remove(addr);
            SaveLocked();
        }
        var (ok, _) = SyncBlocked();
        if (!ok && added)
        {
            // never show "blocked" while the firewall does not block it
            ctx.Enforcer.Mutate(c => { c.Security.Blocked.Remove(addr); return null; }, Me, $"Block of {addr} taken back, because the firewall rule could not be written");
            lock (gate)
            {
                state.Manual.Remove(addr);
                SaveLocked();
            }
            SyncBlocked();
            return Refuse("The address could not be blocked: the firewall did not accept the rule.");
        }
        Log.Write($"{addr} blocked by {who}");
        return Answer($"{addr} is blocked.");
    }

    /// <summary>unblock: lifts a block, by hand or automatic. The address is not blocked automatically again for 24 hours.</summary>
    public MonitorReply Unblock(string? ip, string who)
    {
        var text = (ip ?? "").Trim();
        if (text.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase)) text = text.Substring(7);
        if (!Firewall.TryParseAddress(text, out var v)) return Refuse("That is not an address like 88.214.25.124.");
        var addr = Firewall.FormatV4(v);
        // 4.10: an office PC blocked after 5 failed sign-ins (every port)
        if (!Firewall.IsPublic(v) && LanBlock.Remove(addr, who))
        {
            ctx.Enforcer.Event(who, "Failed sign-ins", "Office PC unblocked", $"{addr} was unblocked. 5 new failed sign-ins within 24 hours block it again.");
            return Answer($"{addr} is no longer blocked. 5 new failed sign-ins within 24 hours block it again.");
        }
        if (ctx.Enforcer.Snapshot().Security.Blocked.Contains(addr))
        {
            var error = ctx.Enforcer.Mutate(c => { c.Security.Blocked.RemoveAll(x => x == addr); return null; }, who, $"Unblocked {addr} at the Remote Desktop port");
            if (error is not null) return Refuse(error);
        }
        bool wasAuto;
        lock (gate)
        {
            state.Manual.Remove(addr);
            wasAuto = state.Auto.Remove(addr);
            state.Exempt[addr] = DateTime.Now.AddHours(24);
            if (state.Exempt.Count > Firewall.MaxBlocked)
                foreach (var old in state.Exempt.OrderBy(x => x.Value).Take(state.Exempt.Count - Firewall.MaxBlocked).Select(x => x.Key).ToList())
                    state.Exempt.Remove(old);
            SaveLocked();
        }
        if (wasAuto) ctx.Enforcer.Event(who, "Repeat offenders", "Unblocked", $"{addr} was unblocked. It is not blocked automatically again for 24 hours.");
        var (ok, _) = SyncBlocked();
        Log.Write($"{addr} unblocked by {who}");
        if (who != "SI Remote") BruteGuard.AddException(addr, who);   // 2.9: unblocked by hand: never blocked automatically again
        return Answer(ok
            ? $"{addr} is no longer blocked."
            : $"{addr} is no longer blocked by SI Remote, but the firewall rule could not be updated yet. SI Remote tries again within 2 minutes.");
    }
}
