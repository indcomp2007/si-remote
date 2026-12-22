using System.Collections.Specialized;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// The direct link in the usage monitor (CONTRACT-2.0.md section 1.4 and 1.5): GET and POST /api/direct, and the background work that
/// reports to the SI Remote service, keeps the list of allowed PCs, applies the mode and port the service names, keeps the firewall rule,
/// and raises an alert when the link service blocked an address. Everyone who can open the dashboard may read; only the main administrator changes anything.
/// </summary>
internal sealed class DirectApi : IApiModule, IBackground
{
    const string SuperOnly = "Only the main administrator can do this.";
    static readonly MonitorReply NotHandled = new(404, MonitorReply.TextType, "Not found");

    internal sealed class DirectPost
    {
        public string? Action { get; set; }
        public int Port { get; set; }
        public string? Mode { get; set; }
    }

    readonly MonitorContext ctx;
    volatile string host = "";
    volatile string requestedMode = "";
    DateTimeOffset lastEventAt = DateTimeOffset.Now;
    string lastFirewallMessage = "";

    public DirectApi(MonitorContext ctx) { this.ctx = ctx; }

    // ───────── routes ─────────

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        if (path != "/api/direct") { reply = NotHandled; return false; }
        try
        {
            if (method == "GET") reply = Get(who);
            else if (method == "POST") reply = Post(body, who);
            else reply = MonitorContext.Error("This request is not supported here.", 405);
        }
        catch (Exception e)
        {
            Log.Write($"/api/direct failed: {e.Message}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again.", 500);
        }
        return true;
    }

    MonitorReply Get(Caller who)
    {
        var settings = DirectStore.LoadSettings();
        var state = DirectStore.LoadState();
        var direct = settings.Mode == "direct";
        var fresh = direct && DirectStore.IsFresh(state) && state is not null && state.Mode == "direct";
        var listening = fresh && state!.Listening;
        var recent = new JsonArray();
        var events = DirectStore.LoadEvents();
        for (var i = events.Count - 1; i >= 0 && recent.Count < 20; i--)
        {
            var e = events[i];
            recent.Add(new JsonObject { ["at"] = e.At, ["addr"] = e.Addr, ["kind"] = e.Kind });
        }
        var o = new JsonObject
        {
            ["mode"] = settings.Mode,
            ["port"] = settings.Port,
            ["rdpPort"] = DirectStore.RdpPortNow(),
            ["listening"] = listening,
            ["sessions"] = listening ? state!.Sessions : 0,
            ["serverFp"] = direct ? (DirectStore.ReadServerFp() ?? "") : "",
            ["address"] = host,
            ["lastError"] = !direct ? "" : fresh ? state!.LastError : "The link service has not reported yet.",
            ["blocked"] = fresh ? state!.Blocked : 0,
            ["recent"] = recent,
            ["pcs"] = PcsJson(),
            ["canManage"] = who.Main,
        };
        return new MonitorReply(200, MonitorReply.JsonType, o.ToJsonString(MonitorContext.Json));
    }

    /// <summary>2.1: the PCs of the allow-list as { certFp8, id, name, os, model, sessions } (certificate cut to 8 characters, id empty when unknown).</summary>
    static JsonArray PcsJson()
    {
        var arr = new JsonArray();
        try
        {
            var settings = DirectStore.LoadSettings();
            var state = DirectStore.LoadState();
            var live = settings.Mode == "direct" && DirectStore.IsFresh(state) && state is not null && state.Listening;
            Dictionary<string, int> counts = live && state!.ByPc is not null ? state.ByPc : new Dictionary<string, int>();
            var rows = PcIdentity.All();
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var fp8 = row.Fp.Length >= 8 ? row.Fp.Substring(0, 8) : row.Fp;
                known.Add(row.Fp);
                arr.Add(new JsonObject
                {
                    ["certFp8"] = fp8,
                    ["id"] = row.Id.Length == 16 ? row.Id : null,
                    ["name"] = row.Name,
                    ["os"] = row.Os,
                    ["model"] = row.Model,
                    ["sessions"] = counts.TryGetValue(fp8, out var n1) ? n1 : 0,
                });
            }
            var allow = DirectStore.LoadAllowList() ?? new List<string>();
            foreach (var fp in allow)
            {
                if (known.Contains(fp)) continue;
                var fp8b = fp.Length >= 8 ? fp.Substring(0, 8) : fp;
                arr.Add(new JsonObject
                {
                    ["certFp8"] = fp8b,
                    ["id"] = null,
                    ["name"] = "",
                    ["os"] = "",
                    ["model"] = "",
                    ["sessions"] = counts.TryGetValue(fp8b, out var n2) ? n2 : 0,
                });
            }
        }
        catch (Exception e) { Log.Write("direct: the PC list could not be built: " + SafeText.Clean(e.Message)); }
        return arr;
    }

    MonitorReply Post(string body, Caller who)
    {
        if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
        var req = MonitorContext.Read<DirectPost>(body);
        if (req is null) return MonitorContext.Error("The request was not understood. Reload the page and try again.", 400);
        var settings = DirectStore.LoadSettings();
        switch ((req.Action ?? "").ToLowerInvariant())
        {
            case "port":
            {
                var state = DirectStore.LoadState();
                var own = settings.Mode == "direct" && DirectStore.IsFresh(state) && state is not null && state.Listening ? state.Port : 0;
                var problem = DirectStore.PortProblem(req.Port, own);
                if (problem is not null) return MonitorContext.Error(problem, 400);
                if (req.Port != settings.Port)
                {
                    settings.Port = req.Port;
                    settings.RdpPort = DirectStore.RdpPortNow();
                    DirectStore.SaveSettings(settings);
                    Log.Write($"direct: the port was changed to {req.Port} by {who.Name}");
                }
                return MonitorContext.JsonReply(new { ok = true });
            }
            case "mode":
            {
                var mode = (req.Mode ?? "").ToLowerInvariant();
                if (mode != "direct" && mode != "tunnel") return MonitorContext.Error("Choose Direct or the private tunnel.", 400);
                requestedMode = mode;
                Log.Write($"direct: a switch to {(mode == "direct" ? "the direct link" : "the private tunnel")} was asked for by {who.Name}");
                return MonitorContext.JsonReply(new { ok = true });
            }
            default:
                return MonitorContext.Error("This request is not supported here.", 400);
        }
    }

    /// <summary>The "link" part of /api/live.</summary>
    public static JsonObject LiveInfo()
    {
        var settings = DirectStore.LoadSettings();
        var state = DirectStore.LoadState();
        var listening = settings.Mode == "direct" && DirectStore.IsFresh(state) && state is not null && state.Listening;
        return new JsonObject
        {
            ["mode"] = settings.Mode,
            ["port"] = settings.Port,
            ["listening"] = listening,
            ["sessions"] = listening ? state!.Sessions : 0,
        };
    }

    // ───────── background ─────────

    public void Start(CancellationToken stop)
    {
        _ = Task.Run(() => Loop(stop));
    }

    async Task Loop(CancellationToken stop)
    {
        var lastSync = DateTime.MinValue;
        var lastFirewall = DateTime.MinValue;
        var lastAsked = "";
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.UtcNow;
                var settings = DirectStore.LoadSettings();
                if ((now - lastFirewall).TotalSeconds >= 10)
                {
                    lastFirewall = now;
                    ApplyFirewall(settings);
                }
                if (settings.Mode == "direct") WatchEvents();
                var every = settings.Mode == "direct" ? 30 : 300;
                var asked = requestedMode;
                if ((now - lastSync).TotalSeconds >= every || asked != lastAsked)
                {
                    lastSync = now;
                    lastAsked = asked;
                    await Sync(settings, stop);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) { Log.Write($"direct link: {e.Message}"); }
            try { await Task.Delay(5000, stop); } catch (OperationCanceledException) { break; }
        }
    }

    void ApplyFirewall(DirectSettings settings)
    {
        var result = Firewall.ApplyLink(settings.Mode == "direct", settings.Port, ctx.Enforcer.Snapshot().Port, LinkInstaller.HostPath);
        if (result.Message.Length > 0 && result.Message != lastFirewallMessage)
        {
            lastFirewallMessage = result.Message;
            Log.Write("direct: " + result.Message);
        }
    }

    /// <summary>Raises one alert for every address the link service blocked since the last look.</summary>
    void WatchEvents()
    {
        var newest = lastEventAt;
        foreach (var e in DirectStore.LoadEvents())
        {
            if (e.Kind != "blocked") continue;
            if (!DateTimeOffset.TryParse(e.At, out var at) || at <= lastEventAt) continue;
            if (at > newest) newest = at;
            // 4.9: every such address is blocked until an admin unblocks it (no 10-minute blocks), unless it is on the list of allowed addresses
            if (BruteGuard.Spared(e.Addr)) continue;   // 4.10: LAN, the account's common list, or (India) this server's allowed addresses
            var where = HomeCountry.IsForeign(e.Addr) == true ? $", outside {HomeCountry.Name}" : "";
            try
            {
                var (ok, message) = BadIps.Add(ctx, e.Addr, null, "SI Remote", $"Many refused connections to the direct link{where}: blocked until you unblock it");
                ctx.Alerts.Raise("direct-attack", ok
                    ? $"{e.Addr}: many refused connections to the direct link{where}. Blocked until you unblock it on the Security tab."
                    : $"{e.Addr}: many refused connections to the direct link{where}. It could not be blocked: {message}");
            }
            catch (Exception x) { Log.Write($"direct link: block of {e.Addr} failed ({x.GetType().Name})"); }
        }
        lastEventAt = newest;
    }

    async Task Sync(DirectSettings settings, CancellationToken stop)
    {
        if (!ctx.Agent.CanTalk) return;
        var state = DirectStore.LoadState();
        var fresh = settings.Mode == "direct" && DirectStore.IsFresh(state) && state is not null;
        string? fp = null;
        if (settings.Mode == "direct")
        {
            try { fp = DirectStore.EnsureServerCert(); }
            catch (Exception e) { Log.Write($"direct: {e.Message}"); }
        }
        var body = new Dictionary<string, object?>
        {
            ["port"] = settings.Port,
            ["listening"] = fresh && state!.Listening,
            ["sessions"] = fresh ? state!.Sessions : 0,
            ["version"] = AppInfo.Version,
            ["revision"] = DirectStore.LoadAllowRevision(),
        };
        if (!string.IsNullOrEmpty(fp)) body["serverFp"] = fp;
        var asked = requestedMode;
        if (asked.Length > 0) body["requestMode"] = asked;

        var answer = await ctx.Agent.DirectAsync(body, stop);
        if (answer is null) return;
        settings = DirectStore.LoadSettings();   // the port may have been changed on the page while we waited
        if (answer.Host.Length > 0) host = answer.Host;
        requestedMode = requestedMode == asked ? "" : requestedMode;

        // 1. The PCs that may connect: only when the revision changed, and only from a complete answer.
        if (answer.Devices is not null && answer.Revision >= 0 && answer.Revision != DirectStore.LoadAllowRevision())
        {
            DirectStore.SaveAllowList(answer.Devices, answer.Revision);
            Log.Write($"direct: the list of allowed PCs was updated ({answer.Devices.Count})");
            if (answer.Info is not null)
            {
                try { PcIdentity.Save(answer.Info, answer.Revision); }
                catch (Exception e) { Log.Write("direct: the PC descriptions could not be saved: " + SafeText.Clean(e.Message)); }
            }
        }

        // 2. The port.
        var changed = false;
        if (answer.Port is >= 1 and <= 65535)
        {
            if (settings.WorkerPort == 0)
            {
                settings.WorkerPort = answer.Port;   // first answer: this server's own choice stands
                changed = true;
            }
            else if (answer.Port != settings.WorkerPort)
            {
                settings.WorkerPort = answer.Port;
                changed = true;
                if (answer.Port != settings.Port)
                {
                    var own = fresh && state!.Listening ? state.Port : 0;
                    var problem = DirectStore.PortProblem(answer.Port, own);
                    if (problem is null)
                    {
                        settings.Port = answer.Port;
                        Log.Write($"direct: the port was changed to {answer.Port} by the SI Remote service");
                    }
                    else Log.Write("direct: the port the SI Remote service asked for cannot be used here: " + problem);
                }
            }
        }

        // 3. The mode.
        if (answer.Mode is "direct" or "tunnel" && answer.Mode != settings.Mode)
        {
            if (await SwitchModeAsync(settings, answer.Mode)) changed = true;
        }
        if (changed) DirectStore.SaveSettings(settings);
    }

    /// <summary>Prepares what the new mode needs, then switches. False (and nothing changed) when it cannot be prepared; the next report tries again.</summary>
    async Task<bool> SwitchModeAsync(DirectSettings settings, string mode)
    {
        try
        {
            if (mode == "tunnel")
            {
                Log.Write("direct: the SI Remote service switched this server to the private tunnel");
                await LinkInstaller.PrepareTunnelAsync(ctx.Config);
            }
            else
            {
                Log.Write("direct: the SI Remote service switched this server to the direct link");
                // An old link service does not know the direct link: never switch to it before the service host of this version is in place.
                if (ServerConfig.LoadLinkRevision() != LinkInstaller.Revision || !File.Exists(LinkInstaller.HostPath))
                {
                    Log.Write("direct: not switching yet, the link service of this server has not been updated");
                    return false;
                }
                DirectStore.EnsureServerCert();
                if (DirectStore.PortProblem(settings.Port, 0) is not null)
                {
                    var suggested = DirectStore.SuggestPort();
                    if (DirectStore.PortProblem(suggested, 0) is not null)
                    {
                        Log.Write("direct: no free port was found for the direct link");
                        return false;
                    }
                    settings.Port = suggested;
                }
            }
            settings.Mode = mode;
            settings.RdpPort = DirectStore.RdpPortNow();
            return true;
        }
        catch (Exception e)
        {
            Log.Write("direct: the switch could not be prepared: " + SafeText.Clean(e.Message));
            return false;
        }
    }
}
