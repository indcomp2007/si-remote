using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using SIRemote.Monitor;

namespace SIRemote.Workspace;

/// <summary>
/// Builds the SI Remote notice windows (E4–E8) and shows them in a person's Remote Desktop session. The monitor (SYSTEM) writes one
/// JSON file per notice into &lt;DataDir&gt;\notices and starts "SIRemoteServer.exe --notice &lt;file&gt;" as that person; NoticeApp reads it.
/// Texts and looks: docs/CONTRACT-1.6-windows.md §4 and the boards AdminMessage / AccessChanged / OutsideHours / PcNotAllowed / NotAvailable.
/// </summary>
internal static class Notices
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static volatile bool folderReady;

    static string NoticeDir => Path.Combine(ServerConfig.DataDir, "notices");

    /// <summary>
    /// Fills <see cref="Notice.Id"/> and <see cref="Notice.EndsAt"/>, writes the notice file and starts the notice window as the person.
    /// Returns false when the session is not an active, interactive desktop or the window could not be started. A sign-out that the
    /// notice carries (<see cref="Notice.SignOutAtEnd"/>) is registered with <see cref="WorkspaceHost"/> first, so it happens even if the window cannot be shown.
    /// </summary>
    public static bool Show(Notice n)
    {
        try
        {
            // Only an active, interactive session can show a window (state Active only; disconnected gets nothing).
            var session = Native.Sessions().FirstOrDefault(s => s.Id == n.SessionId);
            if (session is null || session.State != Native.ConnectState.Active) return false;

            if (string.IsNullOrEmpty(n.Id))
                n.Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
            if (n.Seconds > 0 && n.EndsAt == default) n.EndsAt = DateTime.Now.AddSeconds(n.Seconds);

            // Register the backup sign-out before showing, so the person is signed out even if the window fails to start.
            if (n.SignOutAtEnd && n.EndsAt != default) WorkspaceHost.RegisterSignOut(n.SessionId, n.EndsAt);

            EnsureFolder();
            var file = Path.Combine(NoticeDir, n.Id + ".json");
            try
            {
                File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(n, Json));
                File.Move(file + ".tmp", file, true);
            }
            catch (Exception e) { Log.Write($"could not write a notice: {e.Message}"); return false; }

            var pid = SessionLauncher.StartAsUser(session.Id, ServerConfig.ExePath, $"--notice \"{file}\"");
            if (pid == 0) return false;
            WorkspaceHost.NoteNoticePid(pid);
            return true;
        }
        catch (Exception e) { Log.Write($"notice could not be shown: {e.Message}"); return false; }
    }

    // ───────── the notices of §4 ─────────

    /// <summary>E7 — "Message from your administrator".</summary>
    public static bool Message(int sessionId, string text, string company)
    {
        if (text.Length > 300) text = text[..300];
        return Show(new Notice
        {
            SessionId = sessionId,
            Kind = "message",
            Icon = "chat",
            Title = "Message from your administrator",
            Text = text,
            Meta = $"{company}  ·  {Clock(DateTime.Now)}",
            Button = "OK",
        });
    }

    /// <summary>E5 — the 60-second sign-out warning. <paramref name="reason"/> is "admin" or "access".</summary>
    public static bool SignOutWarning(int sessionId, int seconds, string reason)
    {
        var admin = string.Equals(reason, "admin", StringComparison.OrdinalIgnoreCase);
        return Show(new Notice
        {
            SessionId = sessionId,
            Kind = "access-changed",
            Icon = "signout",
            Title = admin ? "You are being signed out" : "Your access has changed",
            Text = admin
                ? "Your administrator is signing you out. Save your work now."
                : "Your administrator changed what you can use. You will be signed out shortly so the change can apply. Save your work now.",
            Button = "Sign out now",
            Seconds = seconds,
            CountdownLabel = admin ? "Signing out in" : "",
            ShowBar = true,
            SignOutAtEnd = true,
            Closable = false,
        });
    }

    /// <summary>A plain notice with the "info" icon (used for the program-limit messages).</summary>
    public static bool Info(int sessionId, string title, string text) =>
        Show(new Notice { SessionId = sessionId, Kind = "info", Icon = "info", Title = title, Text = text, Button = "OK" });

    /// <summary>E4 — "Not available for your account".</summary>
    public static bool NotAvailable(int sessionId, string? text = null) =>
        Show(new Notice
        {
            SessionId = sessionId,
            Kind = "not-available",
            Icon = "lock",
            Title = "Not available for your account",
            Text = text ?? "Your administrator has not given this account access to that. If you need it, ask your administrator.",
            Button = "OK",
        });

    // ───────── working hours and allowed PCs (built here, shown by the host) ─────────

    /// <summary>The "Working hours end at …" warning. <paramref name="endsAt"/> is today's end-of-hours time.</summary>
    public static bool HoursWarning(int sessionId, DateTime endsAt)
    {
        var seconds = Math.Max(1, (int)(endsAt - DateTime.Now).TotalSeconds);
        return Show(new Notice
        {
            SessionId = sessionId,
            Kind = "hours-warning",
            Icon = "clock",
            Title = $"Working hours end at {Clock(endsAt)}",
            Text = "Please save your work and close your programs. You will be signed out automatically.",
            Button = "OK",
            Seconds = seconds,
            EndsAt = endsAt,
            CountdownLabel = "Signed out in",
            SignOutAtEnd = true,
        });
    }

    /// <summary>The "Working hours are over" sign-out (45 s), shown to a session that is present outside its hours.</summary>
    public static bool HoursOver(int sessionId, string from, string to, bool[] days) =>
        Show(new Notice
        {
            SessionId = sessionId,
            Kind = "hours-over",
            Icon = "signout",
            Title = "Working hours are over",
            Text = $"You are being signed out. Your hours are {HoursSentence(from, to, days)}. If you need to work now, ask your administrator.",
            Button = "Sign out now",
            Seconds = 45,
            CountdownLabel = "Signing out in",
            SignOutAtEnd = true,
            Closable = false,
        });

    /// <summary>E8 — "This PC is not allowed" (15 s, then sign out, no visible countdown).</summary>
    public static bool PcNotAllowed(int sessionId, string pc) =>
        Show(new Notice
        {
            SessionId = sessionId,
            Kind = "pc-not-allowed",
            Icon = "pc",
            Title = "This PC is not allowed for your account",
            Text = $"Your administrator has allowed this account only on certain PCs. You are on {pc}.\nIf you need to work from this PC, ask your administrator.",
            Pc = pc,
            Button = "OK",
            Seconds = 15,
            CountdownLabel = "",
            SignOutAtEnd = true,
        });

    // ───────── text helpers (server local time) ─────────

    /// <summary>A time as "7:00 pm" (lower-case am/pm, server local time).</summary>
    public static string Clock(DateTime t) =>
        t.ToString("h:mm tt", CultureInfo.InvariantCulture).Replace("AM", "am").Replace("PM", "pm");

    /// <summary>"9:00 am to 7:00 pm, Monday to Saturday".</summary>
    public static string HoursSentence(string from, string to, bool[] days) =>
        $"{ClockHm(from)} to {ClockHm(to)}, {DaysSentence(days)}";

    static string ClockHm(string hm)
    {
        return DateTime.TryParseExact(hm, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? Clock(t) : hm;
    }

    static readonly string[] DayNames = { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };

    /// <summary>"Monday to Saturday" for one run of days, otherwise "Monday, Wednesday and Friday".</summary>
    public static string DaysSentence(bool[] days)
    {
        var on = new List<int>();
        for (var i = 0; i < 7 && i < days.Length; i++) if (days[i]) on.Add(i);
        if (on.Count == 0) return "no days";
        if (on.Count == 1) return DayNames[on[0]];
        var contiguous = on[^1] - on[0] + 1 == on.Count;
        if (contiguous) return $"{DayNames[on[0]]} to {DayNames[on[^1]]}";
        var names = on.Select(i => DayNames[i]).ToList();
        return string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
    }

    // ───────── the notices folder (Users read/execute; SYSTEM + Administrators full) ─────────

    static void EnsureFolder()
    {
        if (folderReady && Directory.Exists(NoticeDir)) return;
        var di = new DirectoryInfo(NoticeDir);
        if (!di.Exists) di.Create();
        try { FileSystemAclExtensions.SetAccessControl(di, FolderSecurity()); }
        catch (Exception e) { Log.Write($"notices folder permissions: {e.Message}"); }
        folderReady = true;
    }

    /// <summary>SYSTEM + Administrators full control, Users read/execute, no inherited rights. Shared with the workspace folder.</summary>
    public static DirectorySecurity FolderSecurity()
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var w in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(w, null),
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        return sec;
    }
}
