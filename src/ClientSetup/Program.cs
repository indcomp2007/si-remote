using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;
using System.Text.RegularExpressions;

namespace SIRemote;

internal static class Program
{
    // One project, two programs (the csproj sets the compile constant APP_ADMIN or APP_USER with -p:AppMode=Admin|User):
    //
    // UserSetup.exe (APP_USER) – for the people who use a PC
    //   UserSetup.exe               → set up, update, add or remove servers, uninstall (asks for Windows administrator permission)
    //   UserSetup.exe --uninstall   → straight to the Uninstall screen (asks for Windows administrator permission)
    //                  --elevated   → added by the program itself when it starts a second copy with administrator permission
    //   SIRemote.exe (the installed copy of UserSetup.exe):
    //   SIRemote.exe --service      → background connector (Windows service)
    //   SIRemote.exe --hotkey       → per-user hotkey listener (starts at logon)
    //   SIRemote.exe --usb-watch    → per-user USB drive notice (starts at logon)
    //   SIRemote.exe --open [id]    → sign-in window now; id = the server (none = the one used last); the Desktop shortcuts use this
    //   SIRemote.exe --open <id> --app <appId> → 2.6: sign in as usual, then open one published app of that server as a window (RemoteApp);
    //                                 the "<App> - <server>" Desktop shortcuts use this
    //   UserSetup-<v>.exe --update-silent → 2.4: installs this version over the installed one with no window; started by the connector
    //                                 service (as SYSTEM) after it downloaded the file the SI Remote service offered (ClientUpdate.cs)
    //
    // AdminSetup.exe (APP_ADMIN) – for the administrators, no Windows administrator permission
    //   AdminSetup.exe              → installs itself for this Windows user (copy in %LocalAppData%\Programs\SI Remote Admin,
    //                                 Desktop shortcut, Start menu entry, Apps entry), starts that copy, which shows the admin window
    //   "SI Remote Admin.exe"             → the admin window (sign in with a pairing code the first time)
    //   "SI Remote Admin.exe" --server <id> → the admin window, opened straight at that server (the "Desktop shortcut for this server" ones)
    //   "SI Remote Admin.exe" --remove    → Remove SI Remote Admin from this PC
    //   AdminSetup-<v>.exe --update --parent <pid> [args] → 2.7: started by the admin window after it downloaded a newer AdminSetup (AdminUpdate.cs):
    //                                 waits for that window to close, copies itself over the installed copy, starts it with [args]
    [STAThread]
    static void Main(string[] args)
    {
#if APP_ADMIN
        AdminMain(args);
#else
        UserMain(args);
#endif
    }

    // ───────────── Admin ─────────────

    static readonly Regex ServerIdRe = new(@"^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);

    static void AdminMain(string[] args)
    {
        ApplicationConfiguration.Initialize();
        UseOwnLog();
        Application.ThreadException += (_, e) =>
        {
            Log.Write($"unhandled: {Redact.Text(e.Exception.ToString())}");
            MessageBox.Show(Redact.Text(e.Exception.Message), AppFlavor.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        var mode = args.FirstOrDefault()?.ToLowerInvariant();
        if (mode == "--remove")
        {
            AdminInstaller.RemoveInteractive();
            return;
        }
        // 2.7: the downloaded AdminSetup-<v>.exe, started by the old window: replace the installed copy once it has closed, then start it
        if (mode == "--update")
        {
            Environment.ExitCode = AdminInstaller.RunUpdate(args);
            return;
        }
        string? server = null;
        for (var i = 0; i < args.Length; i++)
        {
            string? v = null;
            if (args[i].Equals("--server", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) v = args[i + 1];
            else if (args[i].StartsWith("--server=", StringComparison.OrdinalIgnoreCase)) v = args[i][9..];
            if (v is not null && ServerIdRe.IsMatch(v)) server = v;
        }
        // The first start (the downloaded AdminSetup.exe) installs the program for this user and goes on in the installed copy.
        if (AdminInstaller.EnsureInstalledAndStart(args)) return;
        // 2.7: an update downloaded earlier (the admin chose "Later") is installed now, before the window opens
        if (AdminUpdater.InstallPendingAtStart(args)) return;
        Application.Run(new PortalForm(server));
    }

    // ───────────── User ─────────────

    static void UserMain(string[] args)
    {
        var mode = args.FirstOrDefault()?.ToLowerInvariant();
        if (mode == "--service")
        {
            ServiceBase.Run(new ConnectorService());
            return;
        }
        if (mode == "--update-silent")
        {
            Environment.ExitCode = ClientUpdater.RunSilent();
            return;
        }

        ApplicationConfiguration.Initialize();
        switch (mode)
        {
            case "--hotkey":
                UseOwnLog();
                HotkeyWindow.RunLoop();
                return;
            case "--usb-watch":
                UsbWatchWindow.RunLoop();
                return;
            case "--device":
                DeviceHelperWindow.RunLoop();   // 2.6: the per-user device-control helper (banner, screenshots, theft lock, countdown)
                return;
            case "--care":
                UseOwnLog();
                CareWindow.RunLoop(args.Skip(1).FirstOrDefault(a => !a.StartsWith('-') && ServerIdRe.IsMatch(a)));   // 2.9: ask for help
                return;
            case "--open":
                // the window runs on a thread of its own; the process ends when that window is closed
                UseOwnLog();
                var serverId = args.Skip(1).FirstOrDefault(a => !a.StartsWith('-') && ServerIdRe.IsMatch(a));
                var appId = AppArg(args);
                if (appId is not null && serverId is not null) Launcher.OpenApp(serverId, appId);   // 2.6 RAPP
                else Launcher.Open(serverId);
                return;
        }

        Application.ThreadException += (_, e) =>
        {
            Log.Write($"unhandled: {Redact.Text(e.Exception.ToString())}");
            MessageBox.Show(Redact.Text(e.Exception.Message), "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };

        // Windows administrator permission is asked for once. A copy that was started by asking (it carries "--elevated") and still has none
        // (User Account Control is switched off and the person is not an administrator) must not ask again and again: the marker stops the loop.
        var askedAlready = args.Any(a => a.Equals("--elevated", StringComparison.OrdinalIgnoreCase));

        if (mode == "--uninstall")
        {
            if (!Env.IsAdmin())
            {
                NeedAdmin("--uninstall", "remove SI Remote from this computer", askedAlready);
                return;
            }
            Application.Run(new SetupForm(removeOnly: true));
            return;
        }
        // no argument (or the old --enduser): set up / manage this PC
        if (!Env.IsAdmin())
        {
            NeedAdmin("--enduser", "set up SI Remote on this computer", askedAlready);
            return;
        }
        Application.Run(new SetupForm());
    }

    static readonly Regex AppIdRe = new(@"^[a-z0-9]{8}$", RegexOptions.Compiled);

    /// <summary>2.6 RAPP: the value of "--app &lt;id&gt;" or "--app=&lt;id&gt;" (8 lower-case letters or digits), or null.</summary>
    static string? AppArg(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            string? v = null;
            if (args[i].Equals("--app", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) v = args[i + 1];
            else if (args[i].StartsWith("--app=", StringComparison.OrdinalIgnoreCase)) v = args[i][6..];
            if (v is not null && AppIdRe.IsMatch(v.ToLowerInvariant())) return v.ToLowerInvariant();
        }
        return null;
    }

    /// <summary>The per-user helpers (hotkey, window, admin) log in the person's own folder: a standard user cannot write to the shared log.</summary>
    static void UseOwnLog()
    {
        try
        {
            Log.FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "client.log");
        }
        catch { /* the default log is used */ }
    }

    /// <summary>
    /// This copy has no Windows administrator permission. The first time, start a second copy that asks for it; a copy that was started
    /// that way and still has none says so and ends.
    /// </summary>
    static void NeedAdmin(string argument, string purpose, bool askedAlready)
    {
        if (askedAlready)
            MessageBox.Show($"Administrator permission is needed to {purpose}.", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
        else
            RelaunchAsAdmin(argument, purpose);
    }

    /// <summary>
    /// Starts this program again with Windows administrator permission. False if the person said no, with a message that says
    /// what the permission was for (<paramref name="purpose"/> completes "Administrator permission is needed to …").
    /// </summary>
    internal static bool RelaunchAsAdmin(string argument, string purpose = "set up SI Remote on this computer")
    {
        try
        {
            // "--elevated" tells the new copy that it was started by asking, see UserMain
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, argument + " --elevated") { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception)
        {
            MessageBox.Show($"Administrator permission is needed to {purpose}.", "SI Remote", MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return false;
        }
    }
}
