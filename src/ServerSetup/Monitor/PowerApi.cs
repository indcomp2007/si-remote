using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// 2.6 (ADMIN): the "Server power" card. <c>POST /api/power {action:"shutdown"|"restart"|"signout"|"cancel", minutes:0..30, text?}</c> (the main
/// administrator only) and <c>GET /api/power</c> (both roles: what is pending). Everyone who is signed in gets an SI Remote notice with a countdown
/// (a plain message box when the window cannot be shown), then: sign out = every session is signed off (WTSLogoffSession, no wait); shut down /
/// restart = Windows is asked with InitiateSystemShutdownEx, which also shows its own countdown and closes programs by force at the end.
/// "cancel" calls the shutdown off (AbortSystemShutdown) or drops the pending sign-out; the notices already on the screens count down to nothing.
/// One Activity row and one alert of kind "power" per request, so the admins hear about it by e-mail.
/// </summary>
internal sealed class PowerApi : IApiModule
{
    public const int MaxMinutes = 30, MaxText = 300;
    const string SuperOnly = "Only the main administrator can do this.";
    static readonly object Gate = new();
    readonly MonitorContext ctx;

    /// <summary>What was asked for and is still to happen. Null when nothing is pending.</summary>
    sealed record Pending(string Action, DateTime At, string By, string Text, int Minutes, CancellationTokenSource? Timer);
    static Pending? pending;

    public PowerApi(MonitorContext ctx) { this.ctx = ctx; }

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        reply = null!;
        if (!string.Equals(path, "/api/power", StringComparison.Ordinal) || method is not ("GET" or "POST")) return false;
        try { reply = method == "GET" ? State() : Post(body ?? "", who); }
        catch (Exception e)
        {
            Log.Write($"power request failed: {e.Message}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again in a moment.", 500);
        }
        return true;
    }

    // ───────── GET ─────────

    static MonitorReply State() => MonitorContext.JsonReply(new { ok = true, pending = PendingJson() });

    static JsonObject? PendingJson()
    {
        lock (Gate)
        {
            if (pending is null) return null;
            if (DateTime.Now > pending.At.AddMinutes(2)) { pending = null; return null; }   // long past: the sign-out happened, or the shutdown was stopped by hand
            return new JsonObject { ["action"] = pending.Action, ["at"] = pending.At.ToString("o"), ["by"] = pending.By, ["text"] = pending.Text, ["minutes"] = pending.Minutes };
        }
    }

    // ───────── POST ─────────

    MonitorReply Post(string body, Caller who)
    {
        if (!who.Main) return MonitorContext.Error(SuperOnly, 403);
        if (body.Length is 0 or > 64_000) return MonitorContext.Error("The request could not be read.");
        JsonObject? o;
        try { o = JsonNode.Parse(body) as JsonObject; }
        catch { o = null; }
        if (o is null) return MonitorContext.Error("The request could not be read.");

        var action = (Str(o, "action") ?? "").Trim().ToLowerInvariant();
        if (action == "cancel") return Cancel(who);
        if (action is not ("shutdown" or "restart" or "signout")) return MonitorContext.Error("Choose Shut down, Restart or Sign everyone out.");
        var minutes = Int(o, "minutes") ?? 0;
        if (minutes is < 0 or > MaxMinutes) return MonitorContext.Error($"Choose between 0 and {MaxMinutes} minutes.");
        var text = AccountChecks.CleanMessage(Str(o, "text"));
        if (text.Length > MaxText) return MonitorContext.Error($"A message can be up to {MaxText} characters.");

        lock (Gate)
        {
            if (pending is not null && DateTime.Now <= pending.At.AddMinutes(2))
                return MonitorContext.Error($"{Word(pending.Action)} is already set for {Workspace.Notices.Clock(pending.At)}. Cancel it first.", 409);
        }

        var at = DateTime.Now.AddMinutes(minutes);
        var sessions = Native.Sessions().Where(s => s.Id >= 1 && s.Id != OwnSession).ToList();
        var warned = minutes > 0 ? Warn(sessions, action, at, minutes, text) : 0;

        string? error = null;
        CancellationTokenSource? timer = null;
        if (action == "signout")
        {
            if (minutes == 0) { foreach (var s in sessions) SessionTools.LogOff(s.Id); }
            else timer = ScheduleSignOut(sessions, at);
        }
        else error = Shutdown(action == "restart", minutes * 60, text);
        if (error is not null) return MonitorContext.Error(error, 500);

        lock (Gate) pending = minutes == 0 && action == "signout" ? null : new Pending(action, at, who.Name, text, minutes, timer);

        var what = minutes == 0
            ? $"{Word(action)} now"
            : $"{Word(action)} at {Workspace.Notices.Clock(at)} ({minutes} min), {warned} of {sessions.Count} warned";
        if (text.Length > 0) what += $": {OneLine(text, 100)}";
        try { ctx.Enforcer.Event(who.Name, "Server power", Past(action), what); } catch { /* convenience */ }
        try { ctx.Alerts.Raise("power", $"{who.Name} asked for: {what}", TimeSpan.Zero); } catch { /* convenience */ }
        Log.Write($"power: {who.Name}: {what}");
        var message = minutes == 0
            ? (action == "signout" ? $"Everyone is being signed out ({sessions.Count} sessions)." : $"The server {(action == "restart" ? "restarts" : "shuts down")} now.")
            : $"{Word(action)} at {Workspace.Notices.Clock(at)}. {warned} of {sessions.Count} people saw the warning.";
        return MonitorContext.JsonReply(new { ok = true, message, pending = PendingJson() });
    }

    MonitorReply Cancel(Caller who)
    {
        Pending? p;
        lock (Gate) { p = pending; pending = null; }
        if (p is null) return MonitorContext.Error("Nothing is set to happen.", 409);
        p.Timer?.Cancel();
        if (p.Action != "signout")
        {
            EnableShutdownPrivilege();
            if (!AbortSystemShutdownW(null))
            {
                var code = Marshal.GetLastWin32Error();
                if (code != 1116)   // ERROR_NO_SHUTDOWN_IN_PROGRESS: already gone
                    Log.Write($"power: the shutdown could not be called off (Windows error {code})");
            }
        }
        var sessions = Native.Sessions().Where(s => s.Id >= 1 && s.Id != OwnSession && s.State == Native.ConnectState.Active).ToList();
        foreach (var s in sessions)
        {
            var title = p.Action == "signout" ? "The sign-out was cancelled" : $"The {(p.Action == "restart" ? "restart" : "shutdown")} was cancelled";
            var shown = false;
            try { shown = Workspace.Notices.Info(s.Id, title, "Your administrator called it off. You can carry on working."); }
            catch { shown = false; }
            if (!shown) SessionTools.ShowMessage(s.Id, title, "Your administrator called it off. You can carry on working.", MessageApi.BoxSeconds);
        }
        try { ctx.Enforcer.Event(who.Name, "Server power", "Cancelled", $"{Word(p.Action)} at {Workspace.Notices.Clock(p.At)} was called off"); } catch { /* convenience */ }
        try { ctx.Alerts.Raise("power", $"{who.Name} called off: {Word(p.Action).ToLowerInvariant()} at {Workspace.Notices.Clock(p.At)}", TimeSpan.Zero); } catch { /* convenience */ }
        return MonitorContext.JsonReply(new { ok = true, message = $"{Word(p.Action)} was called off.", pending = (JsonObject?)null });
    }

    // ───────── the warning on everyone's screen ─────────

    /// <summary>The SI Remote notice with a countdown in every active session; a message box where the window cannot be shown. Returns how many were warned.</summary>
    static int Warn(List<Native.WtsSession> sessions, string action, DateTime at, int minutes, string text)
    {
        var warned = 0;
        var clock = Workspace.Notices.Clock(at);
        var title = action switch { "restart" => $"This server restarts at {clock}", "shutdown" => $"This server shuts down at {clock}", _ => $"You will be signed out at {clock}" };
        var words = text.Length > 0 ? text : "Please save your work and close your programs.";
        var fallback = (text.Length > 0 ? text + "\n\n" : "") + $"Please save your work. {(action == "signout" ? "You will be signed out" : action == "restart" ? "The server restarts" : "The server shuts down")} in {minutes} {(minutes == 1 ? "minute" : "minutes")}.";
        foreach (var s in sessions)
        {
            if (s.State != Native.ConnectState.Active) continue;
            var shown = false;
            try
            {
                shown = Workspace.Notices.Show(new Workspace.Notice
                {
                    SessionId = s.Id,
                    Kind = "power",
                    Icon = action == "signout" ? "signout" : "clock",
                    Title = title,
                    Text = words,
                    Meta = "Your administrator  ·  " + Workspace.Notices.Clock(DateTime.Now),
                    Button = action == "signout" ? "Sign out now" : "OK",
                    Seconds = minutes * 60,
                    EndsAt = at,
                    CountdownLabel = action == "signout" ? "Signing out in" : action == "restart" ? "Restarting in" : "Shutting down in",
                    ShowBar = false,
                    SignOutAtEnd = action == "signout",
                    Closable = action != "signout",
                });
            }
            catch (Exception e) { Log.Write($"power notice for {s.User} failed: {e.Message}"); }
            if (!shown) shown = SessionTools.ShowMessage(s.Id, title, fallback, MessageApi.BoxSeconds);
            if (shown) warned++;
        }
        return warned;
    }

    /// <summary>Signs every session out at <paramref name="at"/> (+5 s) — also the ones the notice reached, in case it was closed early, and the disconnected ones.</summary>
    static CancellationTokenSource ScheduleSignOut(List<Native.WtsSession> sessions, DateTime at)
    {
        var cts = new CancellationTokenSource();
        var ids = sessions.Select(s => (s.Id, s.User, s.LogonTime)).ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                var wait = at.AddSeconds(5) - DateTime.Now;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, cts.Token);
                var now = Native.Sessions();
                foreach (var (id, user, logon) in ids)
                {
                    var s = now.FirstOrDefault(x => x.Id == id);
                    if (s is null || !s.User.Equals(user, StringComparison.OrdinalIgnoreCase) || s.LogonTime != logon) continue;   // a new sign-in under the same number
                    if (SessionTools.LogOff(id)) Log.Write($"power: {user} (session {id}) was signed out");
                }
                lock (Gate) { if (pending is { Action: "signout" }) pending = null; }
            }
            catch (OperationCanceledException) { /* called off */ }
            catch (Exception e) { Log.Write($"power: the sign-out failed: {e.Message}"); }
        });
        return cts;
    }

    // ───────── Windows: InitiateSystemShutdownEx / AbortSystemShutdown ─────────

    /// <summary>Asks Windows to shut down or restart in <paramref name="seconds"/>. Programs are closed by force at the end. Returns a sentence when Windows refused.</summary>
    static string? Shutdown(bool reboot, int seconds, string text)
    {
        const uint PlannedMaintenance = 0x80040001;   // SHTDN_REASON_FLAG_PLANNED | SHTDN_REASON_MAJOR_APPLICATION | SHTDN_REASON_MINOR_MAINTENANCE
        if (!EnableShutdownPrivilege()) return "SI Remote is not allowed to shut this server down (the shutdown privilege is missing).";
        var message = text.Length > 0 ? text : (reboot ? "Your administrator is restarting this server. Please save your work." : "Your administrator is shutting this server down. Please save your work.");
        if (InitiateSystemShutdownExW(null, message, (uint)Math.Max(0, seconds), true, reboot, PlannedMaintenance)) return null;
        var code = Marshal.GetLastWin32Error();
        Log.Write($"power: InitiateSystemShutdownEx failed (Windows error {code})");
        return code == 1190   // ERROR_SHUTDOWN_IS_SCHEDULED
            ? "A shutdown is already scheduled on this server. Cancel it first."
            : $"Windows did not accept the request (error {code}). Try again, or do it on the server itself.";
    }

    static bool EnableShutdownPrivilege()
    {
        const uint TokenAdjustPrivileges = 0x0020, TokenQuery = 0x0008, PrivilegeEnabled = 0x00000002;
        try
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            if (!OpenProcessToken(me.Handle, TokenAdjustPrivileges | TokenQuery, out var token)) return false;
            try
            {
                if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out var luid)) return false;
                var tp = new TokenPrivileges { PrivilegeCount = 1, Luid = luid, Attributes = PrivilegeEnabled };
                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
                return Marshal.GetLastWin32Error() == 0;   // ERROR_NOT_ALL_ASSIGNED (1300) means the account does not hold it
            }
            finally { CloseHandle(token); }
        }
        catch (Exception e) { Log.Write($"power: the shutdown privilege could not be enabled: {e.Message}"); return false; }
    }

    /// <summary>TOKEN_PRIVILEGES with one LUID_AND_ATTRIBUTES. Pack = 4: the LUID sits right after the count (offset 4), as Windows lays it out.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public long Luid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool InitiateSystemShutdownExW(string? machineName, string? message, uint timeoutSeconds, bool forceAppsClosed, bool rebootAfterShutdown, uint reason);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool AbortSystemShutdownW(string? machineName);

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool LookupPrivilegeValueW(string? systemName, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    static extern bool CloseHandle(IntPtr handle);

    // ───────── words and small helpers ─────────

    static string Word(string action) => action switch { "restart" => "Restart", "shutdown" => "Shut down", _ => "Sign everyone out" };
    static string Past(string action) => action switch { "restart" => "Restart", "shutdown" => "Shut down", _ => "Sign out" };

    static string OneLine(string text, int max)
    {
        var line = text.Replace('\n', ' ');
        return line.Length > max ? line[..max] + "…" : line;
    }

    static readonly int OwnSession = ReadOwnSession();
    static int ReadOwnSession()
    {
        try
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            return me.SessionId;
        }
        catch (Exception) { return 0; }
    }

    static string? Str(JsonObject o, string key)
    {
        try
        {
            if (o[key] is JsonValue v && v.TryGetValue<string>(out var s)) return s.Length > 2000 ? s[..2000] : s;
            return null;
        }
        catch { return null; }
    }

    static int? Int(JsonObject o, string key)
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
}
