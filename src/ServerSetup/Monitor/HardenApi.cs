using System.Collections.Specialized;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// The files of the 2.1 security features under <c>&lt;DataDir&gt;\harden</c> (ransom.json, canaries.json, lockdown.json, exeblock.json, country.json, country\xx.txt, badips.json, blocked.json; 2.3: brute.json).
/// The folder is open to SYSTEM and administrators only, like the other folders of SI Remote. Writes are atomic.
/// </summary>
internal static class HardenStore
{
    static readonly object FileGate = new();
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    static bool secured;

    public static string Dir => Path.Combine(ServerConfig.DataDir, "harden");

    public static string PathOf(string name) => Path.Combine(Dir, name);

    public static void EnsureDir()
    {
        Directory.CreateDirectory(Dir);
        if (secured) return;
        try
        {
            var di = new DirectoryInfo(Dir);
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            foreach (var w in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(w, null), FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            FileSystemAclExtensions.SetAccessControl(di, sec);
            secured = true;
        }
        catch (Exception e) { Log.Write($"security: could not restrict the folder to administrators: {e.Message}"); }
    }

    public static void WriteText(string name, string text)
    {
        lock (FileGate)
        {
            EnsureDir();
            var path = PathOf(name);
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            var temp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
    }

    public static void WriteJson(string name, object value) => WriteText(name, JsonSerializer.Serialize(value, value.GetType(), Json));

    public static string? ReadText(string name)
    {
        try
        {
            var path = PathOf(name);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception) { return null; }
    }

    public static T? ReadJson<T>(string name) where T : class
    {
        var text = ReadText(name);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonSerializer.Deserialize<T>(text, Json); }
        catch (Exception) { return null; }
    }

    public static void DeleteFile(string name)
    {
        try
        {
            var path = PathOf(name);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception) { /* left behind; the data folder is deleted at uninstall */ }
    }

    public static string Now() => DateTimeOffset.Now.ToString("o");
}

/// <summary>One address the administrator (or the ransomware shield) blocked for a time, in <c>harden\badips.json</c>. Blocking itself is done by SecurityManager.</summary>
internal sealed class BadIpRecord
{
    public string Addr { get; set; } = "";
    public string Reason { get; set; } = "";
    public string By { get; set; } = "";
    public string Since { get; set; } = "";
    public string? Until { get; set; }
    public string? From { get; set; }   // 2.3: the label of the server that blocked the address, when it came through the shared list (null = this server's own block)
}

internal sealed class BadIpFile
{
    public List<BadIpRecord> Items { get; set; } = new();
}

/// <summary>
/// The list of blocked addresses (CONTRACT-2.1.md A6) on top of the block that already exists in SecurityManager: the same firewall rule for the Remote Desktop port,
/// the same Activity log. This class adds a reason, an optional end time (the address is unblocked again then) and a mirror of the list for the direct link.
/// Only single IPv4 addresses from outside the network can be blocked; never an address somebody is signed in from right now.
/// </summary>
internal static class BadIps
{
    const string FileName = "badips.json";
    const int MaxMinutes = 525_600;   // one year
    static readonly object Gate = new();

    public sealed record Row(string Addr, string Reason, string Since, string? Until, bool Auto, string By, string? From = null);

    /// <summary>2.3: one address from another server of the account, as the SI Remote service hands it over in the heartbeat answer. 2.4: Permanent = no end (Until is then empty or ignored).</summary>
    public sealed record SharedBlock(string Addr, string Until, string Reason, string From, bool Permanent = false);
    const string Me = "SI Remote";
    const int MaxShared = 200;
    const int PermanentShareDays = 365;   // 2.4: the "until" sent with a permanent block, for a service or a server that does not know "permanent"

    static BadIpFile Load() => HardenStore.ReadJson<BadIpFile>(FileName) ?? new BadIpFile();

    static void Save(BadIpFile f)
    {
        try { HardenStore.WriteJson(FileName, f); }
        catch (Exception e) { Log.Write($"blocked addresses: could not save the list ({e.GetType().Name})"); }
    }

    /// <summary>Blocks one address. Returns (true, sentence) or (false, a sentence that says what to do).</summary>
    /// <summary>4.10: <paramref name="foreign"/> = a successful sign-in from outside India: blocked even while that address is signed in (its sessions are then signed out) or on the port's allowed list.</summary>
    public static (bool Ok, string Message) Add(MonitorContext ctx, string? text, int? minutes, string who, string reason, string? ignoreUser = null, string? from = null, bool foreign = false)
    {
        var manager = SecurityManager.Current;
        if (manager is null) return (false, "Blocking is not ready yet. Try again in a moment.");
        var t = (text ?? "").Trim();
        const string NotAnAddress = "That is not an address like 88.214.25.124.";
        if (t.Contains('/'))
        {
            if (!Firewall.TryParseRange(t, out var range, out var canonical)) return (false, NotAnAddress);
            if (range.Start != range.End) return (false, "Only single addresses can be blocked here, not whole ranges. Write one address like 88.214.25.124.");
            t = canonical;
        }
        if (!Firewall.TryParseAddress(t, out var number)) return (false, NotAnAddress);
        if (!Firewall.IsPublic(number)) return (false, "Addresses inside your own network, and this server itself, cannot be blocked here.");
        if (minutes is int m && (m < 0 || m > MaxMinutes)) return (false, "Choose a time between 1 minute and one year, or leave it empty to block until you unblock it.");
        if (!foreign && SignedInFrom(ctx, t, ignoreUser)) return (false, "Someone is signed in from that address right now, so it was not blocked.");

        var reply = manager.Block(t, who, foreign);
        var (ok, error) = Outcome(reply);
        if (!ok) return (false, error.Length > 0 ? error : "The address could not be blocked.");

        var now = DateTimeOffset.Now;
        lock (Gate)
        {
            var file = Load();
            file.Items.RemoveAll(x => x.Addr == t);
            file.Items.Add(new BadIpRecord
            {
                Addr = t,
                Reason = Offenders.Clean(reason, 120),
                By = Offenders.Clean(who, 60),
                Since = now.ToString("o"),
                Until = minutes is int mm && mm > 0 ? now.AddMinutes(mm).ToString("o") : null,
                From = string.IsNullOrEmpty(from) ? null : Offenders.Clean(from, 60),
            });
            if (file.Items.Count > Firewall.MaxBlocked) file.Items.RemoveRange(0, file.Items.Count - Firewall.MaxBlocked);   // 4.9: was 400
            Save(file);
        }
        MirrorNow();
        SharedBlocks.Wake();   // 4.13: told to the service (and so the other servers) within seconds
        return (true, t + " is blocked" + (minutes is int m2 && m2 > 0 ? " for " + Duration(m2) : "") + ".");
    }

    public static (bool Ok, string Message) Remove(MonitorContext ctx, string? text, string who)
    {
        var manager = SecurityManager.Current;
        if (manager is null) return (false, "Blocking is not ready yet. Try again in a moment.");
        var t = (text ?? "").Trim();
        if (t.Contains('/'))
        {
            if (!Firewall.TryParseRange(t, out var range, out var canonical) || range.Start != range.End) return (false, "That is not an address like 88.214.25.124.");
            t = canonical;
        }
        if (!Firewall.TryParseAddress(t, out _)) return (false, "That is not an address like 88.214.25.124.");
        var reply = manager.Unblock(t, who);
        var (ok, error) = Outcome(reply);
        if (!ok) return (false, error.Length > 0 ? error : "The address could not be unblocked.");
        lock (Gate)
        {
            var file = Load();
            if (file.Items.RemoveAll(x => x.Addr == t) > 0) Save(file);
        }
        MirrorNow();
        return (true, t + " is no longer blocked.");
    }

    /// <summary>Every blocked address with its reason and end time.</summary>
    public static List<Row> Rows()
    {
        var rows = new List<Row>();
        var manager = SecurityManager.Current;
        if (manager is null) return rows;
        BadIpFile file;
        lock (Gate) file = Load();
        foreach (var e in manager.BlockedEntries())
        {
            var mine = file.Items.FirstOrDefault(x => x.Addr == e.Addr);
            var since = e.Since is DateTime s ? new DateTimeOffset(s).ToString("o") : mine?.Since ?? "";
            string? until = e.Until is DateTime u ? new DateTimeOffset(u).ToString("o") : mine?.Until;
            var reason = mine is not null && mine.Reason.Length > 0 ? mine.Reason
                : e.Auto ? "Repeated failed sign-ins"
                : e.By.Length > 0 ? "Blocked by " + Offenders.Clean(e.By, 60) : "Blocked by hand";
            rows.Add(new Row(e.Addr, reason, since, until, e.Auto, mine?.By ?? e.By, mine?.From));
        }
        return rows;
    }

    /// <summary>4.9: no timed blocks — every block SI Remote made itself for a time is made permanent (until an admin unblocks it). Every monitor pass (cheap: nothing is timed any more once done).</summary>
    public static void MakePermanent(MonitorContext ctx)
    {
        try
        {
            foreach (var r in Rows().Where(x => x.From is null && x.Until is not null && x.By == Me).ToList())
            {
                var (ok, _) = Add(ctx, r.Addr, null, Me, r.Reason.Length > 0 ? r.Reason : "Blocked automatically");
                if (ok) Log.Write($"blocked addresses: {r.Addr} made permanent");
            }
        }
        catch (Exception e) { Log.Write($"blocked addresses: timed blocks could not be made permanent ({e.GetType().Name})"); }
    }

    /// <summary>Unblocks the addresses whose time is over. Called every 30 seconds.</summary>
    public static void Expire(MonitorContext ctx)
    {
        var manager = SecurityManager.Current;
        if (manager is null) return;
        List<BadIpRecord> due;
        lock (Gate)
        {
            var now = DateTimeOffset.Now;
            due = Load().Items.Where(x => x.Until is not null && DateTimeOffset.TryParse(x.Until, out var u) && u <= now).ToList();
        }
        foreach (var item in due)
        {
            try
            {
                manager.Unblock(item.Addr, "SI Remote");
                ctx.Enforcer.Event("SI Remote", "Blocked addresses", "Unblocked", item.Addr + " was unblocked because the time was over.");
                lock (Gate)
                {
                    var file = Load();
                    file.Items.RemoveAll(x => x.Addr == item.Addr);
                    Save(file);
                }
            }
            catch (Exception e) { Log.Write($"blocked addresses: {item.Addr} could not be unblocked ({e.GetType().Name})"); }
        }
        if (due.Count > 0) MirrorNow();
    }

    // ───────── 2.3: the list shared between the servers of the account (through the heartbeat) ─────────

    /// <summary>
    /// What this server tells the SI Remote service: the addresses it blocked by itself for a time (wrong passwords, repeat offenders, the ransomware
    /// shield). Blocks made by hand, and blocks that came from another server, are not passed on. Each item: { addr, until (ISO 8601), reason }.
    /// 2.4: a block with no end made by SI Remote itself (BruteGuard's permanent block) goes as { addr, until = a year from now, reason, permanent: true }.
    /// </summary>
    public static List<object> SharedReport()
    {
        var list = new List<object>();
        try
        {
            var yearAhead = DateTimeOffset.Now.AddDays(PermanentShareDays).ToString("o");
            foreach (var r in Rows())
            {
                if (r.From is not null || r.By != Me) continue;
                if (r.Until is null) list.Add(new { addr = r.Addr, until = yearAhead, reason = r.Reason, permanent = true });
                else list.Add(new { addr = r.Addr, until = r.Until, reason = r.Reason });
                if (list.Count >= 100) break;
            }
        }
        catch (Exception e) { Log.Write($"blocked addresses: the shared list could not be made ({e.GetType().Name})"); }
        return list;
    }

    /// <summary>
    /// Applies the union the SI Remote service answered with (every other server's blocked addresses): blocks what is new with the reason
    /// "Blocked on &lt;server&gt;" and the same end time, and lifts a shared block that is no longer on the list (it ran out, or was unblocked at the source).
    /// An address this server blocked by itself is left alone. Monitor only; never throws.
    /// </summary>
    public static void ApplyShared(MonitorContext ctx, List<SharedBlock> shared)
    {
        try
        {
            if (SecurityManager.Current is null) return;
            var now = DateTimeOffset.Now;
            // 2.4: a permanent item (no end) counts as the latest possible end
            var want = new Dictionary<string, (SharedBlock Item, DateTimeOffset Until)>(StringComparer.Ordinal);
            foreach (var s in shared.Take(MaxShared))
            {
                var addr = Offenders.Address(s.Addr);
                if (addr is null) continue;   // not an address on the internet: never blocked
                if (BruteGuard.IsException(addr)) continue;   // 2.9: unblocked by hand here: the other servers' block is not taken over
                DateTimeOffset until;
                if (s.Permanent) until = DateTimeOffset.MaxValue;
                else if (!DateTimeOffset.TryParse(s.Until, CultureInfo.InvariantCulture, DateTimeStyles.None, out until) || until <= now) continue;
                if (!want.TryGetValue(addr, out var cur) || until > cur.Until) want[addr] = (s, until);
            }
            var have = Rows();   // everything the firewall blocks now, with From for the entries that came through the shared list
            foreach (var (addr, (item, until)) in want)
            {
                var mine = have.FirstOrDefault(x => x.Addr == addr);
                if (mine is not null && mine.From is null) continue;   // this server's own block (by hand or automatic) stays as it is
                if (mine is not null && mine.Until is null) continue;   // already blocked here with no end through the shared list
                var permanent = until == DateTimeOffset.MaxValue;
                if (mine is not null && !permanent && DateTimeOffset.TryParse(mine.Until, CultureInfo.InvariantCulture, DateTimeStyles.None, out var mu) && mu >= until.AddMinutes(-1)) continue;
                int? minutes = permanent ? null : (int)Math.Clamp(Math.Ceiling((until - now).TotalMinutes), 1, MaxMinutes);
                var from = Offenders.Clean(item.From, 60);
                if (from.Length == 0) from = "another server";
                var (ok, message) = Add(ctx, addr, minutes, Me, "Blocked on " + from, null, from);
                if (ok) ctx.Enforcer.Event(Me, "Blocked addresses", "Blocked", $"{addr} is blocked here too{(permanent ? " until " + from + " unblocks it" : "")}, because {from} blocked it ({Offenders.Clean(item.Reason, 120)}).");
                Log.Write($"blocked addresses: shared block of {addr} from {from}: {(ok ? "done" : message)}");
            }
            foreach (var x in have)
            {
                if (x.From is null || want.ContainsKey(x.Addr)) continue;
                var (ok, message) = Remove(ctx, x.Addr, Me);
                if (ok) ctx.Enforcer.Event(Me, "Blocked addresses", "Unblocked", $"{x.Addr} was unblocked because {x.From} no longer blocks it.");
                Log.Write($"blocked addresses: shared block of {x.Addr} lifted: {(ok ? "done" : message)}");
            }
        }
        catch (Exception e) { Log.Write($"blocked addresses: the shared list could not be applied ({e.GetType().Name}: {e.Message})"); }
    }

    /// <summary>Gives the link service the blocked addresses, so that the direct link refuses them too.</summary>
    public static void MirrorNow()
    {
        try
        {
            var manager = SecurityManager.Current;
            if (manager is null) return;
            CountryList.WriteBlockedMirror(manager.BlockedEntries().Select(x => x.Addr));
        }
        catch (Exception) { /* the next round tries again */ }
    }

    static bool SignedInFrom(MonitorContext ctx, string addr, string? ignoreUser)
    {
        try
        {
            var snap = ctx.Latest();
            if (snap is null) return false;
            foreach (var u in snap.Users)
            {
                if (ignoreUser is not null && string.Equals(Identity.ShortName(u.User), Identity.ShortName(ignoreUser), StringComparison.OrdinalIgnoreCase)) continue;
                var (via, address) = SessionOrigin.Of(ctx.Store, u.SessionId, u.User);
                if (via == "direct" && Offenders.Address(address) == addr) return true;
            }
        }
        catch (Exception) { /* cannot tell: not a reason to refuse */ }
        return false;
    }

    static string Duration(int minutes)
    {
        if (minutes % 1440 == 0) { var d = minutes / 1440; return d == 1 ? "1 day" : d + " days"; }
        if (minutes % 60 == 0) { var h = minutes / 60; return h == 1 ? "1 hour" : h + " hours"; }
        return minutes == 1 ? "1 minute" : minutes + " minutes";
    }

    /// <summary>Reads SecurityManager's answer: ok, or the error sentence it gives.</summary>
    static (bool Ok, string Error) Outcome(MonitorReply reply)
    {
        try
        {
            var o = JsonNode.Parse(reply.Body) as JsonObject;
            var ok = reply.Status == 200 && !(o?["ok"] is JsonValue v && v.TryGetValue<bool>(out var b) && !b);
            var error = o?["error"] is JsonValue ev && ev.TryGetValue<string>(out var s) ? s : "";
            return (ok, error);
        }
        catch (Exception) { return (reply.Status == 200, ""); }
    }
}

/// <summary>Uninstall: takes everything the 2.1 security features changed off this server (decoy files, read-only shares, the program block, the data).</summary>
internal static class HardenCleanup
{
    public static void RemoveAll()
    {
        try { RansomGuard.RemoveAllFromDisk(); }
        catch (Exception e) { Log.Write($"clean-up: the ransomware shield could not be taken off ({e.GetType().Name}: {e.Message})"); }
        try { ExeBlock.RemoveAll(); }
        catch (Exception e) { Log.Write($"clean-up: the program block could not be taken off ({e.GetType().Name}: {e.Message})"); }
        try { WebBlock.RemoveAll(); }   // 2.9: the website filter comes out of the hosts file
        catch (Exception e) { Log.Write($"clean-up: the website filter could not be removed ({e.GetType().Name}: {e.Message})"); }
        try { BruteGuard.RemoveAll(); }   // 2.3: the Windows lockout policy goes back as it was; brute.json goes with the folder
        catch (Exception e) { Log.Write($"clean-up: the lockout policy could not be put back ({e.GetType().Name}: {e.Message})"); }
        try
        {
            if (Directory.Exists(HardenStore.Dir))
            {
                foreach (var f in Directory.EnumerateFiles(HardenStore.Dir, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch (Exception) { /* Delete reports it */ }
                }
                Directory.Delete(HardenStore.Dir, true);
                Log.Write("clean-up: the security data folder was removed");
            }
        }
        catch (Exception e) { Log.Write($"clean-up: the security data folder could not be removed ({e.GetType().Name}: {e.Message})"); }
    }
}

/// <summary>
/// GET and POST /api/harden (CONTRACT-2.1.md A5 and A6): the program block for user folders, the country filter of the direct link, and the list of blocked addresses.
/// Everyone who can open the dashboard may read; only the main administrator changes anything. Every answer to a POST is the GET answer plus <c>ok:true</c>.
/// Background: unblocks addresses whose time is over, keeps the blocked list for the direct link, refreshes the country lists (at most weekly).
/// </summary>
internal sealed class HardenApi : IApiModule, IBackground
{
    const string SuperOnly = "Only the main administrator can do this.";
    static readonly MonitorReply NotHandled = new(404, MonitorReply.TextType, "Not found");

    internal sealed class HardenPost
    {
        public string? Action { get; set; }
        public bool? On { get; set; }
        public List<string>? Exceptions { get; set; }
        public bool? Scripts { get; set; }
        public string? Mode { get; set; }
        public List<string>? Countries { get; set; }
        public string? Addr { get; set; }
        public int? Minutes { get; set; }
        public bool? Adult { get; set; }            // 2.9: website filter
        public List<string>? Blocked { get; set; }
        public List<string>? Allowed { get; set; }
    }

    readonly MonitorContext ctx;
    CancellationToken stopToken;

    public HardenApi(MonitorContext ctx) { this.ctx = ctx; }

    // ───────── routes ─────────

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        if (path != "/api/harden") { reply = NotHandled; return false; }
        try
        {
            if (method == "GET") reply = Reply(who, false);
            else if (method == "POST") reply = Post(body, who);
            else reply = MonitorContext.Error("This request is not supported here.", 405);
        }
        catch (Exception e)
        {
            Log.Write($"/api/harden failed: {e}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again.", 500);
        }
        return true;
    }

    MonitorReply Reply(Caller who, bool ok)
    {
        // 4.15: each part on its own, so one that fails (logged with where it failed) does not take the other cards down with it
        static JsonNode? Part(string name, Func<JsonNode> make)
        {
            try { return make(); }
            catch (Exception e) { Log.Write($"/api/harden: {name} failed: {e}"); return null; }
        }
        var o = new JsonObject
        {
            ["exeBlock"] = Part("programs in user folders", ExeBlock.Describe),
            ["webBlock"] = Part("website filter", WebBlock.Describe),
            ["country"] = Part("country filter", CountryList.Describe),
            ["badIps"] = BadIpArray(),
            ["canManage"] = who.Main,
        };
        if (ok) o["ok"] = true;
        return new MonitorReply(200, MonitorReply.JsonType, o.ToJsonString(MonitorContext.Json));
    }

    static JsonArray BadIpArray()
    {
        var a = new JsonArray();
        try
        {
            foreach (var r in BadIps.Rows())
            {
                var o = new JsonObject
                {
                    ["addr"] = r.Addr,
                    ["reason"] = r.Reason,
                    ["since"] = r.Since,
                    ["until"] = r.Until,
                    ["auto"] = r.Auto,
                };
                if (r.From is not null) o["from"] = r.From;   // 2.3: shared from another server of the account
                a.Add(o);
            }
        }
        catch (Exception e) { Log.Write($"blocked addresses: the list could not be read ({e.GetType().Name})"); }
        return a;
    }

    MonitorReply Post(string body, Caller who)
    {
        if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
        var req = MonitorContext.Read<HardenPost>(body);
        if (req is null) return MonitorContext.Error("The request was not understood. Reload the page and try again.", 400);
        switch ((req.Action ?? "").ToLowerInvariant())
        {
            case "exeblock":
            {
                if (req.On is null) return MonitorContext.Error("Say whether to switch the block on or off.", 400);
                var error = ExeBlock.Apply(req.On.Value, req.Exceptions, req.Scripts, who.Name);
                if (error is not null) return MonitorContext.Error(error, 400);
                ctx.Enforcer.Event(who.Name, "Programs in user folders", req.On.Value ? "Switched on" : "Switched off",
                    req.On.Value ? "Programs can no longer be started from Downloads, Desktop and temporary folders by people who are not administrators."
                                 : "Programs can be started from user folders again.");
                return Reply(who, true);
            }
            case "webblock":   // 2.9: the website content filter of this server
            {
                var error = WebBlock.Apply(req.On, req.Adult, req.Blocked, req.Allowed, who.Name);
                if (error is not null) return MonitorContext.Error(error, 400);
                if (req.On is not null) ctx.Enforcer.Event(who.Name, "Website filter", req.On.Value ? "Switched on" : "Switched off",
                    req.On.Value ? "Blocked sites can no longer be opened on this server." : "Websites are no longer filtered on this server.");
                return Reply(who, true);
            }
            case "country":
            {
                if (req.On is null) return MonitorContext.Error("Say whether to switch the country filter on or off.", 400);
                var mode = (req.Mode ?? "").ToLowerInvariant();
                if (mode != "allow" && mode != "block") return MonitorContext.Error("Choose whether to allow only these countries or to block them.", 400);
                var list = new List<string>();
                foreach (var raw in req.Countries ?? new List<string>())
                {
                    if (!CountryList.IsCode(raw)) return MonitorContext.Error("Countries are written as two letters, like IN or US.", 400);
                    var cc = raw.Trim().ToUpperInvariant();
                    if (!list.Contains(cc)) list.Add(cc);
                }
                if (list.Count > 40) return MonitorContext.Error("Choose up to 40 countries.", 400);
                if (req.On.Value && list.Count == 0) return MonitorContext.Error("Choose at least one country first.", 400);
                CountryList.SaveSettings(new CountrySettings { On = req.On.Value, Mode = mode, Countries = list });
                Log.Write($"country filter: {(req.On.Value ? "switched on (" + mode + ", " + list.Count + " countries)" : "switched off")} by {who.Name}");
                ctx.Enforcer.Event(who.Name, "Country filter", req.On.Value ? "Switched on" : "Switched off",
                    req.On.Value ? (mode == "allow" ? "Only " : "Not ") + string.Join(", ", list) + " can use the direct link." : "The direct link accepts every country again.");
                if (req.On.Value) _ = Task.Run(() => RefreshQuietly(false));
                return Reply(who, true);
            }
            case "countryrefresh":
            {
                var s = CountryList.ReadSettings();
                if (!s.On || s.Countries.Count == 0) return MonitorContext.Error("Switch the country filter on and choose countries first.", 400);
                _ = Task.Run(() => RefreshQuietly(true));
                return Reply(who, true);
            }
            case "ipblock":
            {
                var (ok, message) = BadIps.Add(ctx, req.Addr, req.Minutes, who.Name, "Blocked by " + who.Name);
                if (!ok) return MonitorContext.Error(message, 400);
                return Reply(who, true);
            }
            case "ipunblock":
            {
                var (ok, message) = BadIps.Remove(ctx, req.Addr, who.Name);
                if (!ok) return MonitorContext.Error(message, 400);
                BruteGuard.Unblock("addr:" + (req.Addr ?? "").Trim(), who.Name);   // 2.3: the wrong-password block of that address goes too
                return Reply(who, true);
            }
            default:
                return MonitorContext.Error("This request is not supported here.", 400);
        }
    }

    async Task RefreshQuietly(bool force)
    {
        try { await CountryList.RefreshAsync(force, stopToken); }
        catch (OperationCanceledException) { /* stopping */ }
        catch (Exception e) { Log.Write($"country filter: refresh failed ({e.GetType().Name})"); }
    }

    /// <summary>The "harden" part of /api/live.</summary>
    public static JsonObject LiveInfo() => new JsonObject
    {
        ["ransom"] = RansomGuard.StateNow,
        ["exeBlock"] = ExeBlock.IsOn(),
        ["webBlock"] = WebBlock.IsOn(),
        ["country"] = CountryList.IsOn(),
    };

    // ───────── background ─────────

    public void Start(CancellationToken stop)
    {
        stopToken = stop;
        WebBlock.Reapply();   // 2.9: put the website filter back in the hosts file at start-up
        _ = Task.Run(() => Loop(stop));
    }

    async Task Loop(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stop); } catch (OperationCanceledException) { return; }
        var lastRefreshCheck = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                BadIps.Expire(ctx);
                BadIps.MirrorNow();
                if ((DateTime.UtcNow - lastRefreshCheck).TotalMinutes >= 10)
                {
                    lastRefreshCheck = DateTime.UtcNow;
                    if (CountryList.RefreshDue()) await CountryList.RefreshAsync(false, stop);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) { Log.Write($"security upkeep: {e.GetType().Name}: {e.Message}"); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), stop); } catch (OperationCanceledException) { break; }
        }
    }
}
