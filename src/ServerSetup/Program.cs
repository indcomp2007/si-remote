using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;

namespace SIRemote;

internal static class Program
{
    // ServerSetup.exe                   → setup wizard (asks for Windows administrator permission when it starts)
    // SIRemoteServer.exe --monitor      → usage monitor (Windows service, installed by setup)
    // SIRemoteLink.exe --link           → link service: keeps the private connection open (a copy of this program, installed by setup)
    // SIRemoteServer.exe --dashboard    → 2.8: says that dashboards are in the admin programs and removes the old Start menu shortcut
    // SIRemoteServer.exe --remove       → takes SI Remote off this server (asks for administrator permission, then for confirmation)
    // SIRemoteServer.exe --workspace    → the SI Remote workspace: replaces Windows Explorer for people set to "SI Remote workspace" (started by Windows at their sign-in)
    // SIRemoteServer.exe --notice <f>   → shows one notice window (message, working hours, access changed …) in a person's session; f is a file written by the monitor
    // SIRemoteServer.exe --files <X>    → 2.3: the SI Remote file window for drive X: (one window per call; started by the workspace's folder tiles instead of Explorer)
    // SIRemoteServer.exe --restore <f>  → restores a backup file (.zip or .sirbak) into a new folder; runs as the signed-in person, no administrator permission
    // ServerSetup-<v>.exe --update-silent → 2.4: installs this version over the installed one with no window; started by the usage monitor
    //                                     (as SYSTEM, in the night window) after it downloaded the file the SI Remote service offered (Monitor/UpdateAgent.cs)
    //
    // The program file does not ask for administrator permission by itself (see app.manifest): the workspace and the notice windows start as
    // the signed-in person, and a permission prompt there would stop them. The modes that change this server ask for it here, when they start.
    [STAThread]
    static void Main(string[] args)
    {
        var mode = args.FirstOrDefault() ?? "";
        if (mode.Equals("--monitor", StringComparison.OrdinalIgnoreCase))
        {
            ServiceBase.Run(new Monitor.MonitorService());
            return;
        }
        if (mode.Equals("--link", StringComparison.OrdinalIgnoreCase))
        {
            ServiceBase.Run(new LinkService());
            return;
        }

        if (mode.Equals("--workspace", StringComparison.OrdinalIgnoreCase) || mode.Equals("--notice", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("--files", StringComparison.OrdinalIgnoreCase))
        {
            // These run as the signed-in person, not as an administrator, so they log into the person's own profile folder.
            var notice = mode.Equals("--notice", StringComparison.OrdinalIgnoreCase);
            var files = mode.Equals("--files", StringComparison.OrdinalIgnoreCase);
            Log.FilePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", notice ? "notice.log" : files ? "files.log" : "workspace.log");
            ApplicationConfiguration.Initialize();
            // 2.3: a notice or file window is not the shell; the mark tells the monitor's shell detection (WorkspaceHost) so, for as long as it runs.
            using var notShell = notice || files ? Workspace.WorkspaceHost.MarkNotShell() : null;
            if (notice) Workspace.NoticeApp.Run(args.Skip(1).FirstOrDefault() ?? "");
            else if (files) Workspace.FilesApp.Run(args.Skip(1).FirstOrDefault() ?? "");
            else Workspace.ShellApp.Run();
            return;
        }

        if (mode.Equals("--restore", StringComparison.OrdinalIgnoreCase))
        {
            // 1.9: opened by a double-click on a backup file; works on the person's own files, so no administrator permission is asked.
            Log.FilePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "restore.log");
            ApplicationConfiguration.Initialize();
            using var notShell = Workspace.WorkspaceHost.MarkNotShell();   // 2.3: not the workspace shell (see WorkspaceHost)
            RestoreApp.Run(args.Skip(1).ToArray());
            return;
        }

        if (mode.Equals("--update-silent", StringComparison.OrdinalIgnoreCase))
        {
            // 2.4: no window, no permission prompt (the monitor starts it as SYSTEM; a person without administrator permission gets a log line and exit code 2)
            Environment.ExitCode = Monitor.UpdateAgent.RunSilent();
            return;
        }

        ApplicationConfiguration.Initialize();
        if (!Env.IsAdmin())
        {
            // Ask only once. If Windows starts the new copy without administrator rights (for example when User Account Control is
            // switched off and the person is not an administrator), it must not ask again and again: the marker stops the loop.
            // The mode is read from the first argument only, so the marker at the end changes nothing else.
            if (args.Contains("--elevated", StringComparer.OrdinalIgnoreCase))
                MessageBox.Show("Administrator permission is needed to set up or change SI Remote on this server.", "SI Remote",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
                RelaunchAsAdmin(args.Append("--elevated").ToArray());
            return;
        }

        Log.FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SIRemote", "server-setup.log");
        if (mode.Equals("--dashboard", StringComparison.OrdinalIgnoreCase))
        {
            // 2.8: the server has no dashboard of its own any more (an old Start menu shortcut may still start this); say where it went
            try { File.Delete(MonitorInstaller.ShortcutPath); } catch (Exception) { /* not there, or not allowed */ }
            MessageBox.Show("Settings, users and dashboards of this server are in the SI Remote admin programs (SI Remote Admin and SI Remote Local Admin).", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Application.ThreadException += (_, e) => Fail(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Fail(e.ExceptionObject as Exception);
        if (mode.Equals("--remove", StringComparison.OrdinalIgnoreCase))
        {
            RemoveApp.Run();
            return;
        }
        Log.Write($"ServerSetup {AppInfo.Version} started");
        Application.Run(new MainForm());
    }

    /// <summary>Starts this program again, with the same arguments, with Windows administrator permission. False if the person said no.</summary>
    static bool RelaunchAsAdmin(string[] args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, string.Join(" ", args.Select(Quote)))
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            return true;
        }
        catch (Win32Exception)
        {
            MessageBox.Show("Administrator permission is needed to set up or change SI Remote on this server.", "SI Remote",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
    }

    static string Quote(string argument) =>
        argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? argument : "\"" + argument.Replace("\"", "\\\"") + "\"";

    static void Fail(Exception? e)
    {
        Log.Write($"unhandled: {e}");
        MessageBox.Show(e?.Message ?? "Unknown error", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
