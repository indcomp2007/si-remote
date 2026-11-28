using System.Text.RegularExpressions;

namespace SIRemote;

/// <summary>
/// Desktop and Start menu shortcuts (.lnk) of the PC programs. The .lnk work itself (WScript.Shell, late bound) and the list of what
/// was made live in the shared <see cref="ShortcutFiles"/> (2.3: the server program makes its desktop shortcut the same way).
/// User: Public Desktop "SI Remote.lnk" (SIRemote.exe --open) and one "SI Remote - &lt;server name&gt;.lnk" per server (--open &lt;serverId&gt;).
/// Admin: the person's Desktop "SI Remote Admin.lnk" and "SI Remote Admin - &lt;server name&gt;.lnk" (--server &lt;serverId&gt;).
/// What was made is written down (one line per shortcut: "serverId|file name"), so a removal deletes exactly those files.
/// Every method is safe to call again; a problem is logged and never stops an install.
/// </summary>
internal static class Shortcuts
{
    public const string UserMainName = "SI Remote";
    public const string AdminMainName = AppFlavor.Name;
    const string MainKey = "-";

    static readonly Regex SafeId = new(@"^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);

    /// <summary>The Desktop shared by every user of this PC (the End user programme runs with Windows administrator permission).</summary>
    static string PublicDesktop => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
    static string UserDesktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    static string UserList => Path.Combine(ClientConfig.DataDir, "shortcuts.txt");
    static string AdminList => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", AppFlavor.DataTag + "-shortcuts.txt");

    // ───────────── User ─────────────

    /// <summary>
    /// Makes the "SI Remote" shortcut (both arguments null) or the one of a server. The icon is the one of the installed SIRemote.exe.
    /// </summary>
    public static void CreateUser(string? serverId, string? serverName)
    {
        try
        {
            var exe = ClientConfig.ExePath;
            if (serverId is not null && !SafeId.IsMatch(serverId)) return;
            var name = serverId is null ? UserMainName : UserMainName + " - " + ShortcutFiles.CleanName(serverName, serverId);
            var file = Path.Combine(PublicDesktop, name + ".lnk");
            var args = serverId is null ? "--open" : "--open " + serverId;
            var text = serverId is null ? "Open your office server with SI Remote" : $"Open {ShortcutFiles.CleanName(serverName, serverId)} with SI Remote";
            ShortcutFiles.Make(file, exe, args, ClientConfig.InstallDir, text, exe);
            ShortcutFiles.Remember(UserList, serverId ?? MainKey, file);
            Log.Write($"shortcut made: {name}");
        }
        catch (Exception e)
        {
            Log.Write($"shortcut could not be made ({e.GetType().Name}): {e.Message}");
        }
    }

    /// <summary>2.9: "SI Remote Care.lnk" on the Public Desktop (SIRemote.exe --care): ask the administrator for help. Made once; never on an admin PC.</summary>
    public static void EnsureCare()
    {
        try
        {
            var file = Path.Combine(PublicDesktop, UserMainName + " Care.lnk");
            if (File.Exists(file)) return;
            var exe = ClientConfig.ExePath;
            ShortcutFiles.Make(file, exe, "--care", ClientConfig.InstallDir, "Ask your administrator for help", exe);
            ShortcutFiles.Remember(UserList, "care", file);
            Log.Write("shortcut made: SI Remote Care");
        }
        catch (Exception e) { Log.Write($"care shortcut could not be made ({e.GetType().Name})"); }
    }

    /// <summary>Removes the shortcut of one server (not the main "SI Remote" one).</summary>
    public static void RemoveUser(string? serverId)
    {
        try
        {
            ShortcutFiles.RemoveListed(UserList, serverId ?? MainKey);
        }
        catch (Exception e)
        {
            Log.Write($"shortcut could not be removed ({e.GetType().Name}): {e.Message}");
        }
    }

    /// <summary>Removes every SI Remote shortcut this program made, and also any "SI Remote*.lnk" on the Desktop that opens SIRemote.exe.</summary>
    public static void RemoveAllUser()
    {
        try
        {
            ShortcutFiles.RemoveListed(UserList, null);
            ShortcutFiles.DeleteMatching(PublicDesktop, UserMainName, ClientConfig.ExePath);
            ShortcutFiles.DeleteMatching(UserDesktop, UserMainName, ClientConfig.ExePath);
        }
        catch (Exception e)
        {
            Log.Write($"shortcuts could not be removed ({e.GetType().Name}): {e.Message}");
        }
    }

    // ───────────── 2.6 RAPP: published apps ─────────────

    static readonly Regex SafeAppId = new(@"^[a-z0-9]{8}$", RegexOptions.Compiled);
    static string AppKey(string serverId, string appId) => "app:" + serverId + ":" + appId;

    /// <summary>
    /// "&lt;App&gt; - &lt;server name&gt;.lnk" on the Public Desktop: SIRemote.exe --open &lt;serverId&gt; --app &lt;appId&gt;. The icon is <paramref name="iconFile"/>
    /// (the .ico written from the server's picture) or, without one, the icon of SIRemote.exe. Replaces an earlier shortcut of the same app.
    /// </summary>
    public static void CreateApp(string serverId, string? serverName, string appId, string appName, string? iconFile)
    {
        try
        {
            if (!SafeId.IsMatch(serverId) || !SafeAppId.IsMatch(appId)) return;
            RemoveApp(serverId, appId);
            var exe = ClientConfig.ExePath;
            var server = ShortcutFiles.CleanName(serverName, serverId);
            var name = ShortcutFiles.CleanName(appName, appId) + " - " + server;
            var file = Path.Combine(PublicDesktop, name + ".lnk");
            var icon = iconFile is not null && File.Exists(iconFile) ? iconFile : exe;
            ShortcutFiles.Make(file, exe, "--open " + serverId + " --app " + appId, ClientConfig.InstallDir, $"Open {ShortcutFiles.CleanName(appName, appId)} on {server} with SI Remote", icon);
            ShortcutFiles.Remember(UserList, AppKey(serverId, appId), file);
            Log.Write($"shortcut made: {name}");
        }
        catch (Exception e)
        {
            Log.Write($"the shortcut of a published app could not be made ({e.GetType().Name}): {e.Message}");
        }
    }

    /// <summary>True when the shortcut of this app is on the list and its file exists.</summary>
    public static bool AppShortcutExists(string serverId, string appId)
    {
        try { return ShortcutFiles.ReadList(UserList).Any(r => r.Key == AppKey(serverId, appId) && File.Exists(r.File)); }
        catch (Exception) { return false; }
    }

    /// <summary>Removes the shortcut of one published app.</summary>
    public static void RemoveApp(string serverId, string appId)
    {
        try { ShortcutFiles.RemoveListed(UserList, AppKey(serverId, appId)); }
        catch (Exception e) { Log.Write($"the shortcut of a published app could not be removed ({e.GetType().Name}): {e.Message}"); }
    }

    /// <summary>Removes every published-app shortcut of a server (the server is removed from this PC).</summary>
    public static void RemoveApps(string serverId)
    {
        try
        {
            var prefix = "app:" + serverId + ":";
            foreach (var r in ShortcutFiles.ReadList(UserList).Where(r => r.Key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
                ShortcutFiles.RemoveListed(UserList, r.Key);
        }
        catch (Exception e) { Log.Write($"the shortcuts of published apps could not be removed ({e.GetType().Name}): {e.Message}"); }
    }

    // ───────────── Admin ─────────────

    /// <summary>"SI Remote Admin.lnk" on the person's Desktop (both arguments null), or the one that opens a server directly.</summary>
    public static void CreateAdmin(string? serverId, string? serverName)
    {
        try
        {
            if (serverId is not null && !SafeId.IsMatch(serverId)) return;
            var exe = File.Exists(AdminInstaller.ExePath) ? AdminInstaller.ExePath : Environment.ProcessPath!;
            var name = serverId is null ? AdminMainName : AdminMainName + " - " + ShortcutFiles.CleanName(serverName, serverId);
            var file = Path.Combine(UserDesktop, name + ".lnk");
            var args = serverId is null ? "" : "--server " + serverId;
            var text = serverId is null ? AppFlavor.Purpose : $"Open {ShortcutFiles.CleanName(serverName, serverId)} in {AppFlavor.Name}";
            ShortcutFiles.Make(file, exe, args, Path.GetDirectoryName(exe)!, text, exe);
            ShortcutFiles.Remember(AdminList, serverId ?? MainKey, file);
            Log.Write($"shortcut made: {name}");
        }
        catch (Exception e)
        {
            Log.Write($"shortcut could not be made ({e.GetType().Name}): {e.Message}");
        }
    }

    /// <summary>The Desktop shortcuts of SI Remote Admin (used when SI Remote Admin is removed from this PC).</summary>
    public static void RemoveAllAdmin()
    {
        try
        {
            ShortcutFiles.RemoveListed(AdminList, null);
            ShortcutFiles.DeleteMatching(UserDesktop, AdminMainName, AdminInstaller.ExePath);
        }
        catch (Exception e)
        {
            Log.Write($"shortcuts could not be removed ({e.GetType().Name}): {e.Message}");
        }
    }

    /// <summary>A shortcut anywhere (the Start menu entry of SI Remote Admin uses this).</summary>
    public static void MakeAt(string lnk, string target, string args, string description)
    {
        ShortcutFiles.Make(lnk, target, args, Path.GetDirectoryName(target)!, description, target);
    }
}
