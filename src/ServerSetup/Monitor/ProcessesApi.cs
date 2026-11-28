using System.Collections.Specialized;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>
/// 2.9: Memory by program, and closing a program.
/// <c>GET /api/processes</c> — every program running on this server with the memory it uses now (working set, as the Dashboard counts it),
/// added up per program, then per person (session), then per process; plus the browser memory rules as Chrome and Edge find them in the
/// registry (<see cref="BrowserCheck"/>). Session 0 (Windows services) is counted as one group and can never be closed.
/// <c>POST /api/process {pid, session, name}</c> closes one process; <c>{name, session, all:true}</c> closes every process of that program in
/// that session (all of one person's Chrome, say). Only processes in a person's session, never Windows' own. Open to both roles; one Activity row each.
/// </summary>
internal sealed class ProcessesApi : IApiModule
{
    /// <summary>Programs that are never closed from here (Windows itself would sign the person out, or worse).</summary>
    static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
        { "csrss", "wininit", "winlogon", "lsass", "smss", "services", "dwm", "fontdrvhost", "sihost", "ctfmon", "taskhostw", "rdpclip", "SIRemote", "SIRemoteServer", "ServerSetup" };
    readonly MonitorContext ctx;
    public ProcessesApi(MonitorContext ctx) { this.ctx = ctx; }

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        reply = null!;
        if (path != "/api/processes" && path != "/api/process") return false;
        try
        {
            if (path == "/api/processes" && method == "GET") reply = List();
            else if (path == "/api/process" && method == "POST") reply = Close(body ?? "", who);
            else reply = MonitorContext.Error("This request is not supported here.", 405);
        }
        catch (Exception e)
        {
            Log.Write($"processes request failed: {e.Message}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again in a moment.", 500);
        }
        return true;
    }

    sealed record Proc(int Pid, string Name, int Session, double MemMb);

    static List<Proc> Read()
    {
        var list = new List<Proc>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try { list.Add(new Proc(p.Id, p.ProcessName, p.SessionId, p.WorkingSet64 / 1048576.0)); }
                catch { /* exited, or not allowed to look */ }
            }
        }
        return list;
    }

    MonitorReply List()
    {
        var procs = Read();
        var sessions = Native.Sessions().ToDictionary(s => s.Id);
        string Who(int sid) => sid == 0 ? "Windows services" : sessions.TryGetValue(sid, out var s) ? s.User : "Session " + sid;
        var mem = Native.Memory();
        var programs = procs
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                name = g.Key,
                memMb = Math.Round(g.Sum(x => x.MemMb)),
                count = g.Count(),
                people = g.Select(x => x.Session).Distinct().Count(sid => sid != 0),
                users = g.GroupBy(x => x.Session).Select(u => new
                {
                    user = Who(u.Key), session = u.Key,
                    state = u.Key == 0 ? "" : sessions.TryGetValue(u.Key, out var ss) ? (ss.State == Native.ConnectState.Active ? "Active" : ss.State == Native.ConnectState.Disconnected ? "Disconnected" : ss.State.ToString()) : "",
                    memMb = Math.Round(u.Sum(x => x.MemMb)), count = u.Count(),
                    canClose = u.Key != 0 && !Protected.Contains(g.Key),
                    processes = u.OrderByDescending(x => x.MemMb).Take(60).Select(x => new { pid = x.Pid, memMb = Math.Round(x.MemMb, 1) }).ToList(),
                }).OrderByDescending(u => u.memMb).ToList(),
            })
            .OrderByDescending(x => x.memMb).ToList();
        return MonitorContext.JsonReply(new
        {
            at = DateTimeOffset.Now.ToString("o"),
            memTotalMb = Math.Round(mem.TotalPhys / 1048576.0), memUsedMb = Math.Round((mem.TotalPhys - mem.AvailPhys) / 1048576.0),
            programsMb = Math.Round(procs.Sum(p => p.MemMb)),
            programs,
            browsers = BrowserCheck.Read(),
        });
    }

    MonitorReply Close(string body, Caller who)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(body) as JsonObject; } catch { o = null; }
        if (o is null) return MonitorContext.Error("The request could not be read.");
        var name = (o["name"]?.GetValue<string>() ?? "").Trim();
        var session = o["session"] is JsonValue sv && sv.TryGetValue<int>(out var si) ? si : -1;
        var all = o["all"] is JsonValue av && av.TryGetValue<bool>(out var ab) && ab;
        var pid = o["pid"] is JsonValue pv && pv.TryGetValue<int>(out var pi) ? pi : 0;
        if (name.Length == 0 || session <= 0) return MonitorContext.Error("Choose a program of a person who is signed in.");
        if (Protected.Contains(name)) return MonitorContext.Error($"{name} is part of Windows or SI Remote and is not closed from here.");
        var targets = Read().Where(p => p.Session == session && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && (all || p.Pid == pid)).ToList();
        if (targets.Count == 0) return MonitorContext.Error("That program is not running any more. Refresh the list.", 404);
        int closed = 0; double freed = 0;
        foreach (var t in targets)
        {
            try { using var p = Process.GetProcessById(t.Pid); if (p.SessionId != session) continue; p.Kill(); closed++; freed += t.MemMb; }
            catch { /* exited meanwhile, or not allowed */ }
        }
        var person = Native.Sessions().FirstOrDefault(s => s.Id == session)?.User ?? "session " + session;
        var what = all ? $"{name} ({targets.Count} processes) of {person}" : $"{name} (process {pid}) of {person}";
        try { ctx.Enforcer.Event(who.Name, name, "Closed by an admin", $"{what}; about {Math.Round(freed)} MB freed"); } catch { }
        if (closed == 0) return MonitorContext.Error("Windows did not let the program be closed.", 409);
        return MonitorContext.JsonReply(new { ok = true, closed, freedMb = Math.Round(freed), message = $"Closed {what}. About {Math.Round(freed)} MB freed." });
    }
}

/// <summary>
/// 2.9: what the browser memory rules really are on this server: the values SI Remote wrote under HKLM\SOFTWARE\Policies (Chrome and Edge read
/// them from there) and the installed browser versions. Chrome itself says whether it accepts a rule at chrome://policy ("OK" or an error).
/// </summary>
internal static class BrowserCheck
{
    public static object Read()
    {
        return new
        {
            chrome = new
            {
                installed = Version("chrome.exe") is not null, version = Version("chrome.exe"),
                rules = Values(@"SOFTWARE\Policies\Google\Chrome", "HighEfficiencyModeEnabled", "MemorySaverModeSavings", "BackgroundModeEnabled"),
            },
            edge = new
            {
                installed = Version("msedge.exe") is not null, version = Version("msedge.exe"),
                rules = Values(@"SOFTWARE\Policies\Microsoft\Edge", "SleepingTabsEnabled", "SleepingTabsTimeout", "BackgroundModeEnabled", "StartupBoostEnabled"),
            },
            howToCheck = "Open the browser on this server and go to chrome://policy (Edge: edge://policy). Each rule shows Status OK when the browser uses it.",
        };
    }

    static Dictionary<string, int?> Values(string key, params string[] names)
    {
        var d = new Dictionary<string, int?>();
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(key);
            foreach (var n in names) d[n] = k?.GetValue(n) is int i ? i : null;
        }
        catch { foreach (var n in names) d[n] = null; }
        return d;
    }

    static string? Version(string exe)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
            var path = k?.GetValue("") as string;
            if (string.IsNullOrEmpty(path) || !File.Exists(path.Trim('"'))) return null;
            return FileVersionInfo.GetVersionInfo(path.Trim('"')).ProductVersion;
        }
        catch { return null; }
    }
}

/// <summary>2.9: how many Windows accounts this server has (for "users committed"), counted at most every 30 minutes for the heartbeat.</summary>
internal static class AccountCount
{
    static object? cached;
    static DateTime at = DateTime.MinValue;

    public static object? Get()
    {
        if (cached is not null && (DateTime.UtcNow - at).TotalMinutes < 30) return cached;
        try
        {
            var (rc, items, _) = LocalAccounts.ListUsers(null, 5000);
            if (rc != 0) return cached;
            const int Disabled = 0x2;
            cached = new
            {
                total = items.Count,
                enabled = items.Count(u => (u.Flags & Disabled) == 0),
                disabled = items.Count(u => (u.Flags & Disabled) != 0),
                admins = items.Count(u => u.Priv == 2),
            };
            at = DateTime.UtcNow;
        }
        catch { /* keep the last count */ }
        return cached;
    }
}
