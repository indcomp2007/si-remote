using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace SIRemote;

/// <summary>
/// Sign-in for the dashboard on this server itself.
/// SI Remote Server (running as a Windows administrator) makes a short-lived link signed with a key that only administrators can read.
/// The usage monitor accepts the link once and starts a browser session. Nobody else on this server can sign in this way.
/// </summary>
internal static class LocalLogin
{
    public const string CookieName = "sir_local";
    public const int TicketSeconds = 60;
    public static readonly TimeSpan SessionLength = TimeSpan.FromHours(12);

    /// <summary>Address that opens the dashboard on this server, signed in as the Windows account running this program.</summary>
    public static string DashboardUrl(int port)
    {
        var user = $"{Environment.UserDomainName}\\{Environment.UserName}";
        return $"http://127.0.0.1:{port}/local/login?t={MakeTicket(user)}";
    }

    static string MakeTicket(string user)
    {
        var key = ServerConfig.EnsureLocalKey();
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var who = B64(Encoding.UTF8.GetBytes(user.Length > 80 ? user[..80] : user));
        var body = $"{stamp}.{nonce}.{who}";
        return $"{body}.{Sign(key, body)}";
    }

    public static string Sign(byte[] key, string body)
    {
        using var h = new HMACSHA256(key);
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes("local-login|" + body))).ToLowerInvariant();
    }

    public static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        s += (s.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
        return Convert.FromBase64String(s);
    }
}

/// <summary>Used sign-in links and open browser sessions of the dashboard on this server. Kept in memory only.</summary>
internal sealed class LocalSessions
{
    readonly ConcurrentDictionary<string, DateTime> spent = new();
    readonly ConcurrentDictionary<string, (string User, DateTime Expires)> sessions = new();

    /// <summary>Checks a sign-in link. When it is valid and unused, returns a new session id and the Windows account it was made for.</summary>
    public string? Redeem(string? ticket, out string user)
    {
        user = "";
        var key = ServerConfig.LoadLocalKey();
        if (key is null || string.IsNullOrEmpty(ticket) || ticket.Length > 400) return null;
        var parts = ticket.Split('.');
        if (parts.Length != 4) return null;

        var expected = LocalLogin.Sign(key, $"{parts[0]}.{parts[1]}.{parts[2]}");
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(parts[3]))) return null;

        if (!long.TryParse(parts[0], out var stamp)) return null;
        var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - stamp;
        if (age < -5 || age > LocalLogin.TicketSeconds) return null;

        Prune();
        if (!spent.TryAdd(parts[1], DateTime.UtcNow)) return null; // each link works once

        user = AccountName(parts[2]);
        var id = LocalLogin.B64(RandomNumberGenerator.GetBytes(32));
        sessions[id] = (user, DateTime.UtcNow + LocalLogin.SessionLength);
        return id;
    }

    /// <summary>The Windows account of an open session, or null when the cookie is missing, unknown or expired.</summary>
    public string? UserFor(string? session)
    {
        if (string.IsNullOrEmpty(session) || session.Length > 100) return null;
        if (!sessions.TryGetValue(session, out var s)) return null;
        if (s.Expires < DateTime.UtcNow)
        {
            sessions.TryRemove(session, out _);
            return null;
        }
        return s.User;
    }

    static string AccountName(string encoded)
    {
        try
        {
            var text = Encoding.UTF8.GetString(LocalLogin.FromB64(encoded));
            var clean = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (clean.Length > 80) clean = clean[..80];
            return clean.Length == 0 ? "administrator" : clean;
        }
        catch { return "administrator"; }
    }

    void Prune()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in spent) if (now - kv.Value > TimeSpan.FromMinutes(5)) spent.TryRemove(kv.Key, out _);
        foreach (var kv in sessions) if (kv.Value.Expires < now) sessions.TryRemove(kv.Key, out _);
    }
}

/// <summary>
/// "Open dashboard" in the server app, and the Start menu shortcut "SI Remote Dashboard" (SIRemoteServer.exe --dashboard). Both open
/// <see cref="DashboardForm"/>. 2.5: never a web browser; the monitor would refuse one anyway (MonitorService.FromServerApp).
/// </summary>
internal static class LocalDashboard
{
    /// <summary>The Security tab of the admin window ("Close it…", "Emergency access…" in Server Setup).</summary>
    public const string SecurityTab = "security";

    static DashboardForm? open;

    /// <summary>
    /// Opens the dashboard of this server: the usage monitor's page inside SI Remote Server, with no address bar (<see cref="DashboardForm"/>).
    /// <paramref name="startTab"/> (for example <see cref="SecurityTab"/>) is the tab it opens on; when the window is already open it comes
    /// to the front and switches to that tab. Without an owner (the Start menu shortcut) this call returns when the window is closed.
    /// When the web view runtime is missing the window offers to install it; it never opens a browser. Tells the user when the window
    /// cannot be opened at all.
    /// </summary>
    public static void Open(IWin32Window? owner = null, string? startTab = null)
    {
        ServerConfig? cfg;
        var tab = CleanTab(startTab);
        try
        {
            cfg = ServerConfig.Load();
            if (cfg is null || cfg.Hostname.Length == 0 || !MonitorInstaller.IsInstalled())
            {
                Say(owner, "The usage monitor is not installed on this server. Run SI Remote Server Setup and set the server up first.");
                return;
            }
            if (!Serves16(ServerConfig.InstalledVersion()))
            {
                Say(owner, $"This server runs an older version of SI Remote. Click Update to {AppInfo.Version} first, then open the dashboard.");
                return;
            }
            if (!MonitorInstaller.IsRunning())
            {
                Say(owner, "The usage monitor is not running. Start the “SI Remote Usage Monitor” service, then try again.");
                return;
            }
            if (open is { IsDisposed: false } current)
            {
                current.Reveal(tab);
                return;
            }
        }
        catch (Exception e)
        {
            Log.Write($"open dashboard failed: {SafeText.Clean(e.Message)}");
            Say(owner, "Could not open the dashboard:\n\n" + SafeText.Clean(e.Message));
            return;
        }

        DashboardForm form;
        try
        {
            form = new DashboardForm(cfg.MonitorPort, cfg.Label, tab);
        }
        catch (Exception e)
        {
            // The web view parts of this program could not be loaded (a damaged installation). 2.5: no browser; the dashboard lives in this program only.
            Log.Write($"the dashboard window could not be created ({e.GetType().Name}: {SafeText.Clean(e.Message)})");
            Say(owner, "The dashboard could not be opened. The program files of SI Remote Server may be damaged: run SI Remote Server Setup and choose Update, then try again.\n\n" +
                "The dashboard does not open in a web browser.");
            return;
        }
        open = form;
        form.FormClosed += (_, _) => { if (ReferenceEquals(open, form)) open = null; };
        Log.Write(owner is null ? "dashboard window opened from the Start menu" : "dashboard window opened from the server app");

        if (owner is null && !Application.MessageLoop) Application.Run(form);
        else form.Show();
    }

    /// <summary>
    /// The address fragment that makes the page open on <paramref name="tab"/>: "#/s/local/security". The page reads it from location.hash
    /// when it starts; the browser keeps it across the monitor's redirect after the one-time sign-in link.
    /// </summary>
    internal static string Fragment(string tab) => "#/s/local/" + tab;

    /// <summary>True when the SI Remote installed on this server serves the 1.6 admin window and API (version 1.6 or newer).</summary>
    public static bool Serves16(string? installedVersion) =>
        Version.TryParse(installedVersion, out var v) && v >= new Version(1, 6);

    /// <summary>A tab name the page knows ("security", "network" …): lower-case letters and hyphens only; anything else means the default tab.</summary>
    static string? CleanTab(string? tab) =>
        tab is { Length: > 0 and <= 24 } && tab.All(c => (c >= 'a' && c <= 'z') || c == '-') ? tab : null;

    static void Say(IWin32Window? owner, string text)
    {
        if (owner is null) MessageBox.Show(text, "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
        else MessageBox.Show(owner, text, "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
