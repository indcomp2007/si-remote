using System.Collections.Specialized;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// Users and access (board A1) and the actions on signed-in people, CONTRACT-1.6-api.md §2.3–2.7:
/// GET /api/accounts, POST /api/account, POST /api/settings, GET /api/apps, GET /api/browse, POST /api/session.
/// In the background it measures SI Remote's own use of the server every 30 seconds (ctx.Own) and watches for Remote Desktop settings
/// that Windows policy changes back. Every change of the rules goes through Enforcer.Mutate, one atomic step on a private copy.
/// </summary>
internal sealed class AccountsApi : IApiModule, IBackground
{
    const int MaxListed = 300, MaxAdminLookups = 60, MaxSuggestions = 20;
    const string Unreachable = "That person's screen could not show a message (they may be disconnected).";
    static readonly MonitorReply NotHandled = new(404, MonitorReply.TextType, "Not found");

    readonly MonitorContext ctx;
    readonly object rollGate = new();
    List<Store.UserSummary>? rollUps;       // people seen in the daily usage files of the last 90 days
    DateTime rollAt;
    bool rollRefreshing;
    string? lastProblem;

    public AccountsApi(MonitorContext ctx) { this.ctx = ctx; }

    // ───────── background: SI Remote's own use, policy watch ─────────

    public void Start(CancellationToken stop) => _ = Task.Run(() => BackgroundAsync(stop));

    async Task BackgroundAsync(CancellationToken stop)
    {
        using var own = new OwnUse();
        try
        {
            own.Sample();          // the starting point for the CPU figures
            PrepareLookups();
            await Task.Delay(TimeSpan.FromSeconds(10), stop);
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    if (own.Sample() is { } measured) ctx.Own = measured;
                    OverrideWatch.Check(ctx.Enforcer.Snapshot());
                }
                catch (Exception e) { Problem($"own use could not be measured: {e.Message}"); }
                await Task.Delay(TimeSpan.FromSeconds(30), stop);
            }
        }
        catch (OperationCanceledException) { /* the monitor is stopping */ }
        catch (Exception e) { Log.Write($"own use measuring stopped: {e.Message}"); }
    }

    /// <summary>Starts the account lookups the workspace host needs first (people with a workspace rule, people signed in now), so their answers are ready.</summary>
    void PrepareLookups()
    {
        try
        {
            var people = new List<(string Domain, string User)>();
            foreach (var r in ctx.Enforcer.Snapshot().Users)
            {
                if (r.Mode != "workspace") continue;
                var slash = (r.Account ?? "").IndexOf('\\');
                people.Add(slash > 0 ? (r.Account![..slash], r.Account[(slash + 1)..]) : (Environment.MachineName, r.User));
            }
            foreach (var s in Native.Sessions())
                people.Add((s.Domain.Length > 0 ? s.Domain : Environment.MachineName, s.User));
            Identity.WarmAdmins(people, 200, TimeSpan.Zero);
            Identity.WarmNames(people, 200);
        }
        catch (Exception e) { Log.Write($"account lookups could not be started: {e.Message}"); }
    }

    // ───────── routes ─────────

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        var get = method == "GET";
        var post = method == "POST";
        try
        {
            switch (path)
            {
                case "/api/accounts": reply = get ? Accounts(query["suggest"] == "1") : NotAllowed(); return true;
                case "/api/account": reply = post ? SaveAccount(body, who) : NotAllowed(); return true;
                case "/api/settings": reply = post ? SaveSettings(body, who) : NotAllowed(); return true;
                case "/api/apps": reply = get ? Apps() : NotAllowed(); return true;
                case "/api/browse": reply = get ? Browse(query["path"]) : NotAllowed(); return true;
                case "/api/session": reply = post ? SessionAction(body, who) : NotAllowed(); return true;
                case "/api/accounts/bulk": reply = post ? Bulk(body, who) : NotAllowed(); return true;   // 2.6: disable / enable everyone
                default: reply = NotHandled; return false;
            }
        }
        catch (Exception e)
        {
            Log.Write($"{path} failed: {e.Message}");
            reply = Fail("Something went wrong on the server. Try again.", 500);
            return true;
        }
    }

    static MonitorReply NotAllowed() => Fail("This request is not supported here.", 405);
    static MonitorReply Ok(object o) => MonitorContext.JsonReply(o);
    static MonitorReply Fail(string message, int status = 400) => MonitorContext.Error(message, status);
    static JsonNode? Node(object value) => JsonSerializer.SerializeToNode(value, value.GetType(), MonitorContext.Json);

    // ───────── GET /api/accounts (§2.3) ─────────

    /// <summary>One person on the list, put together from every source.</summary>
    sealed class Person
    {
        public Person(string shortName) { Short = shortName; }
        public string Short { get; }
        public string Domain { get; private set; } = "";     // NetBIOS domain, or the computer name for an account of this server
        public string Account { get; private set; } = "";    // DOMAIN\name, when known
        public UserRule? Rule;
        public Native.WtsSession? Session;
        public DateTime? LastSeen;
        public string Pc = "";
        public bool SignedIn;                                // seen signing in (history, daily usage, or now)
        public bool InGroup;                                 // member of Remote Desktop Users

        public string Source => Rule is not null ? "policy" : SignedIn ? "signed-in" : InGroup ? "group" : "local";

        /// <summary>Remembers "DOMAIN\name" the first time one is known.</summary>
        public void SetAccount(string? account)
        {
            var a = (account ?? "").Trim();
            var slash = a.IndexOf('\\');
            if (Account.Length > 0 || slash <= 0 || slash == a.Length - 1) return;
            Account = a;
            Domain = a[..slash];
        }
    }

    MonitorReply Accounts(bool suggest)
    {
        var p = ctx.Enforcer.Snapshot();
        var people = Collect(p);
        var listed = Pick(people, MaxListed, out var overflow);
        // Administrator checks: answers are kept for 60 seconds; at most 60 new checks per request, waited for 2.5 seconds at most.
        Identity.WarmAdmins(listed.Select(x => (x.Domain, x.Short)), MaxAdminLookups, TimeSpan.FromMilliseconds(2500));
        var top = new JsonObject
        {
            ["domain"] = Node(DomainInfo.Json()),
            ["serverName"] = DomainInfo.MachineName,
            ["workspace"] = Node(new
            {
                company = p.Workspace.Company,
                showNotice = p.Workspace.ShowNotice,
                catalog = p.Workspace.Catalog.Select(CatalogJson).ToList(),
            }),
            ["accounts"] = Node(listed.OrderBy(x => x.Short, StringComparer.OrdinalIgnoreCase).Select(Entry).ToList()),
            ["overridden"] = Node(Overridden(p)),
            ["clipboardDirections"] = OsInfo.ClipboardDirections,
            ["os"] = OsInfo.Description,
        };
        if (suggest) top["suggestions"] = Node(Suggestions(people, overflow));
        return new MonitorReply(200, MonitorReply.JsonType, top.ToJsonString(MonitorContext.Json));
    }

    /// <summary>
    /// Everyone the page lists: accounts with a rule, people seen signing in (sign-in history and daily usage, 90 days), people signed in now,
    /// and the people in Remote Desktop Users. Never the whole directory. Windows' own accounts (Administrator, Guest …, *$) are left out.
    /// </summary>
    Dictionary<string, Person> Collect(Policy p)
    {
        var people = new Dictionary<string, Person>(StringComparer.OrdinalIgnoreCase);
        Person? Get(string? name)
        {
            var shortName = Identity.ShortName(name ?? "");
            if (shortName.Length is 0 or > 64 || Identity.IsBuiltIn(shortName)) return null;
            if (!people.TryGetValue(shortName, out var found)) people[shortName] = found = new Person(shortName);
            return found;
        }

        foreach (var r in p.Users)
        {
            if (Get(r.User) is not { } x) continue;
            x.Rule = r;
            x.SetAccount(r.Account);
        }

        var sessions = LiveSessions()
            .OrderBy(w => w.State == Native.ConnectState.Active ? 0 : 1)
            .ThenByDescending(w => w.LogonTime ?? DateTime.MinValue)
            .ToList();
        foreach (var s in sessions)
        {
            if (Get(s.User) is not { } x) continue;
            x.SignedIn = true;
            x.Session ??= s;
            if (s.Domain.Length > 0) x.SetAccount(s.Domain + "\\" + s.User);
        }

        foreach (var e in ctx.Store.Logins(90))   // newest first
        {
            if (e.Kind is not ("Logon" or "Reconnect")) continue;
            if (Get(e.User) is not { } x) continue;
            x.SignedIn = true;
            if (x.LastSeen is null || e.Time > x.LastSeen)
            {
                x.LastSeen = e.Time;
                if (e.Client.Length > 0) x.Pc = e.Client;
            }
        }

        foreach (var u in RollUps())
        {
            if (Get(u.User) is not { } x) continue;
            x.SignedIn = true;
            if (x.LastSeen is null || u.LastSeen > x.LastSeen) x.LastSeen = u.LastSeen;
            if (x.Pc.Length == 0 && u.Clients.Count > 0) x.Pc = u.Clients[u.Clients.Count - 1];
        }

        foreach (var m in Identity.RemoteDesktopUsers(TimeSpan.FromMilliseconds(1500)))
        {
            if (Get(m.ShortName) is not { } x) continue;
            x.InGroup = true;
            x.SetAccount(m.Account);
        }
        return people;
    }

    /// <summary>At most <paramref name="cap"/> people: those with a rule first, then those signed in now, then by when they were last seen.</summary>
    static List<Person> Pick(Dictionary<string, Person> people, int cap, out List<Person> overflow)
    {
        var ordered = people.Values
            .OrderBy(x => x.Rule is not null ? 0 : x.Session is not null ? 1 : x.SignedIn ? 2 : 3)
            .ThenByDescending(x => x.LastSeen ?? DateTime.MinValue)
            .ThenBy(x => x.Short, StringComparer.OrdinalIgnoreCase)
            .ToList();
        overflow = ordered.Skip(cap).ToList();
        return ordered.Take(cap).ToList();
    }

    /// <summary>One element of "accounts" (§2.3). The rule always has every field, with the defaults for a person without one.</summary>
    static object Entry(Person x)
    {
        var account = AccountOf(x);
        var s = x.Session;
        return new
        {
            id = x.Short.ToLowerInvariant(),
            account,
            user = x.Short,
            isAdmin = Identity.AdminPeek(x.Domain, x.Short) ?? true,     // not known (yet) ⇒ treated as an administrator, like the enforcement does
            now = s is not null,
            pc = s is not null ? s.Client : x.Pc,
            sessionId = s?.Id,
            lastSeen = s is not null ? DateTime.Now : x.LastSeen,
            source = x.Source,
            rule = RuleJson(x.Rule ?? new UserRule { User = x.Short }, account),
        };
    }

    static string AccountOf(Person x) =>
        x.Account.Length > 0 ? x.Account : Identity.KnownAccount(x.Short)?.Account ?? x.Short;

    static object RuleJson(UserRule r, string account) => new
    {
        user = r.User,
        account = string.IsNullOrEmpty(r.Account) ? account : r.Account,
        blocked = r.Blocked,
        copyOut = r.CopyOut,
        pasteIn = r.PasteIn,
        apps = r.Apps,
        mode = r.Mode,
        style = r.Style,
        tiles = r.Tiles,
        openAtSignIn = r.OpenAtSignIn,
        folders = r.Folders,      // FolderShare → { name, path, letter, access, quotaMb }
        hours = r.Hours,          // WorkHours   → { on, days, from, to, warnMinutes }
        pcs = r.Pcs,              // PcList      → { mode, list }
        network = r.Network,      // 2.3: may use the network (false = blocked)
        share = r.Share is null ? null : new { transfer = r.Share.Transfer, print = r.Share.Print, clipboard = r.Share.Clipboard },   // 2.6: null parts follow the server's defaults
        revision = r.Revision,
    };

    static object CatalogJson(WorkspaceApp a) => new { id = a.Id, name = a.Name, path = a.Path, args = a.Args, ini = a.Ini };

    /// <summary>Settings Windows policy keeps changing back: SI Remote's own check plus what the workspace host found.</summary>
    static List<string> Overridden(Policy p)
    {
        var list = new List<string>();
        try { list.AddRange(OverrideWatch.Current(p)); }
        catch (Exception e) { Log.Write($"Remote Desktop policy check failed: {e.Message}"); }
        try
        {
            foreach (var name in Workspace.WorkspaceHost.Overridden ?? Array.Empty<string>())
                if (!string.IsNullOrWhiteSpace(name) && !list.Contains(name)) list.Add(name);
        }
        catch (Exception e) { Log.Write($"workspace policy check failed: {e.Message}"); }
        return list;
    }

    /// <summary>
    /// "People SI Remote already knows about" for the Add a person dialog, at most 20, never anyone already on the list: people beyond the
    /// length of the list, then enabled accounts of this server (not on a domain controller, where that would be the whole domain).
    /// </summary>
    static List<object> Suggestions(Dictionary<string, Person> people, List<Person> overflow)
    {
        var list = new List<object>();
        foreach (var x in overflow)
        {
            if (list.Count >= MaxSuggestions) break;
            var account = x.Account.Length > 0 ? x.Account : x.Short;
            if (x.SignedIn)
            {
                var why = x.LastSeen is DateTime seen ? "Signed in on " + seen.ToString("d MMM", CultureInfo.InvariantCulture) : "Has signed in to this server";
                list.Add(new { account, why, tag = "Has signed in" });
            }
            else if (x.InGroup) list.Add(new { account, why = "Member of Remote Desktop Users", tag = "Remote Desktop Users" });
        }
        if (list.Count >= MaxSuggestions || DomainInfo.Get().Controller) return list;
        try
        {
            foreach (var u in Identity.LocalUsers(500).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (list.Count >= MaxSuggestions) break;
                if (u.Admin || Identity.IsBuiltIn(u.Name) || people.ContainsKey(u.Name)) continue;
                list.Add(new { account = u.Name, why = "Account on this server", tag = "This server" });
            }
        }
        catch (Exception e) { Log.Write($"accounts of this server could not be listed: {e.Message}"); }
        return list;
    }

    /// <summary>People seen in the daily usage files (90 days). Read once, then again in the background when older than 10 minutes.</summary>
    List<Store.UserSummary> RollUps()
    {
        lock (rollGate)
        {
            if (rollUps is not null)
            {
                if (DateTime.UtcNow - rollAt >= TimeSpan.FromMinutes(10) && !rollRefreshing)
                {
                    rollRefreshing = true;
                    _ = Task.Run(() => ReadRollUps());
                }
                return rollUps;
            }
        }
        ReadRollUps();   // the first time: read now (one small file per day)
        lock (rollGate) return rollUps ?? new List<Store.UserSummary>();
    }

    void ReadRollUps()
    {
        List<Store.UserSummary>? list = null;
        try { list = ctx.Store.UsersSummary(90); }
        catch (Exception e) { Problem($"the daily usage files could not be read: {e.Message}"); }
        lock (rollGate)
        {
            if (list is not null || rollUps is null) rollUps = list ?? new List<Store.UserSummary>();
            rollAt = DateTime.UtcNow;
            rollRefreshing = false;
        }
    }

    /// <summary>The sessions now; the last 30-second sample if Windows cannot be asked.</summary>
    List<Native.WtsSession> LiveSessions()
    {
        try { return Native.Sessions(); }
        catch (Exception e)
        {
            Problem($"sessions could not be read: {e.Message}");
            var snap = ctx.Latest();
            if (snap is null) return new List<Native.WtsSession>();
            return snap.Users.Select(u => new Native.WtsSession(u.SessionId, "",
                u.State == "Disconnected" ? Native.ConnectState.Disconnected : Native.ConnectState.Active,
                u.User, u.Domain, u.Client, u.LogonTime, null, null)).ToList();
        }
    }

    /// <summary>The "account" object of §2.3 for one person, as it is now (used in the answer of POST /api/account).</summary>
    object OnePerson(string shortName, string accountHint)
    {
        var p = ctx.Enforcer.Snapshot();
        var x = new Person(shortName) { Rule = p.RuleFor(shortName) };
        x.SetAccount(x.Rule?.Account);
        x.SetAccount(accountHint);
        var sessions = LiveSessions()
            .Where(w => w.User.Equals(shortName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(w => w.State == Native.ConnectState.Active ? 0 : 1)
            .ToList();
        foreach (var s in sessions)
        {
            x.Session ??= s;
            x.SignedIn = true;
            if (s.Domain.Length > 0) x.SetAccount(s.Domain + "\\" + s.User);
        }
        var last = ctx.Store.Logins(90).FirstOrDefault(e => (e.Kind is "Logon" or "Reconnect") && e.User.Equals(shortName, StringComparison.OrdinalIgnoreCase));
        if (last is not null)
        {
            x.SignedIn = true;
            x.LastSeen = last.Time;
            x.Pc = last.Client;
        }
        x.InGroup = Identity.RemoteDesktopUsers(TimeSpan.Zero).Any(m => m.ShortName.Equals(shortName, StringComparison.OrdinalIgnoreCase));
        Identity.WarmAdmins(new[] { (x.Domain, x.Short) }, 1, TimeSpan.FromSeconds(1));
        return Entry(x);
    }

    // ───────── POST /api/account (§2.4) ─────────

    sealed class AccountRequest
    {
        public string? Account { get; set; }
        public bool Remove { get; set; }
        public bool Create { get; set; }
        public UserRule? Rule { get; set; }
    }

    MonitorReply SaveAccount(string body, Caller who)
    {
        var req = MonitorContext.Read<AccountRequest>(body);
        if (req is null) return Fail("The request could not be read.");
        var text = (req.Account ?? "").Trim();
        if (!Identity.LooksValid(text))
            return Fail(req.Create
                ? "Type an account like DOMAIN\\name, or just the name for an account on this server."
                : "That account name is not valid.");

        // Who is meant: a new person must exist (NTAccount → SID); otherwise the short name is what rules are matched by.
        string shortName;
        var account = "";
        if (req.Create || text.Contains('@'))
        {
            var found = Identity.Find(text, TimeSpan.FromSeconds(4), out var unknown);
            if (unknown) return Fail("SI Remote could not check that account right now. Try again in a minute.", 503);
            if (found is { Kind: "group" }) return Fail("That is a group, not a person's account. Add each person with their own account.");
            if (found is not { Kind: "user" or "unknown" }) return Fail("That account was not found on this server or its domain.");
            shortName = found.ShortName;
            account = found.Account;
        }
        else
        {
            shortName = Identity.ShortName(text);
            if (text.Contains('\\')) account = text;
        }
        if (shortName.Length == 0) return Fail("That account name is not valid.");
        if (Identity.IsBuiltIn(shortName))
            return Fail(shortName.Equals("Administrator", StringComparison.OrdinalIgnoreCase)
                ? "The Administrator account always has full access."
                : "That account is built into Windows and cannot be changed here.");

        var current = ctx.Enforcer.Snapshot().RuleFor(shortName);
        if (req.Remove)
        {
            if (current is null) return Ok(new { ok = true });
            var removeError = ctx.Enforcer.Mutate(p =>
            {
                p.Users.RemoveAll(u => u.User.Equals(shortName, StringComparison.OrdinalIgnoreCase));
                return null;
            }, who.Name, $"{shortName}: back to the normal settings (full desktop, no limits)");
            return removeError is null ? Ok(new { ok = true }) : Fail(removeError);
        }

        UserRule rule;
        if (req.Rule is not null) rule = req.Rule;
        else if (!req.Create) return Fail("There is nothing to save.");
        else if (current is not null) return Ok(new { ok = true, account = OnePerson(shortName, account) });   // already added: keep what is set
        else rule = new UserRule { Mode = "workspace" };                                                       // a new person starts as an empty workspace

        // "DOMAIN\name" as Windows writes it: the workspace host needs it for the SID, the workspace file and the administrator check.
        if (account.Length == 0 && current is not null && current.Account.Length > 0) account = current.Account;
        if (account.Length == 0)
        {
            foreach (var s in LiveSessions())
            {
                if (!s.User.Equals(shortName, StringComparison.OrdinalIgnoreCase) || s.Domain.Length == 0) continue;
                account = s.Domain + "\\" + s.User;
                break;
            }
        }

        // Administrators always get the full desktop; a workspace needs to know for sure that the person is not one.
        if (string.Equals((rule.Mode ?? "").Trim(), "workspace", StringComparison.OrdinalIgnoreCase))
        {
            if (account.IndexOf('\\') <= 0)
            {
                var found = Identity.Resolve(shortName, TimeSpan.FromSeconds(3), out var unknown);
                if (found is not null) account = found.Account;
                else if (unknown) return Fail("SI Remote could not check that account right now. Try again in a minute.", 503);
                else return Fail("That account was not found on this server or its domain.");
            }
            var slash = account.IndexOf('\\');
            if (slash <= 0) return Fail("SI Remote could not check that account right now. Try again in a minute.", 503);
            var admin = Identity.AdminState(account[..slash], shortName, TimeSpan.FromSeconds(3), join: true);
            if (admin == true) return Fail("Administrators always get the full desktop.");
            if (admin is null)
            {
                var exists = Identity.Find(account, TimeSpan.FromSeconds(2), out var notSure);
                if (exists is null && !notSure) return Fail("That account was not found on this server or its domain.");
                return Fail("SI Remote could not check whether this account is an administrator. Try again in a minute.", 503);
            }
        }

        var stored = account.IndexOf('\\') > 0 ? account : "";
        var error = ctx.Enforcer.Mutate(p =>
        {
            try
            {
                var problem = AccountChecks.CheckRule(rule, p);
                if (problem is not null) return problem;
                var old = p.RuleFor(shortName);
                rule.User = shortName;
                rule.Account = stored.Length > 0 ? stored : old?.Account ?? "";
                rule.NoClipboard = false;
                if (rule.Share is null && old is not null) rule.Share = old.Share;   // 2.6: a page older than 2.6 sends no "share"; the stored choice stays
                rule.Revision = old?.Revision ?? 0;
                if (rule.WorkspaceSignature() != (old ?? new UserRule()).WorkspaceSignature()) rule.Revision++;   // what the workspace shows changed
                var at = old is null ? -1 : p.Users.IndexOf(old);
                if (at >= 0) p.Users[at] = rule;
                else if (p.Users.Count >= AccountChecks.MaxPeopleWithRules) return "Up to 500 people can have their own settings on one server.";
                else p.Users.Add(rule);
                p.Users.RemoveAll(u => !ReferenceEquals(u, rule) && u.User.Equals(shortName, StringComparison.OrdinalIgnoreCase));
                return null;
            }
            catch (Exception e)
            {
                Log.Write($"settings of {shortName} could not be saved: {e.Message}");
                return "The settings could not be saved. Try again.";
            }
        }, who.Name, AccountChecks.Describe(shortName, rule));
        if (error is not null) return Fail(error);
        return Ok(new { ok = true, account = OnePerson(shortName, stored) });
    }

    // ───────── POST /api/settings (§2.5) ─────────

    MonitorReply SaveSettings(string body, Caller who)
    {
        JsonObject? top = null;
        try
        {
            if (body.Length is > 0 and <= 64_000) top = JsonNode.Parse(body) as JsonObject;
        }
        catch (Exception) { top = null; }
        if (top is null) return Fail("The settings could not be read.");

        // Read everything first; check and apply it inside one Mutate step. Only the keys that are present are replaced.
        string? company = null;
        bool? showNotice = null;
        List<WorkspaceApp>? catalog = null;
        int? copyOut = null, pasteIn = null;
        bool? drives = null, printers = null;
        List<AppLimit>? limits = null;
        bool? chromeSaver = null, edgeSleeping = null, noBackground = null;
        int? chromeSavings = null, edgeTimeout = null;
        int? seatMax = null;
        bool? seatExempt = null, showNetwork = null;
        var parts = new List<string>();
        if ((top.ContainsKey("seats") || top.ContainsKey("network")) && !who.Main)
            return Fail("Only the main administrator can do this.", 403);
        try
        {
            if (top.TryGetPropertyValue("seats", out var seatNode))
            {
                if (seatNode is not JsonObject seats) return Fail("The number of people must be between 0 and 1000.");
                if (seats.TryGetPropertyValue("max", out var m1))
                {
                    int maxPeople;
                    try { maxPeople = AsInt(m1); }
                    catch (FormatException) { return Fail("The number of people must be between 0 and 1000."); }
                    if (maxPeople < 0 || maxPeople > 1000) return Fail("The number of people must be between 0 and 1000.");
                    seatMax = maxPeople;
                }
                if (seats.TryGetPropertyValue("exemptAdmins", out var m2)) seatExempt = AsBool(m2);
                parts.Add(seatMax is int sm0 ? (sm0 > 0 ? "people at one time: " + sm0.ToString(CultureInfo.InvariantCulture) : "no limit on people") : "administrators and the limit on people");
            }
            if (top.TryGetPropertyValue("network", out var netNode))
            {
                if (netNode is not JsonObject net) throw new FormatException("network");
                if (net.TryGetPropertyValue("visible", out var v1)) showNetwork = AsBool(v1);
                if (showNetwork is bool sn0) parts.Add(sn0 ? "Network page switched on" : "Network page switched off");
            }
            if (top.TryGetPropertyValue("workspace", out var wsNode))
            {
                if (wsNode is not JsonObject ws) throw new FormatException("workspace");
                if (ws.TryGetPropertyValue("company", out var n1)) company = AsText(n1);
                if (ws.TryGetPropertyValue("showNotice", out var n2)) showNotice = AsBool(n2);
                if (ws.TryGetPropertyValue("catalog", out var n3))
                    catalog = n3 is null ? new List<WorkspaceApp>() : JsonSerializer.Deserialize<List<WorkspaceApp>>(n3, MonitorContext.Json) ?? new List<WorkspaceApp>();
                parts.Add("workspace");
            }
            if (top.TryGetPropertyValue("redirection", out var rdNode))
            {
                if (rdNode is not JsonObject rd) throw new FormatException("redirection");
                if (rd.TryGetPropertyValue("copyOut", out var n1)) copyOut = AsInt(n1);
                if (rd.TryGetPropertyValue("pasteIn", out var n2)) pasteIn = AsInt(n2);
                if (rd.TryGetPropertyValue("drives", out var n3)) drives = AsBool(n3);
                if (rd.TryGetPropertyValue("printers", out var n4)) printers = AsBool(n4);
                parts.Add("copy, paste and devices");
            }
            if (top.TryGetPropertyValue("limits", out var lmNode))
            {
                limits = lmNode is null ? new List<AppLimit>() : JsonSerializer.Deserialize<List<AppLimit>>(lmNode, MonitorContext.Json) ?? new List<AppLimit>();
                parts.Add("program limits");
            }
            if (top.TryGetPropertyValue("browsers", out var brNode))
            {
                if (brNode is not JsonObject br) throw new FormatException("browsers");
                if (br.TryGetPropertyValue("chromeMemorySaver", out var n1)) chromeSaver = AsBool(n1);
                if (br.TryGetPropertyValue("chromeSavings", out var n2)) chromeSavings = AsInt(n2);
                if (br.TryGetPropertyValue("edgeSleepingTabs", out var n3)) edgeSleeping = AsBool(n3);
                if (br.TryGetPropertyValue("edgeTimeoutSeconds", out var n4)) edgeTimeout = AsInt(n4);
                if (br.TryGetPropertyValue("noBackgroundApps", out var n5)) noBackground = AsBool(n5);
                parts.Add("browser memory");
            }
        }
        catch (Exception) { return Fail("The settings could not be read."); }
        if (parts.Count == 0) return Ok(new { ok = true });

        var error = ctx.Enforcer.Mutate(p =>
        {
            try
            {
                if (seatMax is int sm) p.Seats.Max = sm;
                if (seatExempt is bool se) p.Seats.ExemptAdmins = se;
                if (showNetwork is bool sn) p.Security.ShowNetwork = sn;
                var before = p.Workspace.Catalog;
                if (catalog is not null)
                {
                    var problem = AccountChecks.CheckCatalog(catalog, before);
                    if (problem is not null) return problem;
                }
                var everyone = false;   // something every workspace shows changed (heading, notice line)
                if (company is not null)
                {
                    var c = AccountChecks.Clean(company, 200);
                    if (c.Length > 60) return "The company name can be up to 60 characters.";
                    if (c != p.Workspace.Company) { p.Workspace.Company = c; everyone = true; }
                }
                if (showNotice is bool notice && notice != p.Workspace.ShowNotice) { p.Workspace.ShowNotice = notice; everyone = true; }
                if (catalog is not null) p.Workspace.Catalog = catalog;
                BumpRevisions(p, before, catalog, everyone);

                if (copyOut is int co) p.Redirection.CopyOut = co;
                if (pasteIn is int pi) p.Redirection.PasteIn = pi;
                if (drives is bool dr) p.Redirection.Drives = dr;
                if (printers is bool pr) p.Redirection.Printers = pr;

                if (limits is not null)
                {
                    var list = limits.Where(a => a is not null).ToList();
                    foreach (var a in list) a.Exempt = null;
                    p.Apps = list;   // Enforcer.Validate checks them as in 1.5
                }

                if (chromeSaver is bool b1) p.Browsers.ChromeMemorySaver = b1;
                if (chromeSavings is int b2) p.Browsers.ChromeSavings = b2;
                if (edgeSleeping is bool b3) p.Browsers.EdgeSleepingTabs = b3;
                if (edgeTimeout is int b4) p.Browsers.EdgeTimeoutSeconds = b4;
                if (noBackground is bool b5) p.Browsers.NoBackgroundApps = b5;
                return null;
            }
            catch (Exception e)
            {
                Log.Write($"server settings could not be changed: {e.Message}");
                return "The settings could not be changed. Try again.";
            }
        }, who.Name, "Settings for everyone changed: " + string.Join(", ", parts));
        return error is null ? Ok(new { ok = true }) : Fail(error);
    }

    /// <summary>
    /// Keeps every person's tiles in step with the program list and raises the revision of everyone whose workspace looks different now:
    /// a removed program leaves their tiles (and "open at sign-in"), a changed program counts for the people who have it, and a new
    /// heading or notice line counts for every workspace person.
    /// </summary>
    static void BumpRevisions(Policy p, List<WorkspaceApp> before, List<WorkspaceApp>? after, bool everyone)
    {
        HashSet<string>? offered = null;
        var changed = new HashSet<string>(StringComparer.Ordinal);
        if (after is not null)
        {
            offered = after.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
            var old = before.Where(a => a is not null).GroupBy(a => a.Id ?? "", StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var a in after)
                if (old.TryGetValue(a.Id, out var o) && (o.Name != a.Name || o.Path != a.Path || o.Args != a.Args || o.Ini != a.Ini)) changed.Add(a.Id);
        }
        foreach (var u in p.Users)
        {
            var signature = u.WorkspaceSignature();
            if (offered is not null)
            {
                u.Tiles = u.Tiles.Where(offered.Contains).ToList();
                if (u.OpenAtSignIn.Length > 0 && !u.Tiles.Contains(u.OpenAtSignIn)) u.OpenAtSignIn = "";
            }
            if (u.WorkspaceSignature() != signature || u.Tiles.Any(changed.Contains) || (everyone && u.Mode == "workspace")) u.Revision++;
        }
    }

    static bool AsBool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : throw new FormatException("not true or false");
    static int AsInt(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : throw new FormatException("not a whole number");
    static string AsText(JsonNode? n) => n is null ? "" : n is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new FormatException("not text");

    // ───────── GET /api/apps (§2.6) ─────────

    MonitorReply Apps()
    {
        var found = AppCatalog.Get(TimeSpan.FromSeconds(10));
        var catalog = ctx.Enforcer.Snapshot().Workspace.Catalog;
        // A program already offered keeps its id; no other program may take an id that is in use.
        var idByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in catalog) idByPath.TryAdd(a.Path ?? "", a.Id);
        var taken = catalog.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var apps = new List<object>();
        foreach (var a in found)
        {
            if (!idByPath.TryGetValue(a.Path, out var id))
            {
                id = a.Id;
                for (var n = 2; taken.Contains(id) || used.Contains(id); n++) id = AppCatalog.WithSuffix(a.Id, n);
            }
            used.Add(id);
            apps.Add(new { id, name = a.Name, sub = a.Sub, path = a.Path, args = a.Args, ini = a.Ini });
        }
        return Ok(new { apps });
    }

    // ───────── GET /api/browse (§2.6) ─────────

    MonitorReply Browse(string? raw)
    {
        var drives = FixedDrives();
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return Ok(new { path = "", parent = (string?)null, drives, entries = new List<object>() });
        if (text.Length > 240 || !AccountChecks.IsLocalPath(text)) return Fail("That is not a folder on this server.");
        string full;
        try { full = Path.GetFullPath(text); }
        catch (Exception) { return Fail("That is not a folder on this server."); }
        if (full.Length > 3) full = full.TrimEnd('\\');
        if (!AccountChecks.IsLocalPath(full)) return Fail("That is not a folder on this server.");
        if (AccountChecks.IsProtected(full, false, out var why)) return Fail(why, 403);
        if (!Directory.Exists(full)) return Fail("That folder was not found on this server.", 404);
        if (AccountChecks.HasLink(full)) return Fail("That folder is a link to another place, so it is not opened here.", 403);

        var names = new List<string>();
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false, IgnoreInaccessible = true, ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,   // links to other places are not offered
            };
            foreach (var dir in Directory.EnumerateDirectories(full, "*", options))
            {
                var name = Path.GetFileName(dir);
                if (name.Length == 0 || AccountChecks.IsProtected(Path.Combine(full, name), false, out _)) continue;
                names.Add(name);
                if (names.Count >= 5000) break;
            }
        }
        catch (UnauthorizedAccessException) { return Fail("SI Remote is not allowed to open that folder.", 403); }
        catch (IOException) { return Fail("That folder could not be read.", 409); }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        var entries = names.Take(500).Select(n => new { name = n, path = Path.Combine(full, n) }).ToList();
        var parent = full.Length > 3 ? Path.GetDirectoryName(full) : null;
        return Ok(new { path = full, parent, drives, entries });
    }

    /// <summary>The fixed drives of this server, e.g. { path: "C:\", label: "Windows" }.</summary>
    static List<object> FixedDrives()
    {
        var list = new List<object>();
        try
        {
            var system = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "";
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    var label = "";
                    try { label = (d.VolumeLabel ?? "").Trim(); }
                    catch (Exception) { /* no label */ }
                    if (label.Length == 0) label = d.Name.Equals(system, StringComparison.OrdinalIgnoreCase) ? "Windows" : "Local disk";
                    list.Add(new { path = d.Name, label });
                }
                catch (Exception) { /* a drive that cannot be read is left out */ }
            }
        }
        catch (Exception e) { Log.Write($"drives could not be listed: {e.Message}"); }
        return list;
    }

    // ───────── POST /api/session (§2.7) ─────────

    sealed class SessionRequest
    {
        public string? Action { get; set; }
        public int SessionId { get; set; }
        public string? User { get; set; }
        public string? Text { get; set; }
        public string? Reason { get; set; }
    }

    MonitorReply SessionAction(string body, Caller who)
    {
        var req = MonitorContext.Read<SessionRequest>(body);
        if (req is null) return Fail("The request could not be read.");
        var action = (req.Action ?? "").Trim().ToLowerInvariant();
        if (action is not ("message" or "disconnect" or "signout" or "signoff")) return Fail("Unknown action.");
        var user = Identity.ShortName(req.User ?? "");
        if (!Identity.LooksValid(user)) return Fail("Choose a person first.");
        if (req.SessionId < 1) return Fail("That session cannot be changed from here.");

        // The session must still be this person's (session numbers are reused) and never the one this monitor runs in.
        var s = Native.Sessions().FirstOrDefault(x => x.Id == req.SessionId);
        if (s is null || !s.User.Equals(user, StringComparison.OrdinalIgnoreCase))
            return Fail($"{user} is no longer signed in on that session. Refresh the page.", 409);
        int own;
        using (var me = System.Diagnostics.Process.GetCurrentProcess()) own = me.SessionId;
        if (s.Id == own) return Fail("That session cannot be changed from here.");
        if (action != "message" && IsCallersOwn(who, s))
            return Fail("You cannot sign out or disconnect the account you are using now.");

        var whom = s.Client.Length > 0 ? $"{user} on {s.Client} (session {s.Id})" : $"{user} (session {s.Id})";
        switch (action)
        {
            case "message":
            {
                var text = AccountChecks.CleanMessage(req.Text);
                if (text.Length == 0) return Fail("Type a message first.");
                if (text.Length > 300) return Fail("A message can be up to 300 characters.");
                if (s.State == Native.ConnectState.Disconnected) return Fail(Unreachable, 409);
                var p = ctx.Enforcer.Snapshot();
                var company = string.IsNullOrWhiteSpace(p.Workspace.Company) ? ctx.Config.Label : p.Workspace.Company.Trim();
                var shown = false;
                try { shown = Workspace.Notices.Message(s.Id, text, company); }
                catch (Exception e) { Log.Write($"message notice failed: {e.Message}"); }
                if (!shown)   // the plain Windows message box, as SI Remote 1.5 did it
                    shown = SessionTools.ShowMessage(s.Id, "Message from your administrator",
                        text + "\n\n" + company + "  ·  " + DateTime.Now.ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant());
                if (!shown) return Fail(Unreachable, 409);
                ctx.Enforcer.Event(who.Name, "Session", "Message sent", $"{whom}: {OneLine(text, 120)}");
                return Ok(new { ok = true, message = $"Message sent to {user}." });
            }
            case "disconnect":
            {
                if (s.State == Native.ConnectState.Disconnected) return Ok(new { ok = true, message = $"{user} is already disconnected." });
                if (!SessionTools.Disconnect(s.Id)) return Fail("Windows did not disconnect that session. Try again.", 409);
                ctx.Enforcer.Event(who.Name, "Session", "Disconnected", whom);
                return Ok(new { ok = true, message = $"{user} was disconnected. Their programs keep running." });
            }
            case "signout":
            {
                var reason = string.Equals((req.Reason ?? "").Trim(), "access", StringComparison.OrdinalIgnoreCase) ? "access" : "admin";
                if (s.State == Native.ConnectState.Disconnected)
                {
                    // Nobody can see a warning: sign them out at once (their programs close, as they would after the warning).
                    if (!SessionTools.LogOff(s.Id)) return Fail("Windows did not sign that session out. Try again.", 409);
                    ctx.Enforcer.Event(who.Name, "Session", "Signed out", $"{whom}, not connected, so at once");
                    return Ok(new { ok = true, message = $"{user} was not connected, so they were signed out at once." });
                }
                var warned = false;
                try { warned = Workspace.Notices.SignOutWarning(s.Id, 60, reason); }
                catch (Exception e) { Log.Write($"sign-out notice failed: {e.Message}"); }
                if (!warned)
                {
                    // The notice window could not be shown: a plain Windows message, and this monitor signs them out after the 60 seconds itself.
                    var title = reason == "access" ? "Your access has changed" : "You are being signed out";
                    var words = reason == "access"
                        ? "Your administrator changed what you can use. You will be signed out in 60 seconds so the change can apply. Save your work now."
                        : "Your administrator is signing you out in 60 seconds. Save your work now.";
                    SessionTools.ShowMessage(s.Id, title, words);
                    ScheduleLogOff(s, 60);
                }
                ctx.Enforcer.Event(who.Name, "Session", "Signed out", $"{whom}, after a 60-second warning" + (reason == "access" ? " (access changed)" : ""));
                return Ok(new { ok = true, message = $"{user} gets a 60-second warning, then is signed out." });
            }
            case "signoff":
            {
                if (!SessionTools.LogOff(s.Id)) return Fail("Windows did not sign that session out. Try again.", 409);
                ctx.Enforcer.Event(who.Name, "Session", "Signed off", whom);
                return Ok(new { ok = true, message = $"{user} was signed off." });
            }
            default:
                return Fail("Unknown action.");
        }
    }

    // ───────── 2.6: POST /api/accounts/bulk — disable or enable everyone at once ─────────

    /// <summary>
    /// What "Disable all users" did, in <c>harden\bulk-disable.json</c>: whose rules it switched to Blocked and which rules it had to create for people who had
    /// none (those are removed again by "Enable all" when nothing else was set on them meanwhile).
    /// </summary>
    sealed class BulkRecord
    {
        public string At { get; set; } = "";
        public string By { get; set; } = "";
        public List<string> Names { get; set; } = new();
        public List<string> Created { get; set; } = new();
    }

    const string BulkFile = "bulk-disable.json";

    sealed class BulkRequest
    {
        public string? Action { get; set; }
        public string? Scope { get; set; }
    }

    /// <summary>
    /// <c>{action:"disable"|"enable", scope:"all"}</c>, the main administrator only. A disabled person is modelled the way one person is disabled by hand:
    /// their rule gets <see cref="UserRule.Blocked"/>, so the enforcer signs them out within seconds and refuses them until it is cleared; the Windows account
    /// itself is not touched. Administrators, Windows' own accounts, people whose administrator check has no answer yet, and (in the server's own window)
    /// the administrator's own account are left alone. "enable" clears Blocked on every rule and drops the rules "disable" created when nothing else is set on them.
    /// </summary>
    MonitorReply Bulk(string body, Caller who)
    {
        if (!who.Main) return Fail("Only the main administrator can do this.", 403);
        var req = MonitorContext.Read<BulkRequest>(body);
        if (req is null) return Fail("The request could not be read.");
        var action = (req.Action ?? "").Trim().ToLowerInvariant();
        if (action is not ("disable" or "enable")) return Fail("Choose Disable all users or Enable all.");
        if (!string.IsNullOrEmpty(req.Scope) && req.Scope != "all") return Fail("Only scope \"all\" is supported.");

        var p = ctx.Enforcer.Snapshot();
        var people = Pick(Collect(p), AccountChecks.MaxPeopleWithRules, out _);
        // Everyone needs an administrator answer: a check that has none within a few seconds is skipped (never disabled by mistake).
        Identity.WarmAdmins(people.Select(x => (DomainOf(x), x.Short)), AccountChecks.MaxPeopleWithRules, TimeSpan.FromSeconds(4));
        int admins = 0, unknown = 0;
        var targets = new List<Person>();
        var mine = who.Via == "local" ? Identity.ShortName(who.Name ?? "") : "";
        foreach (var x in people)
        {
            if (mine.Length > 0 && x.Short.Equals(mine, StringComparison.OrdinalIgnoreCase)) { admins++; continue; }
            var admin = Identity.AdminState(DomainOf(x), x.Short, TimeSpan.Zero);
            if (admin == true) { admins++; continue; }
            if (admin is null && action == "disable") { unknown++; continue; }
            targets.Add(x);
        }

        var changed = 0;
        var created = new List<string>();
        string? error;
        if (action == "disable")
        {
            var names = new List<string>();
            error = ctx.Enforcer.Mutate(q =>
            {
                foreach (var x in targets)
                {
                    var r = q.RuleFor(x.Short);
                    if (r is null)
                    {
                        if (q.Users.Count >= AccountChecks.MaxPeopleWithRules) return "Up to 500 people can have their own settings on one server.";
                        r = new UserRule { User = x.Short, Account = AccountOf(x) == x.Short ? "" : AccountOf(x) };
                        q.Users.Add(r);
                        created.Add(x.Short);
                    }
                    if (!r.Blocked) { r.Blocked = true; changed++; }
                    names.Add(x.Short);
                }
                return null;
            }, who.Name, $"Disable all users: {targets.Count} people blocked" + (admins > 0 ? $", {admins} administrators left alone" : "") + (unknown > 0 ? $", {unknown} not checked" : ""));
            if (error is null)
            {
                try
                {
                    var old = HardenStore.ReadJson<BulkRecord>(BulkFile);
                    var rec = new BulkRecord { At = HardenStore.Now(), By = who.Name, Names = names, Created = (old?.Created ?? new()).Union(created, StringComparer.OrdinalIgnoreCase).ToList() };
                    HardenStore.WriteJson(BulkFile, rec);
                }
                catch (Exception e) { Log.Write($"bulk disable: the record could not be written: {e.Message}"); }
            }
        }
        else
        {
            var rec = HardenStore.ReadJson<BulkRecord>(BulkFile);
            error = ctx.Enforcer.Mutate(q =>
            {
                foreach (var r in q.Users)
                {
                    var t = targets.FirstOrDefault(x => x.Short.Equals(r.User, StringComparison.OrdinalIgnoreCase));
                    if (t is null && Identity.AdminState(r.Account.Contains('\\') ? r.Account[..r.Account.IndexOf('\\')] : Environment.MachineName, r.User, TimeSpan.Zero) == true) continue;
                    if (r.Blocked) { r.Blocked = false; changed++; }
                }
                if (rec is not null)
                    q.Users.RemoveAll(r => rec.Created.Contains(r.User, StringComparer.OrdinalIgnoreCase) && r.IsDefault());
                return null;
            }, who.Name, "Enable all: every blocked person may sign in again");
            if (error is null) HardenStore.DeleteFile(BulkFile);
        }
        if (error is not null) return Fail(error);

        var message = action == "disable"
            ? (changed == 0 ? "Nobody needed disabling." : $"{People(changed)} disabled. They are signed out now and cannot sign in until you enable them again.")
              + (admins > 0 ? $" {Admins(admins)} left alone." : "") + (unknown > 0 ? $" {People(unknown)} skipped: SI Remote could not check whether they are administrators." : "")
            : (changed == 0 ? "Nobody was disabled." : $"{People(changed)} enabled. They can sign in again.");
        try { ctx.Enforcer.Event(who.Name, "Users", action == "disable" ? "Everyone disabled" : "Everyone enabled", message); }
        catch { /* the activity list is a convenience */ }
        return Ok(new { ok = true, action, changed, admins, unknown, total = people.Count, message });
    }

    static string DomainOf(Person x) => x.Domain.Length > 0 ? x.Domain : Environment.MachineName;
    static string People(int n) => n == 1 ? "1 person" : $"{n} people";
    static string Admins(int n) => n == 1 ? "1 administrator" : $"{n} administrators";

    /// <summary>True when an admin using the dashboard on this server acts on a session of their own Windows account.</summary>
    static bool IsCallersOwn(Caller who, Native.WtsSession s)
    {
        if (who.Via != "local") return false;   // through the portal the caller is an e-mail address, not a Windows account
        var name = who.Name ?? "";
        if (!Identity.ShortName(name).Equals(s.User, StringComparison.OrdinalIgnoreCase)) return false;
        var slash = name.IndexOf('\\');
        return slash <= 0 || s.Domain.Length == 0 || name[..slash].Equals(s.Domain, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Signs the session out after <paramref name="seconds"/> (+5) unless it ended or is another session by then (same number, different logon).</summary>
    static void ScheduleLogOff(Native.WtsSession s, int seconds)
    {
        var id = s.Id;
        var logon = s.LogonTime;
        var user = s.User;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds + 5));
                var now = Native.Sessions().FirstOrDefault(x => x.Id == id);
                if (now is null || !now.User.Equals(user, StringComparison.OrdinalIgnoreCase) || now.LogonTime != logon) return;
                if (SessionTools.LogOff(id)) Log.Write($"{user} (session {id}) was signed out after the warning");
            }
            catch (Exception e) { Log.Write($"signing out {user} after the warning failed: {e.Message}"); }
        });
    }

    static string OneLine(string text, int max)
    {
        var line = text.Replace('\n', ' ');
        return line.Length > max ? line[..max] + "…" : line;
    }

    void Problem(string message)
    {
        if (message == lastProblem) return;
        lastProblem = message;
        Log.Write(message);
    }
}
