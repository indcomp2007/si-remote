using System.Collections.Specialized;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// GET and POST /api/security: the Security tab (Remote Desktop port, safety net, repeat offenders, sign-ins without SI Remote,
/// e-mail switches). Open to both roles, "admin" and "super". SecurityManager does the work; this class only reads the requests.
/// Background: the manager's loop (link checks, deadlines, the port rule check, repeat offenders); it keeps ctx.PortState and ctx.LinkState current.
/// </summary>
internal sealed class SecurityApi : IApiModule, IBackground
{
    readonly SecurityManager manager;
    readonly MonitorContext ctx;

    public SecurityApi(MonitorContext ctx)
    {
        this.ctx = ctx;
        manager = new SecurityManager(ctx);
    }

    public void Start(CancellationToken stop)
    {
        manager.Start(stop);
        // 2.4.2: one session per person is on by default; the Windows policy that goes with it is written (again) once, off the starting thread
        _ = Task.Run(() => SingleSession.Reapply());
    }

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        reply = null!;
        if (!string.Equals(path, "/api/security", StringComparison.Ordinal) || method is not ("GET" or "POST")) return false;
        try
        {
            reply = method == "GET" ? WithExtras(manager.Get()) : Post(body ?? "", who);
        }
        catch (Exception e)
        {
            Log.Write($"security request failed: {e.Message}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again in a moment.", 500);
        }
        return true;
    }

    MonitorReply Post(string body, Caller who)
    {
        if (body.Length is 0 or > 64_000) return MonitorContext.Error("The request could not be read.");
        JsonObject? o;
        try { o = JsonNode.Parse(body) as JsonObject; }
        catch { o = null; }
        if (o is null) return MonitorContext.Error("The request could not be read.");
        var name = who.Name;
        switch (GetString(o, "action"))
        {
            case "close": return manager.Close(GetBool(o, "test"), name);
            case "keep": return manager.Keep(name);
            case "reopen": return manager.Reopen(name);
            case "allowlist": return manager.AllowList(GetStrings(o, "addresses"), name);
            case "emergency":
                return manager.Emergency(GetBool(o, "on") ?? false, GetString(o, "address"), GetInt(o, "minutes"), GetBool(o, "notify") ?? false, name);
            case "check": return manager.Check(name);
            case "restart-link": return manager.RestartLink(name);
            case "settings":
                return manager.Settings(GetBool(o, "testBeforeClosing"), GetBool(o, "watchdog"), GetBool(o, "autoBlock"), GetMail(o), name, o.ContainsKey("mailTo") ? (GetStrings(o, "mailTo") ?? new List<string>()) : null);
            case "block":
            {
                var r = manager.Block(GetString(o, "ip"), name);
                // 4.13: "block on all servers too": shared with the other servers through the service
                if (GetBool(o, "all") == true && r.Status == 200 && Offenders.Address(GetString(o, "ip")) is { } ba) manager.ShareManual(ba);
                return r;
            }
            case "sharedUnblock":
            {
                if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
                var sa = Offenders.Address(GetString(o, "ip"));
                if (sa is null) return MonitorContext.Error("That is not an address like 88.214.25.124.");
                return manager.SharedUnblock(sa, GetBool(o, "all") == true, name);
            }
            case "unblock": return manager.Unblock(GetString(o, "ip"), name);
            case "bruteSave": return BruteSave(o, who);       // 2.3: wrong-password thresholds (super only)
            case "bruteUnblock": return BruteUnblock(o, who); // 2.3: one PC back (super only)
            case "bruteBlock": return BruteBlock(o, who);     // 2.4: one PC blocked by hand (super only; the only way a PC is ever blocked)
            case "bruteException": return BruteException(o, who);   // 2.9: an address never blocked automatically (super only)
            case "singleSave": return SingleSave(o, who);
            // 4.13: Windows Firewall can be turned ON from SI Remote (never off), by the main administrator, with a 10-minute safety net
            case "firewallPlan":
                if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
                return MonitorContext.JsonReply(new { ok = true, rdpPort = Firewall.RdpPort(), ports = FirewallOn.Plan().Select(x => new { proto = x.Proto, port = x.Port, program = x.Program, keep = x.Keep, lanOnly = x.LanOnly, note = x.Note }), firewall = FirewallOn.Status() });
            case "firewallOn":
                if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
                return manager.FirewallTurnOn(o.ContainsKey("keep") ? GetStrings(o, "keep") ?? new List<string>() : null, name);
            case "firewallKeep":
                if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
                return manager.FirewallKeep(name);     // 2.4.2: one session per person (super only)
            default: return MonitorContext.Error("Unknown action.");
        }
    }

    // ───────── 2.3: wrong passwords (BruteGuard) ─────────

    const string SuperOnly = "Only the main administrator can do this.";

    /// <summary>
    /// Adds brute (the thresholds) and brutePcs (paused and blocked PCs, and PCs with recent wrong passwords) to the GET answer. 2.4: each row carries
    /// known (an address that signed in lately or is on the allowed list: never blocked) and adminBlocked (a PC blocked by the main administrator).
    /// 2.4.2: also single {on, takeover, applied} (one session per person; applied = the Windows policy is in the registry).
    /// </summary>
    static MonitorReply WithExtras(MonitorReply get)
    {
        try
        {
            if (get.Status != 200 || JsonNode.Parse(get.Body) is not JsonObject o) return get;
            o["brute"] = BruteGuard.SettingsJson(BruteGuard.ReadSettings());
            o["brutePcs"] = BruteGuard.RowsJson();
            o["bruteExceptions"] = BruteGuard.ExceptionsJson();   // 2.9: addresses unblocked by hand, never blocked automatically again
            o["single"] = SingleJson();
            return new MonitorReply(200, MonitorReply.JsonType, o.ToJsonString(MonitorContext.Json));
        }
        catch (Exception e)
        {
            Log.Write($"security: the wrong-password part could not be added ({e.GetType().Name})");
            return get;
        }
    }

    /// <summary>
    /// POST {action:"bruteSave", brute:{on,pauseAfter,pauseWindowMin,pauseMin,blockAfter,blockWindowMin,lockAccount, permAfter,permWindowMin,unknownOn,unknownNames,unknownTries}}:
    /// fields left out keep their value (the last five are 2.4: permanent blocks of internet addresses).
    /// </summary>
    static MonitorReply BruteSave(JsonObject o, Caller who)
    {
        if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
        if (o["brute"] is not JsonObject b) return MonitorContext.Error("Send the wrong-password settings as \"brute\".");
        var s = BruteGuard.ReadSettings();
        var next = new BruteSettings
        {
            On = GetBool(b, "on") ?? s.On,
            PauseAfter = GetInt(b, "pauseAfter") ?? s.PauseAfter,
            PauseWindowMin = GetInt(b, "pauseWindowMin") ?? s.PauseWindowMin,
            PauseMin = GetInt(b, "pauseMin") ?? s.PauseMin,
            BlockAfter = GetInt(b, "blockAfter") ?? s.BlockAfter,
            BlockWindowMin = GetInt(b, "blockWindowMin") ?? s.BlockWindowMin,
            LockAccount = GetBool(b, "lockAccount") ?? s.LockAccount,
            PermAfter = GetInt(b, "permAfter") ?? s.PermAfter,
            PermWindowMin = GetInt(b, "permWindowMin") ?? s.PermWindowMin,
            UnknownOn = GetBool(b, "unknownOn") ?? s.UnknownOn,
            UnknownNames = GetInt(b, "unknownNames") ?? s.UnknownNames,
            UnknownTries = GetInt(b, "unknownTries") ?? s.UnknownTries,
            ForeignBlock = GetBool(b, "foreignBlock") ?? s.ForeignBlock,   // 2.9
        };
        var error = BruteGuard.SaveSettings(next, who.Name);
        if (error is not null) return MonitorContext.Error(error);
        return BruteAnswer();
    }

    /// <summary>POST {action:"bruteUnblock", id}: the id as brutePcs lists it. For an internet address the firewall block goes too.</summary>
    MonitorReply BruteUnblock(JsonObject o, Caller who)
    {
        if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
        var id = GetString(o, "id");
        if (string.IsNullOrWhiteSpace(id)) return MonitorContext.Error("Say which PC to unblock.");
        if (!BruteGuard.Unblock(id, who.Name, ctx)) return MonitorContext.Error("That PC is not on the list any more. Reload the page.");
        return BruteAnswer();
    }

    /// <summary>
    /// 2.4: POST {action:"bruteBlock", id}: the id of a PC as brutePcs lists it (a hardware id or "fp:..."; never an address, which is blocked on the list of
    /// blocked addresses). The PC is refused at the handshake and the pre-check answers "blocked" until bruteUnblock. Super only.
    /// </summary>
    static MonitorReply BruteBlock(JsonObject o, Caller who)
    {
        if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
        var id = GetString(o, "id");
        if (string.IsNullOrWhiteSpace(id)) return MonitorContext.Error("Say which PC to block.");
        var error = BruteGuard.Block(id, who.Name);
        if (error is not null) return MonitorContext.Error(error);
        return BruteAnswer();
    }

    // ───────── 2.4.2: one session per person (SingleSession) ─────────

    static JsonObject SingleJson()
    {
        var s = SingleSession.ReadSettings();
        return new JsonObject { ["on"] = s.On, ["takeover"] = s.Takeover, ["applied"] = SingleSession.IsApplied() };
    }

    /// <summary>POST {action:"singleSave", single:{on, takeover}}: fields left out keep their value. Writes or puts back the Windows policy fSingleSessionPerUser.</summary>
    MonitorReply SingleSave(JsonObject o, Caller who)
    {
        if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
        if (o["single"] is not JsonObject s) return MonitorContext.Error("Send the settings as \"single\".");
        var cur = SingleSession.ReadSettings();
        var next = new SingleSettings { On = GetBool(s, "on") ?? cur.On, Takeover = GetBool(s, "takeover") ?? cur.Takeover };
        var error = SingleSession.SaveSettings(next, who.Name);
        try
        {
            if (cur.On != next.On || cur.Takeover != next.Takeover)
                ctx.Enforcer.Event(who.Name, "One session", "Changed", !next.On ? "One session per person was switched off."
                    : next.Takeover ? "One session per person: a new sign-in takes over the existing session." : "One session per person: a new sign-in is refused while the person is signed in elsewhere.");
        }
        catch { /* the activity list is a convenience */ }
        if (error is not null) return MonitorContext.Error(error, 500);
        var answer = new JsonObject { ["ok"] = true, ["single"] = SingleJson() };
        return new MonitorReply(200, MonitorReply.JsonType, answer.ToJsonString(MonitorContext.Json));
    }

    static MonitorReply BruteAnswer()
    {
        var o = new JsonObject
        {
            ["ok"] = true,
            ["brute"] = BruteGuard.SettingsJson(BruteGuard.ReadSettings()),
            ["brutePcs"] = BruteGuard.RowsJson(),
            ["bruteExceptions"] = BruteGuard.ExceptionsJson(),
        };
        return new MonitorReply(200, MonitorReply.JsonType, o.ToJsonString(MonitorContext.Json));
    }

    /// <summary>2.9: POST {action:"bruteException", addr, remove:true|false}: an address that is never blocked automatically (unblocking one by hand adds it too). Super only.</summary>
    static MonitorReply BruteException(JsonObject o, Caller who)
    {
        if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
        var addr = (GetString(o, "addr") ?? "").Trim();
        if (GetBool(o, "remove") == true)
        {
            if (!BruteGuard.RemoveException(addr, who.Name)) return MonitorContext.Error("That address is not on the list any more. Reload the page.");
        }
        else
        {
            if (Offenders.Address(addr) is null) return MonitorContext.Error("Type an internet address like 88.214.25.124.");
            BruteGuard.AddException(addr, who.Name);
        }
        return BruteAnswer();
    }

    // ───────── reading the request (anything unexpected reads as "not there") ─────────

    static string? GetString(JsonObject o, string key)
    {
        try
        {
            if (o[key] is JsonValue v && v.TryGetValue<string>(out var s)) return s.Length > 200 ? s.Substring(0, 200) : s;
            return null;
        }
        catch { return null; }
    }

    static bool? GetBool(JsonObject o, string key)
    {
        try
        {
            if (o[key] is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
            return null;
        }
        catch { return null; }
    }

    /// <summary>A whole number; null when it is not there. Something else than a whole number reads as int.MinValue, which every range check refuses.</summary>
    static int? GetInt(JsonObject o, string key)
    {
        try
        {
            if (o[key] is not JsonValue v) return null;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<double>(out var d) && d >= int.MinValue && d <= int.MaxValue && Math.Abs(d - Math.Round(d)) < 1e-9) return (int)Math.Round(d);
            return int.MinValue;
        }
        catch { return int.MinValue; }
    }

    /// <summary>A list of texts (at most 100 are read); items that are not texts are kept as their JSON, so that they fail the address check visibly.</summary>
    static List<string>? GetStrings(JsonObject o, string key)
    {
        try
        {
            if (o[key] is not JsonArray a) return null;
            var list = new List<string>();
            foreach (var item in a)
            {
                if (list.Count >= 100) break;
                if (item is JsonValue v && v.TryGetValue<string>(out var s)) list.Add(s.Length > 100 ? s.Substring(0, 100) : s);
                else list.Add(item?.ToJsonString() ?? "null");
            }
            return list;
        }
        catch { return null; }
    }

    static Dictionary<string, bool> GetMail(JsonObject o)
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        try
        {
            if (o["mail"] is not JsonObject m) return result;
            foreach (var key in new[] { "m1", "m2", "m3", "m4", "m5" })
                if (GetBool(m, key) is bool on) result[key] = on;
        }
        catch { /* nothing usable */ }
        return result;
    }
}
