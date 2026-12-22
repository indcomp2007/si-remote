using System.Collections.Specialized;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;

namespace SIRemote.Monitor;

/// <summary>An answer to a dashboard request: from a browser on this server, through the private address, or relayed from the web portal or phone app.</summary>
internal sealed record MonitorReply(int Status, string Type, string Body, string? Disposition = null)
{
    public const string JsonType = "application/json; charset=utf-8";
    public const string TextType = "text/plain; charset=utf-8";
    public const string CsvType = "text/csv; charset=utf-8";
    public const string HtmlType = "text/html; charset=utf-8";
}

/// <summary>Who is asking: their name, "super" or "admin" (2.3: "pc" for a PC's pre-check, relay only), and how they arrived ("access", "local" or "relay").</summary>
internal sealed record Caller(string Name, string Role, string Via)
{
    /// <summary>
    /// 2.5: may change this server's own settings (ransomware shield, program block, smooth display, wrong-password guard, one session per person,
    /// backups, Windows users, the Network page, seats …): the main administrator through the service, or a Windows administrator in the
    /// server's own window (<see cref="Via"/> "local" — they own the machine anyway). Settings that live in the cloud service are not reached
    /// through the monitor at all, so the local window gets nothing of those.
    /// </summary>
    public bool Main => Role == "super" || Via == "local";
}

/// <summary>Windows service: samples every 30 s, keeps roll-ups, serves the dashboard on 127.0.0.1 and answers dashboard requests relayed from the SI Remote service.</summary>
internal sealed class MonitorService : ServiceBase
{
    readonly CancellationTokenSource stop = new();
    readonly LocalSessions localSessions = new();
    Task? sampler, server, relaying;
    HttpListener? listener;
    Store? store;
    Enforcer? enforcer;
    Agent? agent;
    Task? enforcing;
    volatile Snapshot? latest;
    MonitorContext? ctx;
    readonly List<IApiModule> modules = new();

    public MonitorService()
    {
        ServiceName = MonitorInstaller.ServiceName;
        CanStop = true;
        CanShutdown = true;
    }

    protected override void OnStart(string[] args)
    {
        Log.FilePath = Path.Combine(ServerConfig.DataDir, "monitor.log");
        var cfg = ServerConfig.Load() ?? throw new InvalidOperationException("SI Remote server settings are missing; run Server Setup again.");
        Log.Write($"monitor {AppInfo.Version} starting on 127.0.0.1:{cfg.MonitorPort}");
        store = new Store();
        enforcer = new Enforcer();
        agent = new Agent(cfg);
        CountryList.ServiceBase = cfg.ProvisionBase;   // 4.14: country lists from the service when ipdeny.com cannot be reached
        ctx = new MonitorContext(cfg, store, enforcer, agent, () => latest);
        // 1.6 API modules. Each one answers its own routes (/api/network …, /api/accounts …, /api/security …) and may work in the background.
        modules.Add(new NetworkApi(ctx));
        modules.Add(new AccountsApi(ctx));
        modules.Add(new SecurityApi(ctx));
        modules.Add(new FindApi(ctx));       // 4.17: the Find box (where an address is blocked, where a user is held)
        modules.Add(new WinUsersApi(ctx));   // 1.9: Windows users and password rules
        modules.Add(new BackupApi(ctx));     // 1.9: scheduled backups (also IBackground: its scheduler starts below)
        modules.Add(new TuningApi(ctx));     // 2.1: Smooth display (Remote Desktop policy values; also IBackground: writes a lost value again at start)
        modules.Add(new RansomApi(ctx));     // 2.1: ransomware shield (also IBackground: watches folders while switched on)
        modules.Add(new QuotaApi(ctx));      // 2.2: folder quota (also IBackground: measures the folders, alerts, full-folder rules)
        modules.Add(new HardenApi(ctx));     // 2.1: program block, country filter, blocked addresses (also IBackground)
        modules.Add(new DirectApi(ctx));     // 2.0: direct link (also IBackground: reports to the SI Remote service, keeps the allow-list and the firewall rule)
        modules.Add(new AuthCheckApi(ctx));  // 2.3: password pre-check for tunnel PCs (relay, role "pc" only; also IBackground: BruteGuard's alerts, event 4625, lockout policy)
        modules.Add(new UpdateAgent(ctx));   // 2.4: fetches the ServerSetup the service offers and installs it in the night window (no routes; IBackground)
        modules.Add(new ShotsApi(ctx));      // 2.6 DEVICE: serves the screenshots (relay), pulls a tunnel PC's uploads at the heartbeat, 30-day cleanup (IBackground)
        modules.Add(new MessageApi(ctx));    // 2.6 (MSG): a message to everyone, one person or one session (/api/message)
        modules.Add(new PowerApi(ctx));      // 2.6 (ADMIN): shut down, restart, sign everyone out (/api/power)
        modules.Add(new AppsApi(ctx));      // 2.6 RAPP: published apps (/api/remoteapps; also IBackground: writes a lost registry key again at start)
        modules.Add(new ShareApi(ctx));      // 2.6 (FILES+PRINT): sharing defaults — files, printing, copy and paste (/api/share)
        modules.Add(new ProcessesApi(ctx));  // 2.9: memory by program, closing a program (/api/processes, /api/process), the browser rules check
        modules.Add(new HistoryApi(ctx));    // 2.9: browser history of every person, kept 90 days (/api/history; also IBackground: reads it every 10 minutes)
        foreach (var m in modules) if (m is IBackground b) b.Start(stop.Token);
        sampler = Task.Run(() => SampleLoop(cfg));
        enforcing = Task.Run(EnforceLoop);
        listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{cfg.MonitorPort}/");
        listener.Prefixes.Add($"http://localhost:{cfg.MonitorPort}/");
        listener.Start();
        server = Task.Run(() => ServeLoop(cfg));
        relaying = Task.Run(() => RelayLoop(cfg));
        if (agent.CanTalk) SharedBlocks.Start(agent, stop.Token);   // 4.13: shared attacker blocks, sent and fetched at once
    }

    protected override void OnStop()
    {
        stop.Cancel();
        try { listener?.Stop(); } catch { }
        try { Task.WaitAll(new[] { sampler, server, enforcing, relaying }.Where(t => t is not null).ToArray()!, 5000); } catch { }
        store?.Flush();
        Log.Write("monitor stopped");
    }

    protected override void OnShutdown() => OnStop();

    async Task SampleLoop(ServerConfig cfg)
    {
        var collector = new Collector();
        collector.Sample(cfg.Label); // prime CPU counters
        var lastEvents = DateTime.MinValue;
        var lastReport = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(Store.SampleSeconds), stop.Token); } catch (OperationCanceledException) { break; }
            try
            {
                var s = collector.Sample(cfg.Label);
                latest = s;
                store!.Add(s);
                if ((DateTime.Now - lastEvents).TotalSeconds >= 60)
                {
                    store.ReadEvents(s.Users);
                    lastEvents = DateTime.Now;
                }
                if ((DateTime.Now - lastReport).TotalMinutes >= 5 || ctx!.Alerts.Pending || RemoteApps.NeedsReport || ctx.ReportSoon)
                {
                    lastReport = DateTime.Now;
                    ctx.ReportSoon = false;   // 2.6 (FILES+PRINT): a module asked for this report
                    var today = store.Logins(1, int.MaxValue).Where(e => e.Time.Date == DateTime.Today).ToList();
                    var alerts = ctx!.Alerts.Drain(5);
                    var attackers = SharedBlocks.FastWorks ? null : SharedBlocks.Report();   // 4.13: through the heartbeat only while the quick route is not there   // 4.13: own attacker blocks for the account-wide list, unblocks "on all servers", conflicts
                    var ok = await agent!.ReportAsync(new
                    {
                        version = AppInfo.Version,
                        cpu = s.Server.Cpu, mem = s.Server.MemPct,
                        users = s.Users.Count, active = s.Users.Count(Store.IsActive),
                        disk = s.Server.Disks.Count == 0 ? 0 : s.Server.Disks.Max(x => x.UsedPct),
                        failedToday = today.Count(e => e.Kind == "Failed"),
                        uptimeHours = Math.Round(s.Server.UptimeSeconds / 3600.0, 1),
                        port = ctx.PortState, link = ctx.LinkState, own = ctx.Own,
                        alerts = alerts,
                        mesh = MeshHelp.Report(),   // 4.7: { node, group } of the Remote help agent, or null
                        alertTo = enforcer!.Snapshot().Security.Mail.To,   // 4.6: where this server's e-mails go (empty = the admins)
                        blocked = BadIps.SharedReport(),   // 2.3: the addresses this server blocked by itself, for the other servers of the account
                        share = enforcer!.Snapshot().ShareDefaults().ToJson(),   // 2.6 (FILES+PRINT): the sharing defaults every PC of this server gets in its check-in answer
                        apps = RemoteApps.ForHeartbeat(),   // 2.6 RAPP: the published apps (null = unchanged since the last accepted report)
                        upd = UpdateAgent.Report(),   // 2.7: { state, version } of the update this monitor works on, or null (Console → Program versions)
                        fwOff = FirewallOn.OffNow(),
                        attackers,   // 4.13: Windows Firewall off for a profile in use (the console marks the server)
                        accounts = AccountCount.Get(),   // 2.9: { total, enabled, disabled, admins } Windows accounts, for "users committed"
                        foreignLocal = ForeignAllow.MigrationReport(enforcer!.Snapshot().Port.AllowFrom),   // 4.10: once: this server's own foreign allowed addresses, for the account's common list
                    });
                    if (!ok && alerts.Count > 0) ctx.Alerts.Return(alerts);   // try again with the next report
                    if (ok && agent.Shared is { } shared) BadIps.ApplyShared(ctx, shared);   // 2.3: block here what the other servers blocked
                    if (ok) ForeignAllow.Apply(agent.ForeignAllowList);
                    if (ok && attackers is not null) SharedBlocks.Reported(attackers);   // 4.10: the account's common list of addresses allowed abroad
                    if (ok) RemoteApps.Reported(agent.AppsRev);   // 2.6 RAPP: the list goes again when the service holds another revision
                }
            }
            catch (Exception e) { Log.Write($"sample failed: {e}"); }
        }
    }

    async Task EnforceLoop()
    {
        while (!stop.IsCancellationRequested)
        {
            try { enforcer!.Tick(); }
            catch (Exception e) { Log.Write($"rules check failed: {e.Message}"); }
            try { await Task.Delay(2000, stop.Token); } catch (OperationCanceledException) { break; }
        }
    }

    // ───────── Requests relayed from the web portal and the phone app ─────────

    /// <summary>
    /// Asks the SI Remote service every few seconds whether an admin is waiting for dashboard data, answers each request,
    /// and sends the answer back. The service says how soon to ask again: slowly when nobody is looking, quickly while an admin is.
    /// </summary>
    async Task RelayLoop(ServerConfig cfg)
    {
        if (!agent!.CanTalk) { Log.Write("remote management is off: this server has no agent secret"); return; }
        var failures = 0;
        var wait = 5;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var poll = await agent.PollAsync(stop.Token);
                if (poll is null)
                {
                    failures++;
                    wait = Math.Min(120, 10 * failures);
                }
                else
                {
                    failures = 0;
                    wait = Math.Clamp(poll.Next, 1, 300);
                    if (poll.Report && ctx is not null) ctx.ReportSoon = true;
                    SharedBlocks.Noticed(poll.AttRev, poll.AttEpoch);   // 4.13: the account-wide attacker list changed: fetched within about a second   // 2.7: "Update now" waits in the heartbeat answer
                    foreach (var r in poll.Reqs ?? new List<RelayRequest>()) _ = Task.Run(() => Answer(r, cfg));
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) { Log.Write($"remote requests: {e.Message}"); wait = 30; }
            try { await Task.Delay(TimeSpan.FromSeconds(wait), stop.Token); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// The SI Remote service has already checked who the admin is and which servers they may use; only "super" and "admin" are accepted.
    /// 2.3: the role "pc" (a PC the service has authenticated) may reach exactly one route, POST /api/authcheck.
    /// </summary>
    async Task Answer(RelayRequest r, ServerConfig cfg)
    {
        MonitorReply reply;
        try
        {
            var role = (r.Role is "super" or "admin") ? r.Role : null;
            var name = CleanName(r.Who);
            if (r.Role == "pc")
            {
                role = r.Method == "POST" && r.Path == "/api/authcheck" ? "pc" : null;
                if (name.Length == 0) name = "pc";
            }
            if (role is null || name.Length == 0)
                reply = new MonitorReply(403, MonitorReply.TextType, "Forbidden.");
            else
                reply = Route(r.Method, r.Path, HttpUtility.ParseQueryString(r.Query ?? ""), r.Body ?? "", new Caller(name, role, "relay"), cfg);
        }
        catch (Exception e)
        {
            Log.Write($"remote request failed: {e.Message}");
            reply = new MonitorReply(500, MonitorReply.TextType, "Server error");
        }
        await agent!.SendResultAsync(r.Id, reply);
    }

    static string CleanName(string? s)
    {
        var clean = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > 120 ? clean[..120] : clean;
    }

    // ───────── HTTP on this server ─────────

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    async Task ServeLoop(ServerConfig cfg)
    {
        AccessJwt? access = cfg.AccessTeam.Length > 0 && cfg.MonitorAud.Length > 0 ? new AccessJwt(cfg.AccessTeam, cfg.MonitorAud) : null;
        if (access is null) Log.Write("company sign-in is not configured: requests through the private address will be refused");
        while (!stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener!.GetContextAsync(); }
            catch when (stop.IsCancellationRequested) { break; }
            catch (Exception e) { Log.Write($"listener: {e.Message}"); await Task.Delay(1000); continue; }
            _ = Task.Run(() => HandleAsync(ctx, access, cfg));
        }
    }

    /// <summary>
    /// True for a request typed into a browser on this server: it came from this computer, is addressed to this computer's own address,
    /// and did not pass through the private address (which always adds headers of its own).
    /// </summary>
    static bool IsDirect(HttpListenerRequest req, int port)
    {
        if (!req.IsLocal) return false;
        var host = req.UserHostName ?? "";
        if (!host.Equals($"127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase) &&
            !host.Equals($"localhost:{port}", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var h in req.Headers.AllKeys)
        {
            if (h is null) continue;
            if (h.StartsWith("Cf-", StringComparison.OrdinalIgnoreCase) || h.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
                h.Equals("Cdn-Loop", StringComparison.OrdinalIgnoreCase) || h.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) ||
                h.Equals("Via", StringComparison.OrdinalIgnoreCase) || h.Equals("X-Real-Ip", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>2.5: the header SI Remote Server's own window adds to every request (DashboardForm.OnResourceRequested), and its value.</summary>
    public const string AppHeader = "X-SIRemote-App";
    public const string AppHeaderValue = "server";
    /// <summary>2.5: the mark the window also puts in its user agent ("… SIRemoteServer/2.5"); either one is enough.</summary>
    public const string AppAgentMark = "SIRemoteServer/";

    /// <summary>
    /// 2.5: true when a request on this server's own address comes from the SI Remote Server program (its admin window), not from a browser:
    /// it carries <see cref="AppHeader"/>, or its user agent names the program. Browsers cannot add the header to a typed address, and the
    /// window never leaves the loopback address, so nothing else sends either.
    /// </summary>
    static bool FromServerApp(HttpListenerRequest req) =>
        string.Equals(req.Headers[AppHeader], AppHeaderValue, StringComparison.OrdinalIgnoreCase) ||
        (req.UserAgent ?? "").Contains(AppAgentMark, StringComparison.Ordinal);

    async Task HandleAsync(HttpListenerContext ctx, AccessJwt? access, ServerConfig cfg)
    {
        var res = ctx.Response;
        try
        {
            res.Headers["Cache-Control"] = "no-store";
            res.Headers["X-Frame-Options"] = "DENY";
            res.Headers["X-Content-Type-Options"] = "nosniff";
            res.Headers["Referrer-Policy"] = "no-referrer";

            var req = ctx.Request;
            var path = req.Url!.AbsolutePath;
            var direct = IsDirect(req, cfg.MonitorPort);

            if (direct && !FromServerApp(req))
            {
                // 2.5: a browser on this server (the address typed or pasted, a one-time link copied from a log …) gets a pointer to the program and nothing else:
                // not the page, not the sign-in link, not the API. Its cookie, if it has one, is not even looked at.
                if (path.StartsWith("/api/", StringComparison.Ordinal))
                    await Send(res, 403, MonitorReply.JsonType, JsonSerializer.Serialize(new { error = UseProgramText }, Json));
                else
                    await Send(res, 403, MonitorReply.HtmlType, LocalHelpPage());
                return;
            }

            if (direct && path == "/local/login")
            {
                await SignInLocalAsync(ctx);
                return;
            }

            Caller? caller = null;
            if (direct && localSessions.UserFor(req.Cookies[LocalLogin.CookieName]?.Value) is { } localUser)
            {
                caller = new Caller(localUser, "admin", "local");
            }
            else if (access is not null)
            {
                var who = await access.VerifyAsync(req.Headers["Cf-Access-Jwt-Assertion"] ?? req.Cookies["CF_Authorization"]?.Value);
                if (who is not null)
                {
                    var role = agent!.RoleOf(who);
                    if (role is null)
                    {
                        await Send(res, 403, MonitorReply.HtmlType, NoAccessPage(who, cfg.Label));
                        return;
                    }
                    caller = new Caller(who, role, "access");
                }
            }
            if (caller is null)
            {
                // The program's window with no session (expired, or the monitor restarted): the page's API calls get a JSON 401 the page understands.
                if (direct && path.StartsWith("/api/", StringComparison.Ordinal))
                    await Send(res, 401, MonitorReply.JsonType, JsonSerializer.Serialize(new { error = "This window's sign-in has ended. Close it and open the dashboard again." }, Json));
                else if (direct) await Send(res, 403, MonitorReply.HtmlType, LocalHelpPage());
                else await Send(res, 403, MonitorReply.TextType, "Forbidden. Open this dashboard from the SI Remote app.");
                return;
            }

            var body = "";
            if (req.HttpMethod == "POST")
            {
                // Only the dashboard page itself may change rules (blocks cross-site form posts).
                var origin = req.Headers["Origin"];
                var allowed = caller.Via == "local"
                    ? new[] { $"http://127.0.0.1:{cfg.MonitorPort}", $"http://localhost:{cfg.MonitorPort}" }
                    : new[] { $"https://{cfg.MonitorHostname}" };
                if (origin is null || !allowed.Contains(origin) || req.Headers["X-SIRemote"] != "1")
                {
                    await Send(res, 403, MonitorReply.TextType, "Cross-site request blocked.");
                    return;
                }
                if (req.ContentLength64 > 64_000)
                {
                    await Send(res, 413, MonitorReply.TextType, "Too large.");
                    return;
                }
                using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
                body = await reader.ReadToEndAsync();
            }

            var reply = Route(req.HttpMethod, path, req.QueryString, body, caller, cfg);
            if (reply.Disposition is not null) res.Headers["Content-Disposition"] = reply.Disposition;
            await Send(res, reply.Status, reply.Type, reply.Body);
        }
        catch (Exception e)
        {
            Log.Write($"request failed: {e.Message}");
            try { await Send(res, 500, MonitorReply.TextType, "Server error"); } catch { }
        }
    }

    /// <summary>Opens a browser session from the one-time link that SI Remote Server makes for a Windows administrator on this server.</summary>
    async Task SignInLocalAsync(HttpListenerContext ctx)
    {
        var res = ctx.Response;
        var session = localSessions.Redeem(ctx.Request.QueryString["t"], out var user);
        if (session is null)
        {
            Log.Write("a dashboard sign-in link was refused");
            await Send(res, 403, MonitorReply.HtmlType, Page("Link expired",
                "<h2>This sign-in link has expired</h2><p>Open the dashboard again from <b>SI Remote Server</b> (Start menu › SI Remote Server › Open dashboard).</p>"));
            return;
        }
        Log.Write($"dashboard opened on this server by {user}");
        res.AppendHeader("Set-Cookie", $"{LocalLogin.CookieName}={session}; Path=/; HttpOnly; SameSite=Strict; Max-Age={(int)LocalLogin.SessionLength.TotalSeconds}");
        res.StatusCode = 302;
        res.RedirectLocation = "/";
        res.Close();
    }

    /// <summary>Answers one dashboard request. The caller has already been identified; for POST the origin has already been checked.</summary>
    MonitorReply Route(string method, string path, NameValueCollection q, string body, Caller who, ServerConfig cfg)
    {
        if (method == "POST" && path == "/api/policy")
        {
            var error = enforcer!.UpdateFromBody(body, who.Name);   // keeps the 1.6 parts an older page does not send
            if (error is not null) return JsonReply(new { error }, 400);
            return JsonReply(enforcer!.State());
        }
        foreach (var m in modules)
            if (m.Handle(method, path, q, body, who, out var moduleReply)) return moduleReply;
        if (method != "GET") return new MonitorReply(405, MonitorReply.TextType, "Method not allowed");

        var days = int.TryParse(q["days"], out var d) ? Math.Clamp(d, 1, 90) : 1;
        switch (path)
        {
            case "/":
            case "/index.html":
                return new MonitorReply(200, MonitorReply.HtmlType, Dashboard(who.Via == "local" ? "local" : "own", cfg));
            case "/api/live":
            {
                var s = latest;
                var o = new JsonObject
                {
                    ["me"] = who.Name, ["role"] = who.Role, ["main"] = who.Main, ["label"] = cfg.Label, ["version"] = AppInfo.Version,   // 2.5: main (Caller.Main)
                    ["sampleSeconds"] = Store.SampleSeconds,
                    ["snapshot"] = s is null ? null : JsonSerializer.SerializeToNode(s, Json),
                    ["today"] = JsonSerializer.SerializeToNode(store!.Logins(1, int.MaxValue).Where(e => e.Time.Date == DateTime.Today)
                        .GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Count()), Json),
                };
                // No web address of any kind is sent: the Remote Desktop address of a server reaches super-admins through the cloud service only.
                try { LiveExtras.Add(ctx!, o); }                          // 1.6: peakCpuToday, own, domain, port, and via/address/workspace for each person
                catch (Exception e) { Log.Write($"live extras failed: {e.Message}"); }
                return new MonitorReply(200, MonitorReply.JsonType, o.ToJsonString(Json));
            }
            case "/api/rules":
                return JsonReply(enforcer!.State());
            case "/api/server":
                return JsonReply(store!.ServerSeries(days));
            case "/api/users":
                return JsonReply(store!.UsersSummary(days));
            case "/api/user":
                return JsonReply(store!.UserDetail(q["name"] ?? "", Math.Max(days, 7)));
            case "/api/logins":
                return JsonReply(store!.Logins(days));
            case "/api/users.csv":
                return new MonitorReply(200, MonitorReply.CsvType, UsersCsv(store!.UsersSummary(days)),
                    $"attachment; filename=\"{Safe(cfg.Label)}-users-{days}d-{DateTime.Today:yyyyMMdd}.csv\"");
            case "/api/logins.csv":
                return new MonitorReply(200, MonitorReply.CsvType, LoginsCsv(store!.Logins(days)),
                    $"attachment; filename=\"{Safe(cfg.Label)}-signins-{days}d-{DateTime.Today:yyyyMMdd}.csv\"");
            default:
                return new MonitorReply(404, MonitorReply.TextType, "Not found");
        }
    }

    static string? portal;
    /// <summary>The web page of the admin window (the same page the web portal serves). mode: "own" (company sign-in) or "local" (opened by SI Remote Server on this server).</summary>
    static string Dashboard(string mode, ServerConfig cfg)
    {
        if (portal is null)
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("portal.html");
            using var r = new StreamReader(s ?? throw new InvalidOperationException("portal.html is not embedded"));
            portal = r.ReadToEnd();
        }
        return portal.Replace("__MODE__", mode).Replace("__API_BASE__", "").Replace("__VERSION__", AppInfo.Version);
    }

    static MonitorReply JsonReply(object o, int status = 200) =>
        new(status, MonitorReply.JsonType, JsonSerializer.Serialize(o, Json));

    static async Task Send(HttpListenerResponse res, int status, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        res.StatusCode = status;
        res.ContentType = type;
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
    }

    static string Page(string title, string inner) =>
        "<!doctype html><meta charset=utf-8><title>" + title + "</title><body style=\"font:15px Segoe UI,sans-serif;max-width:560px;margin:60px auto;padding:0 16px\">" + inner;

    static string NoAccessPage(string who, string label) =>
        Page("No access",
            $"<h2>No access to this server</h2><p>You are signed in as <b>{WebUtility.HtmlEncode(who)}</b>, which is not an admin of {WebUtility.HtmlEncode(label)}.</p>" +
            "<p>Ask Solution Infotech to add you as an admin of this server. Changes reach the server within 5 minutes.</p>");

    /// <summary>2.5: what a browser on this server is told. The dashboard opens only inside the SI Remote Server program.</summary>
    const string UseProgramText = "Use SI Remote Server (Start menu › SI Remote Server › Open dashboard).";

    static string LocalHelpPage() =>
        Page("SI Remote dashboard",
            "<h2>SI Remote dashboard</h2><p>" + WebUtility.HtmlEncode(UseProgramText) + "</p>" +
            "<p>This page does not open in a web browser. The dashboard is part of the SI Remote Server program, for a Windows administrator of this server.</p>");

    static string Safe(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-';
            sb.Append(ok ? c : '-');
        }
        return sb.ToString();
    }

    static string Csv(params object?[] cells) => string.Join(",", cells.Select(c =>
    {
        var v = c switch
        {
            DateTime t => t == default ? "" : t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            double x => x.ToString(CultureInfo.InvariantCulture),
            _ => Convert.ToString(c, CultureInfo.InvariantCulture) ?? "",
        };
        if (v.Length > 0 && "=+-@".Contains(v[0])) v = "'" + v; // keep Excel from running formulas
        return v.Contains(',') || v.Contains('"') || v.Contains('\n') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    })) + "\r\n";

    static string UsersCsv(List<Store.UserSummary> rows)
    {
        var sb = new StringBuilder("﻿");
        sb.Append(Csv("User", "Connected hours", "Active hours", "Avg CPU %", "Peak CPU %", "Avg RAM MB", "Peak RAM MB", "Days seen", "First seen", "Last seen", "PCs"));
        foreach (var u in rows)
            sb.Append(Csv(u.User, u.ConnectedHours, u.ActiveHours, u.AvgCpu, u.PeakCpu, u.AvgMemMb, u.PeakMemMb, u.DaysSeen, u.FirstSeen, u.LastSeen, string.Join(" ", u.Clients)));
        return sb.ToString();
    }

    static string LoginsCsv(List<LoginEvent> rows)
    {
        var sb = new StringBuilder("﻿");
        sb.Append(Csv("Time", "Event", "User", "Session", "PC", "Address", "Detail"));
        foreach (var e in rows) sb.Append(Csv(e.Time, e.Kind, e.User, e.Session, e.Client, e.Address, e.Detail));
        return sb.ToString();
    }
}
