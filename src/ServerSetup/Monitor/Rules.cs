using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>Limit on how many copies of one program may run.</summary>
public sealed class AppLimit
{
    public bool Enabled { get; set; } = true;
    public string Exe { get; set; } = "";          // e.g. tally.exe
    public string Label { get; set; } = "";        // e.g. Tally
    public int PerUser { get; set; } = 1;          // default for everyone; 0 = no limit
    public int PerServer { get; set; }             // 0 = no server-wide limit (e.g. licence count)
    public string Action { get; set; } = "close";  // close | warn
    public List<string>? Exempt { get; set; }      // old versions only; moved into UserRule.Apps
}

public sealed class BrowserPolicy
{
    public bool ChromeMemorySaver { get; set; } = true;
    public int ChromeSavings { get; set; } = 1;          // 0 moderate, 1 balanced, 2 maximum
    public bool EdgeSleepingTabs { get; set; } = true;
    public int EdgeTimeoutSeconds { get; set; } = 300;
    public bool NoBackgroundApps { get; set; } = true;   // browsers stop when their last window closes
}

/// <summary>
/// Copy-and-paste levels, the same scale Windows uses for its clipboard-direction policies:
/// 0 off, 1 plain text, 2 text and images, 3 + rich text, 4 + HTML. 5 = no restriction (also files).
/// </summary>
public static class Clip
{
    public const int Off = 0, Everything = 5;
    public static bool Valid(int v) => v is >= 0 and <= 5;
}

/// <summary>One Windows user's exceptions on this server. Anything left null follows the server default.</summary>
public sealed class UserRule
{
    public string User { get; set; } = "";
    public bool Blocked { get; set; }                       // signed out within seconds of signing in
    public int? CopyOut { get; set; }                       // server → user's PC
    public int? PasteIn { get; set; }                       // user's PC → server
    public Dictionary<string, int> Apps { get; set; } = new(StringComparer.OrdinalIgnoreCase); // exe → -1 not allowed, 0 no limit, n copies
    public bool NoClipboard { get; set; }                   // old versions only; becomes CopyOut = PasteIn = 0

    // ── 1.6 ──
    public string Account { get; set; } = "";               // DOMAIN\name (or MACHINE\name); User stays the short name used to match sessions
    public string Mode { get; set; } = "full";              // full | workspace
    public string Style { get; set; } = "centre";           // centre | side
    public List<string> Tiles { get; set; } = new();        // ids from Policy.Workspace.Catalog
    public string OpenAtSignIn { get; set; } = "";          // a tile id, or empty
    public List<FolderShare> Folders { get; set; } = new();
    public WorkHours Hours { get; set; } = new();
    public PcList Pcs { get; set; } = new();
    public int Revision { get; set; }                       // goes up whenever what the workspace shows changes

    // ── 2.3 ──
    public bool Network { get; set; }                       // workspace: may see and use the network (shares, "Network" in folder windows); false = blocked

    // ── 2.6 ──
    /// <summary>What this person's PC may share with the server (files, printing, copy and paste); null, or null parts, follow the server's defaults (/api/share).</summary>
    public ShareRule? Share { get; set; }

    /// <summary>True when nothing differs from the server's defaults. Such a rule is not stored.</summary>
    public bool IsDefault() =>
        !Blocked && CopyOut is null && PasteIn is null && Apps.Count == 0 &&
        Mode == "full" && !Hours.On && Pcs.Mode == "any" && Tiles.Count == 0 && Folders.Count == 0 && !Network && (Share is null || Share.IsDefault());

    /// <summary>The part of a rule that changes what the workspace shows (and so needs a new sign-in to apply).</summary>
    public string WorkspaceSignature() =>
        string.Join("|", Mode, Style, string.Join(",", Tiles), OpenAtSignIn,
            string.Join(",", Folders.Select(f => $"{f.Letter}={f.Path}={f.Access}={f.Name}")), Network ? "net" : "");
}

/// <summary>
/// 2.6: one person's sharing choices. Each part is null when the person follows the server's default. Clipboard: "on" (everything, files too),
/// "text" (text, pictures and formatted text but no files = the Windows clipboard level 4), "off".
/// </summary>
public sealed class ShareRule
{
    public bool? Transfer { get; set; }       // files: the one transfer folder of the PC shows as a drive on the server
    public bool? Print { get; set; }          // the PC's printers show on the server
    public string? Clipboard { get; set; }    // on | text | off

    public bool IsDefault() => Transfer is null && Print is null && Clipboard is null;
    public static bool ValidClipboard(string? v) => v is "on" or "text" or "off";
}

/// <summary>2.6: what a PC may share with the server, after the server default and the person's own choice are put together.</summary>
public readonly record struct ShareSettings(bool Transfer, bool Print, string Clipboard)
{
    /// <summary>The clipboard level that means "text but no files" (text, pictures, formatted text and HTML; see <see cref="Clip"/>).</summary>
    public const int TextLevel = 4;

    public static string ClipboardOf(int copy, int paste) =>
        copy == Clip.Off && paste == Clip.Off ? "off" : copy >= Clip.Everything && paste >= Clip.Everything ? "on" : "text";

    /// <summary>The copy/paste levels for a clipboard word. "text" needs a Windows that can limit the clipboard by level; elsewhere it is "on".</summary>
    public static (int Copy, int Paste) LevelsOf(string clipboard) => clipboard switch
    {
        "off" => (Clip.Off, Clip.Off),
        "text" when OsInfo.ClipboardDirections => (TextLevel, TextLevel),
        _ => (Clip.Everything, Clip.Everything),
    };

    public Dictionary<string, object?> ToJson() => new() { ["transfer"] = Transfer, ["print"] = Print, ["clipboard"] = Clipboard };
}

/// <summary>What Remote Desktop may carry between users' PCs and this server, for everyone.</summary>
public sealed class RedirectionPolicy
{
    public int CopyOut { get; set; } = Clip.Everything;
    public int PasteIn { get; set; } = Clip.Everything;
    public bool Drives { get; set; } = true;
    public bool Printers { get; set; } = true;
    public bool Clipboard { get; set; } = true;             // old versions only; false becomes CopyOut = PasteIn = 0
}

/// <summary>Who may reach this server's Remote Desktop port directly, without SI Remote.</summary>
public sealed class RdpPortPolicy
{
    public string Mode { get; set; } = "open";            // open | allowlist | closed
    public List<string> AllowFrom { get; set; } = new();  // IPv4 addresses or ranges like 45.249.164.0/24
}

public sealed class Policy
{
    public RdpPortPolicy Port { get; set; } = new();
    public List<UserRule> Users { get; set; } = new();
    public RedirectionPolicy Redirection { get; set; } = new();
    public List<AppLimit> Apps { get; set; } = new();     // 4.5: every program starts with no limit, Tally included
    public BrowserPolicy Browsers { get; set; } = new();
    public WorkspaceSettings Workspace { get; set; } = new();      // 1.6
    public SecurityPolicy Security { get; set; } = new();          // 1.6
    public SeatPolicy Seats { get; set; } = new();                 // 1.9
    public string UpdatedBy { get; set; } = "default";
    public DateTime UpdatedAt { get; set; }

    /// <summary>Converts settings written by older versions to the current shape.</summary>
    public void Upgrade()
    {
        Users ??= new();
        Redirection ??= new();
        Apps ??= new();
        Browsers ??= new();
        Port ??= new();
        Port.AllowFrom ??= new();
        Workspace ??= new();
        Workspace.Catalog ??= new();
        Security ??= new();
        Security.Mail ??= new();
        // 4.6: the e-mail for sign-ins without SI Remote is switched off once at the update; an admin can switch it on again per server
        if (!Security.Mail.M2Off46) { Security.Mail.M2 = false; Security.Mail.M2Off46 = true; }
        if (!Security.AutoBlockOff49) { Security.AutoBlock = false; Security.AutoBlockOff49 = true; }   // 4.9: no timed blocks
        Security.Mail.To = MailKinds.CleanTo(Security.Mail.To);
        Security.Blocked ??= new();
        Seats ??= new();
        if (!Redirection.Clipboard) { Redirection.CopyOut = Clip.Off; Redirection.PasteIn = Clip.Off; Redirection.Clipboard = true; }
        foreach (var u in Users)
        {
            u.Apps = new Dictionary<string, int>(u.Apps ?? new(), StringComparer.OrdinalIgnoreCase);
            if (u.NoClipboard) { u.CopyOut = Clip.Off; u.PasteIn = Clip.Off; u.NoClipboard = false; }
            u.Account ??= "";
            if (u.Mode is not ("full" or "workspace")) u.Mode = "full";
            if (u.Style is not ("centre" or "side")) u.Style = "centre";
            u.Tiles ??= new();
            u.OpenAtSignIn ??= "";
            u.Folders ??= new();
            u.Hours ??= new();
            if (u.Hours.Days is not { Length: 7 }) u.Hours.Days = new[] { true, true, true, true, true, true, false };
            u.Pcs ??= new();
            u.Pcs.Names ??= new();
            u.Pcs.Ids ??= new();
            if (u.Pcs.Mode is not ("any" or "only")) u.Pcs.Mode = "any";
            // 2.6: a sharing choice that is not a known word follows the default; an all-default object is dropped
            if (u.Share is not null)
            {
                if (u.Share.Clipboard is not null && !ShareRule.ValidClipboard(u.Share.Clipboard)) u.Share.Clipboard = null;
                if (u.Share.IsDefault()) u.Share = null;
            }
        }
        foreach (var a in Apps)
        {
            foreach (var name in a.Exempt ?? new())
            {
                var u = Users.FirstOrDefault(x => x.User.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (u is null) Users.Add(u = new UserRule { User = name });
                u.Apps.TryAdd(a.Exe, 0);
            }
            a.Exempt = null;
        }
    }

    public UserRule? RuleFor(string user) => Users.FirstOrDefault(u => u.User.Equals(user, StringComparison.OrdinalIgnoreCase));

    /// <summary>-1 not allowed, 0 no limit, n copies.</summary>
    public int LimitFor(AppLimit app, string user) =>
        RuleFor(user) is { } r && r.Apps.TryGetValue(app.Exe, out var v) ? v : app.PerUser;

    public (int Copy, int Paste) ClipFor(string user)
    {
        var r = RuleFor(user);
        // 2.6: the person's one-word clipboard choice (Sharing card) wins over the two direction levels when it is set
        if (r?.Share?.Clipboard is { } word && ShareRule.ValidClipboard(word)) return ShareSettings.LevelsOf(word);
        return (r?.CopyOut ?? Redirection.CopyOut, r?.PasteIn ?? Redirection.PasteIn);
    }

    // ───────── 2.6: sharing (files, printing, copy and paste) ─────────

    /// <summary>The server's defaults, as every PC of this server gets them in its check-in answer: drives, printers and the clipboard word of the levels.</summary>
    public ShareSettings ShareDefaults() =>
        new(Redirection.Drives, Redirection.Printers, ShareSettings.ClipboardOf(Redirection.CopyOut, Redirection.PasteIn));

    /// <summary>One person's sharing: their own choice where they have one, else the server's default.</summary>
    public ShareSettings ShareFor(string user)
    {
        var d = ShareDefaults();
        var s = RuleFor(user)?.Share;
        if (s is null) return d;
        var clip = s.Clipboard is { } w && ShareRule.ValidClipboard(w) ? w : d.Clipboard;
        if (clip == "text" && !OsInfo.ClipboardDirections) clip = "on";   // this Windows cannot keep files out while letting text through
        return new ShareSettings(s.Transfer ?? d.Transfer, s.Print ?? d.Print, clip);
    }
}

public sealed record RuleEvent(DateTime Time, string User, string App, string Action, string Detail);

public sealed record AppCount(string App, string Exe, string User, int Count, int Limit);

/// <summary>Stores the admin's rules and enforces them every 2 seconds.</summary>
internal sealed class Enforcer
{
    public static readonly int[] EdgeTimeouts = { 30, 300, 900, 1800, 3600, 7200, 10800, 21600, 43200 };
    static readonly Regex ExeRe = new(@"^[\w][\w .\-]{0,60}\.exe$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    const int GraceSeconds = 60; // only copies started this recently are ever closed, so nobody loses open work
    const string TsPolicy = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";

    readonly object gate = new();
    readonly string policyPath = Path.Combine(ServerConfig.DataDir, "policy.json");
    readonly string eventsPath = Path.Combine(ServerConfig.DataDir, "rule-events.json");
    Policy policy;
    List<RuleEvent> events = new();
    List<AppCount> counts = new();
    readonly HashSet<int> handled = new();
    DateTime machineAppliedAt = DateTime.MinValue;
    (int Copy, int Paste) machineClip = (Clip.Everything, Clip.Everything);
    ShareSettings machineShare = new(true, true, "on");   // 2.6: what the machine-wide values allow (drives, printers, clipboard word)

    public Enforcer()
    {
        Directory.CreateDirectory(ServerConfig.DataDir);
        policy = Load<Policy>(policyPath) ?? new Policy { UpdatedAt = DateTime.Now };
        policy.Upgrade();
        if (policy.Port.Mode == "open" && Firewall.LegacyBlockExists()) policy.Port.Mode = "closed"; // keep what Server Setup's checkbox did
        events = Load<List<RuleEvent>>(eventsPath) ?? new();
        Save(policyPath, policy);
    }

    static T? Load<T>(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default; }
        catch (Exception e) { Log.Write($"could not read {path}: {e.Message}"); return default; }
    }

    static void Save(string path, object o)
    {
        try { File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(o, Json)); File.Move(path + ".tmp", path, true); }
        catch (Exception e) { Log.Write($"could not write {path}: {e.Message}"); }
    }

    public object State()
    {
        lock (gate) return new
        {
            policy, counts, events = events.AsEnumerable().Reverse().Take(200).ToList(),
            edgeTimeouts = EdgeTimeouts, graceSeconds = GraceSeconds,
            clipboardDirections = OsInfo.ClipboardDirections, os = OsInfo.Description,
            rdpPort = Firewall.RdpPort(), portApplied = Firewall.LastResult,
        };
    }

    // ───────── 1.6: helpers for the API modules and the workspace host ─────────

    /// <summary>The rules as they are now. Treat the result as read-only; change rules with <see cref="Mutate"/>.</summary>
    public Policy Snapshot()
    {
        lock (gate) return policy;
    }

    /// <summary>
    /// Changes the rules in one step. <paramref name="change"/> works on a private copy; when it returns an error message nothing is stored.
    /// Otherwise the copy replaces the rules, is saved, and every part of the monitor that applies rules re-applies them soon.
    /// </summary>
    public string? Mutate(Func<Policy, string?> change, string who, string summary)
    {
        lock (gate)
        {
            Policy copy;
            try { copy = JsonSerializer.Deserialize<Policy>(JsonSerializer.Serialize(policy, Json), Json)!; }
            catch (Exception e) { Log.Write($"rules copy failed: {e.Message}"); return "The settings could not be changed. Try again."; }
            copy.Upgrade();
            var error = change(copy) ?? Validate(copy);
            if (error is not null) return error;
            copy.UpdatedBy = who;
            copy.UpdatedAt = DateTime.Now;
            policy = copy;
            Save(policyPath, policy);
            machineAppliedAt = DateTime.MinValue;
            userClipApplied.Clear();
            userShareApplied.Clear();   // 2.6
        }
        Log.Write($"rules updated by {who}: {summary}");
        AddEvent(who, "Rules", "Changed", summary);
        return null;
    }

    /// <summary>Adds a line to the log of rule actions (shown under Rules in the dashboard).</summary>
    public void Event(string user, string app, string action, string detail) => AddEvent(user, app, action, detail);

    /// <summary>
    /// Stores a whole policy sent by an older dashboard page (1.5 posted everything). Parts a 1.5 page cannot know about are kept:
    /// the workspace and security sections, and every person's 1.6 fields, are taken from the stored rules when the body does not contain them.
    /// </summary>
    public string? UpdateFromBody(string body, string who)
    {
        Policy? incoming;
        System.Text.Json.Nodes.JsonNode? raw;
        try
        {
            if (body.Length > 64_000) return "The settings could not be read.";
            incoming = JsonSerializer.Deserialize<Policy>(body, Json);
            raw = System.Text.Json.Nodes.JsonNode.Parse(body);
        }
        catch { return "The settings could not be read."; }
        if (incoming is null || raw is not System.Text.Json.Nodes.JsonObject top) return "The settings could not be read.";

        Policy current;
        lock (gate) current = policy;
        if (!top.ContainsKey("workspace")) incoming.Workspace = current.Workspace;
        if (!top.ContainsKey("security")) incoming.Security = current.Security;
        incoming.Seats = current.Seats;                        // 1.9: the seat limit and the Network switch change only through /api/settings (main administrator)
        incoming.Security ??= current.Security;
        incoming.Security.ShowNetwork = current.Security.ShowNetwork;
        var rawUsers = top["users"] as System.Text.Json.Nodes.JsonArray;
        for (var i = 0; i < incoming.Users.Count; i++)
        {
            var u = incoming.Users[i];
            var has16 = rawUsers is not null && i < rawUsers.Count && rawUsers[i] is System.Text.Json.Nodes.JsonObject ro && ro.ContainsKey("mode");
            var old = current.RuleFor(u.User);
            if (!has16 && old is not null)
            {
                u.Account = old.Account; u.Mode = old.Mode; u.Style = old.Style; u.Tiles = old.Tiles; u.OpenAtSignIn = old.OpenAtSignIn;
                u.Folders = old.Folders; u.Hours = old.Hours; u.Pcs = old.Pcs; u.Revision = old.Revision;
            }
            // 2.3: a page older than 2.3 does not send "network"; the stored value stays
            if (old is not null && !(rawUsers is not null && i < rawUsers.Count && rawUsers[i] is System.Text.Json.Nodes.JsonObject rn && rn.ContainsKey("network"))) u.Network = old.Network;
            // 2.6: a page older than 2.6 does not send "share"; the stored value stays
            if (old is not null && !(rawUsers is not null && i < rawUsers.Count && rawUsers[i] is System.Text.Json.Nodes.JsonObject rs && rs.ContainsKey("share"))) u.Share = old.Share;
        }
        return Update(incoming, who);
    }

    /// <summary>Validates and stores a policy sent from the dashboard. Returns an error message, or null.</summary>
    public string? Update(Policy p, string who)
    {
        var error = Validate(p);
        if (error is not null) return error;
        p.UpdatedBy = who;
        p.UpdatedAt = DateTime.Now;
        lock (gate)
        {
            policy = p;
            Save(policyPath, policy);
            machineAppliedAt = DateTime.MinValue; // re-apply machine settings now
            userClipApplied.Clear();
            userShareApplied.Clear();   // 2.6              // and each signed-in user's copy/paste settings
        }
        Log.Write($"rules updated by {who}");
        AddEvent(who, "Rules", "Changed", "Rules were updated.");
        return null;
    }

    /// <summary>
    /// Checks and tidies a whole policy (the 1.5 rules: program limits, copy/paste levels, port settings, browser memory; and drops rules that only repeat the defaults).
    /// The 1.6 sections are checked in detail by AccountsApi before it asks <see cref="Mutate"/> to store them. Returns an error message, or null.
    /// </summary>
    public static string? Validate(Policy p)
    {
        if (p.Apps is null || p.Browsers is null) return "Missing settings.";
        p.Upgrade();
        if (p.Apps.Count > 200) return "Up to 200 programs can have limits.";
        foreach (var a in p.Apps)
        {
            a.Exe = (a.Exe ?? "").Trim().ToLowerInvariant();
            a.Label = string.IsNullOrWhiteSpace(a.Label) ? a.Exe : a.Label.Trim()[..Math.Min(40, a.Label.Trim().Length)];
            if (!ExeRe.IsMatch(a.Exe)) return $"\"{a.Exe}\" is not a program file name like tally.exe.";
            if (a.PerUser is < 0 or > 20) return $"{a.Label}: copies per user must be 0–20.";
            if (a.PerServer is < 0 or > 500) return $"{a.Label}: copies on the server must be 0–500.";
            if (a.Action is not ("close" or "warn")) return $"{a.Label}: unknown action.";
        }
        if (p.Apps.GroupBy(a => a.Exe).Any(g => g.Count() > 1)) return "Each program can be listed only once.";
        if (!Clip.Valid(p.Redirection.CopyOut) || !Clip.Valid(p.Redirection.PasteIn)) return "Unknown copy and paste setting.";

        var known = p.Apps.Select(a => a.Exe).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var u in p.Users)
        {
            u.User = (u.User ?? "").Trim();
            if (u.CopyOut is int c && !Clip.Valid(c)) return $"{u.User}: unknown copy setting.";
            if (u.PasteIn is int v && !Clip.Valid(v)) return $"{u.User}: unknown paste setting.";
            u.Apps = u.Apps.Where(x => known.Contains(x.Key)).ToDictionary(x => x.Key.ToLowerInvariant(), x => x.Value, StringComparer.OrdinalIgnoreCase);
            if (u.Apps.Values.Any(x => x is < -1 or > 20)) return $"{u.User}: program limits must be Not allowed, No limit or 1–20 copies.";
        }
        p.Users = p.Users
            .Where(u => u.User.Length is > 0 and <= 64 && !u.IsDefault())
            .GroupBy(u => u.User, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(500).ToList();

        p.Port.Mode = (p.Port.Mode ?? "open").Trim().ToLowerInvariant();
        if (p.Port.Mode is not ("open" or "allowlist" or "closed")) return "Unknown setting for the Remote Desktop port.";
        p.Port.AllowFrom = p.Port.AllowFrom.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (p.Port.AllowFrom.Count > 50) return "Up to 50 allowed addresses.";
        foreach (var a in p.Port.AllowFrom) if (Firewall.ParseV4(a) is null) return $"\"{a}\" is not an IPv4 address or range like 45.249.164.48 or 45.249.164.0/24.";
        if (p.Port.Mode == "allowlist" && p.Port.AllowFrom.Count == 0) return "Add at least one address, or choose another Remote Desktop port setting.";
        if (p.Browsers.ChromeSavings is < 0 or > 2) return "Chrome memory saving must be moderate, balanced or maximum.";
        if (!EdgeTimeouts.Contains(p.Browsers.EdgeTimeoutSeconds)) return "Edge sleep time is not one Edge supports.";
        if (p.Seats.Max is < 0 or > 1000) return "The number of people must be between 0 and 1000.";
        return null;
    }

    void AddEvent(string user, string app, string action, string detail)
    {
        lock (gate)
        {
            events.Add(new RuleEvent(DateTime.Now, user, app, action, detail));
            var cut = DateTime.Now.AddDays(-31);
            events = events.Where(e => e.Time >= cut).TakeLast(2000).ToList();
            Save(eventsPath, events);
        }
    }

    // ───────── enforcement ─────────

    public void Tick()
    {
        Policy p;
        lock (gate) p = policy;
        if ((DateTime.Now - machineAppliedAt).TotalMinutes >= 10)
        {
            ApplyBrowserPolicy(p.Browsers);
            ApplyMachineRedirection(p);
            var fw = Firewall.Apply(p.Port);
            if (fw is not null) AddEvent("SI Remote", "Remote Desktop port", fw.Value.Ok ? "Changed" : "Failed", fw.Value.Message);
            machineAppliedAt = DateTime.Now;
        }

        var sessions = Native.Sessions();
        EnforceUsers(p, sessions);
        try { Workspace.WorkspaceHost.Tick(p, sessions, this); }   // 1.6: workspace shell, working hours, allowed PCs, folder drives, notices
        catch (Exception e) { Log.Write($"workspace check failed: {e.Message}"); }
        try { SeatGuard.Tick(p, sessions, this); }   // 1.9: limit on people signed in at one time
        catch (Exception e) { Log.Write($"seat check failed: {e.Message}"); }
        try { SingleSession.Tick(p, sessions, this); }   // 2.4.2: one session per person
        catch (Exception e) { Log.Write($"one-session check failed: {e.Message}"); }

        var watched = p.Apps.Where(a => a.Enabled && a.Exe.Length > 0).ToList();
        if (watched.Count == 0) { lock (gate) counts = new(); return; }

        var users = sessions.ToDictionary(s => s.Id, s => s.User);
        var newCounts = new List<AppCount>();
        var alive = new HashSet<int>();

        foreach (var rule in watched)
        {
            var procs = new List<(Process P, string User, DateTime Start)>();
            foreach (var proc in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(rule.Exe)))
            {
                try
                {
                    if (proc.SessionId == 0 || !users.TryGetValue(proc.SessionId, out var u)) { proc.Dispose(); continue; }
                    procs.Add((proc, u, proc.StartTime));
                    alive.Add(proc.Id);
                }
                catch { proc.Dispose(); }
            }

            var toClose = new List<(Process P, string User, string Why)>();

            // copies per user: the oldest ones stay, newer ones over that user's limit are extra
            foreach (var g in procs.GroupBy(x => x.User, StringComparer.OrdinalIgnoreCase))
            {
                var limit = p.LimitFor(rule, g.Key);
                newCounts.Add(new AppCount(rule.Label, rule.Exe, g.Key, g.Count(), limit));
                if (limit == 0) continue;
                if (limit < 0)
                {
                    foreach (var x in g) toClose.Add((x.P, x.User, $"{rule.Label} is not allowed for your account"));
                    continue;
                }
                foreach (var extra in g.OrderBy(x => x.Start).Skip(limit))
                    toClose.Add((extra.P, extra.User, $"Only {limit} {Plural(limit, "copy", "copies")} of {rule.Label} allowed for your account"));
            }

            // copies on the whole server (licence count); users with "No limit" are never closed for this
            if (rule.PerServer > 0)
            {
                var remaining = procs.Where(x => !toClose.Any(c => c.P.Id == x.P.Id)).OrderBy(x => x.Start).ToList();
                var over = remaining.Count - rule.PerServer;
                foreach (var extra in remaining.AsEnumerable().Reverse().Where(x => p.LimitFor(rule, x.User) != 0).Take(Math.Max(0, over)))
                    toClose.Add((extra.P, extra.User, $"All {rule.PerServer} {rule.Label} {Plural(rule.PerServer, "copy", "copies")} allowed on this server are in use"));
            }

            foreach (var (proc, user, why) in toClose)
            {
                var id = proc.Id;
                if (handled.Contains(id)) continue;
                handled.Add(id);
                var age = (DateTime.Now - procs.First(x => x.P.Id == id).Start).TotalSeconds;
                if (rule.Action == "close" && age <= GraceSeconds)
                {
                    try
                    {
                        proc.Kill(true);
                        Notify(proc.SessionId, $"{rule.Label} was not opened",
                            $"{why}, so the new copy was closed.\n\nIf {rule.Label} is already open, switch to it on your taskbar.");
                        AddEvent(user, rule.Label, "Closed", why);
                    }
                    catch (Exception e) { AddEvent(user, rule.Label, "Failed", $"Could not close the extra copy: {e.Message}"); }
                }
                else
                {
                    Notify(proc.SessionId, $"{rule.Label}: over the limit",
                        $"{why}. Please close the extra {rule.Label} window after saving your work.");
                    AddEvent(user, rule.Label, "Warned", why + (rule.Action == "close" ? " (already running, left open)" : ""));
                }
            }
            foreach (var x in procs) x.P.Dispose();
        }
        handled.IntersectWith(alive);
        lock (gate) counts = newCounts.OrderBy(c => c.App).ThenByDescending(c => c.Count).ToList();
    }

    static string Plural(int n, string one, string many) => n == 1 ? one : many;

    // ───────── per-user restrictions ─────────

    readonly HashSet<int> signingOut = new(), clipboardNoted = new();
    readonly Dictionary<string, (int Copy, int Paste)> userClipApplied = new(StringComparer.OrdinalIgnoreCase);

    void EnforceUsers(Policy p, List<Native.WtsSession> sessions)
    {
        var live = sessions.Select(s => s.Id).ToHashSet();
        signingOut.IntersectWith(live);
        clipboardNoted.IntersectWith(live);

        foreach (var s in sessions)
        {
            var r = p.RuleFor(s.User);
            if (r is { Blocked: true } && s.State != Native.ConnectState.Disconnected && signingOut.Add(s.Id))
            {
                Notify(s.Id, "Access blocked", "Your administrator has blocked your access to this server. You will be signed out now.");
                var id = s.Id;
                _ = Task.Run(async () => { await Task.Delay(8000); WTSLogoffSession(IntPtr.Zero, id, false); });
                AddEvent(s.User, "Sign-in", "Signed out", "This user is blocked on this server.");
            }
            else if (r is { Blocked: true } && s.State == Native.ConnectState.Disconnected && signingOut.Add(s.Id))
            {
                WTSLogoffSession(IntPtr.Zero, s.Id, false);
                AddEvent(s.User, "Sign-in", "Signed out", "Disconnected session of a blocked user was closed.");
            }

            var (copy, paste) = p.ClipFor(s.User);
            var bothOff = copy == Clip.Off && paste == Clip.Off;
            // On Windows that cannot separate the two directions, any "Off" means off.
            if (!OsInfo.ClipboardDirections && (copy == Clip.Off || paste == Clip.Off)) bothOff = true;

            if (bothOff && !(machineClip.Copy == Clip.Off && machineClip.Paste == Clip.Off))
            {
                // rdpclip.exe carries copy and paste (text and files) for a session; stopping it cuts both directions at once.
                foreach (var proc in Process.GetProcessesByName("rdpclip"))
                {
                    using (proc)
                    {
                        try { if (proc.SessionId == s.Id) proc.Kill(); } catch { }
                    }
                }
                if (clipboardNoted.Add(s.Id))
                    AddEvent(s.User, "Copy and paste", "Blocked", "Copy and paste between this user's PC and the server is off.");
            }
            ApplyUserClip(s, copy, paste);
            ApplyUserShare(s, p);
        }
        // 2.6: a person who signed out is forgotten here, so their values are written again at their next sign-in (the hive is new then)
        foreach (var gone in userShareApplied.Keys.Where(u => !sessions.Any(s => s.User.Equals(u, StringComparison.OrdinalIgnoreCase))).ToList())
            userShareApplied.Remove(gone);
        // 2.6: the sharing values of people who signed out, or who no longer differ from the default, come out of their hive again
        foreach (var sid in Workspace.ShellRegistry.ShareSids())
        {
            if (shareSidUser.TryGetValue(sid, out var who) && sessions.Any(s => s.User.Equals(who, StringComparison.OrdinalIgnoreCase)) && !p.ShareFor(who).Equals(machineShare)) continue;
            if (Workspace.ShellRegistry.HiveLoaded(sid)) Workspace.ShellRegistry.RemoveShare(sid);
        }
    }

    readonly Dictionary<string, ShareSettings> userShareApplied = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> shareSidUser = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 2.6: a person whose sharing differs from the server's default gets the "do not allow" policy values in their own hive (clipboard, printers,
    /// drives; tracked and taken out again by ShellRegistry). Windows reads the clipboard one per user; the drive and printer ones are documented
    /// for the machine only, so they are written best effort and the real per-person stop for those is the workspace (no "My PC" tile) and the PC's own defaults.
    /// </summary>
    void ApplyUserShare(Native.WtsSession s, Policy p)
    {
        var want = p.ShareFor(s.User);
        var def = machineShare;   // what the machine-wide values allow (the most anyone needs); a person allowed less gets their own values
        if (userShareApplied.TryGetValue(s.User, out var done) && done.Equals(want)) return;
        try
        {
            var sid = new NTAccount(string.IsNullOrEmpty(s.Domain) ? Environment.MachineName : s.Domain, s.User).Translate(typeof(SecurityIdentifier)).Value;
            if (!Workspace.ShellRegistry.HiveLoaded(sid)) return;   // profile not loaded yet; next pass
            shareSidUser[sid] = s.User;
            if (want.Equals(def)) Workspace.ShellRegistry.RemoveShare(sid);
            else Workspace.ShellRegistry.ApplyShare(sid, s.User, want, def);
            userShareApplied[s.User] = want;
        }
        catch (Exception e)
        {
            userShareApplied[s.User] = want;   // do not retry every 2 seconds
            Log.Write($"sharing settings for {s.User}: {e.Message}");
        }
    }

    /// <summary>
    /// Writes the user's own copy/paste levels into their registry hive (user-scope Remote Desktop policy).
    /// Windows applies the stricter of the machine and user settings, from the user's next connection.
    /// </summary>
    void ApplyUserClip(Native.WtsSession s, int copy, int paste)
    {
        if (!OsInfo.ClipboardDirections) return;
        var want = (Copy: copy < machineClip.Copy ? copy : -1, Paste: paste < machineClip.Paste ? paste : -1); // -1 = no user restriction needed
        if (userClipApplied.TryGetValue(s.User, out var done) && done == want) return;
        try
        {
            var sid = new NTAccount(string.IsNullOrEmpty(s.Domain) ? Environment.MachineName : s.Domain, s.User)
                .Translate(typeof(SecurityIdentifier)).Value;
            using var hive = Registry.Users.OpenSubKey(sid, true);
            if (hive is null) return; // profile not loaded yet; try again on the next pass
            using var k = hive.CreateSubKey(TsPolicy);
            if (want.Copy >= 0) k.SetValue("SCClipLevel", want.Copy, RegistryValueKind.DWord); else k.DeleteValue("SCClipLevel", false);
            if (want.Paste >= 0) k.SetValue("CSClipLevel", want.Paste, RegistryValueKind.DWord); else k.DeleteValue("CSClipLevel", false);
            userClipApplied[s.User] = want;
        }
        catch (Exception e)
        {
            userClipApplied[s.User] = want; // do not retry every 2 seconds
            Log.Write($"copy/paste settings for {s.User}: {e.Message}");
        }
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSLogoffSession(IntPtr server, int sessionId, bool wait);

    /// <summary>
    /// Machine-wide Remote Desktop settings. Copy and paste are set to the most permissive level anyone needs,
    /// so per-user settings (which can only restrict further) can give one user more than the default.
    /// </summary>
    void ApplyMachineRedirection(Policy p)
    {
        try
        {
            var levels = p.Users.Select(u => p.ClipFor(u.User)).Append((p.Redirection.CopyOut, p.Redirection.PasteIn)).ToList();
            var copy = levels.Max(x => x.Item1);
            var paste = levels.Max(x => x.Item2);
            machineClip = (copy, paste);
            var allOff = copy == Clip.Off && paste == Clip.Off;
            // 2.6: drives and printers likewise: machine-wide "off" only when nobody is allowed them (a person's own "on" needs the machine value clear)
            var anyDrives = p.Redirection.Drives || p.Users.Any(u => u.Share?.Transfer == true);
            var anyPrinters = p.Redirection.Printers || p.Users.Any(u => u.Share?.Print == true);
            var share = new ShareSettings(anyDrives, anyPrinters, ShareSettings.ClipboardOf(copy, paste));
            if (!share.Equals(machineShare)) { machineShare = share; userShareApplied.Clear(); }   // the per-person values are judged against these, so they are looked at again
            SetOrClear(TsPolicy, new()
            {
                ["fDisableClip"] = allOff ? 1 : null,
                ["SCClipLevel"] = allOff || copy >= Clip.Everything || !OsInfo.ClipboardDirections ? null : copy,
                ["CSClipLevel"] = allOff || paste >= Clip.Everything || !OsInfo.ClipboardDirections ? null : paste,
                ["fDisableCdm"] = anyDrives ? null : 1,      // users' drives (\\tsclient), file copy that way
                ["fDisableCpm"] = anyPrinters ? null : 1,    // users' printers
            });
        }
        catch (Exception e) { Log.Write($"redirection policy failed: {e.Message}"); }
    }

    // ───────── browser memory policies (machine-wide, HKLM\SOFTWARE\Policies) ─────────

    static void ApplyBrowserPolicy(BrowserPolicy b)
    {
        try
        {
            SetOrClear(@"SOFTWARE\Policies\Google\Chrome", new()
            {
                ["HighEfficiencyModeEnabled"] = b.ChromeMemorySaver ? 1 : null,
                ["MemorySaverModeSavings"] = b.ChromeMemorySaver ? b.ChromeSavings : null,
                ["BackgroundModeEnabled"] = b.NoBackgroundApps ? 0 : null,
            });
            SetOrClear(@"SOFTWARE\Policies\Microsoft\Edge", new()
            {
                ["SleepingTabsEnabled"] = b.EdgeSleepingTabs ? 1 : null,
                ["SleepingTabsTimeout"] = b.EdgeSleepingTabs ? b.EdgeTimeoutSeconds : null,
                ["BackgroundModeEnabled"] = b.NoBackgroundApps ? 0 : null,
                ["StartupBoostEnabled"] = b.NoBackgroundApps ? 0 : null,
            });
        }
        catch (Exception e) { Log.Write($"browser policy failed: {e.Message}"); }
    }

    /// <summary>Sets each value, or deletes it when null. Only touches the value names listed here.</summary>
    static void SetOrClear(string path, Dictionary<string, int?> values)
    {
        using var k = Registry.LocalMachine.CreateSubKey(path);
        foreach (var (name, v) in values)
        {
            if (v is int i) { if (k.GetValue(name) is not int cur || cur != i) k.SetValue(name, i, RegistryValueKind.DWord); }
            else k.DeleteValue(name, false);
        }
    }

    // ───────── message box in the user's session ─────────

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WTSSendMessageW(IntPtr server, int sessionId, string title, int titleBytes,
        string message, int messageBytes, int style, int timeoutSeconds, out int response, bool wait);

    static void Notify(int sessionId, string title, string message)
    {
        const int MbOk = 0, MbIconWarning = 0x30, MbTopmost = 0x40000;
        try
        {
            // 1.6: a proper SI Remote notice window in the person's session; the plain message box below is the fall-back
            if (Workspace.Notices.Info(sessionId, title, message)) return;
        }
        catch (Exception e) { Log.Write($"notice failed, using a message box: {e.Message}"); }
        try
        {
            title = "SI Remote: " + title;
            WTSSendMessageW(IntPtr.Zero, sessionId, title, title.Length * 2, message, message.Length * 2,
                MbOk | MbIconWarning | MbTopmost, 60, out _, false);
        }
        catch (Exception e) { Log.Write($"notify failed: {e.Message}"); }
    }
}

/// <summary>Which Windows this is, and whether it can limit copy and paste in each direction separately.</summary>
internal static class OsInfo
{
    public static readonly string Description;
    /// <summary>
    /// The "Restrict clipboard transfer" policies need Windows Server 2022 with the July 2024 update (build 20348.2582),
    /// Windows 11 22H2/23H2 with the June 2024 update (22621/22631.3737), or Windows 11 24H2 / Server 2025 (26100) and later.
    /// </summary>
    public static readonly bool ClipboardDirections;

    static OsInfo()
    {
        int build = 0, ubr = 0; string name = "Windows";
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            name = k?.GetValue("ProductName") as string ?? name;
            int.TryParse(k?.GetValue("CurrentBuild") as string, out build);
            ubr = k?.GetValue("UBR") is int u ? u : 0;
        }
        catch { }
        if (build >= 22000 && name.Contains("Windows 10")) name = name.Replace("Windows 10", "Windows 11");
        Description = $"{name}, build {build}.{ubr}";
        ClipboardDirections = build >= 26100
            || (build is 22621 or 22631 && ubr >= 3737)
            || (build == 20348 && ubr >= 2582);
    }
}
