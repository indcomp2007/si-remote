using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SIRemote;

/// <summary>
/// Takes SI Remote off this server. The Uninstall… button at the bottom left of Server Setup and "SIRemoteServer.exe --remove" do the
/// same. It asks once ("No" is the default answer), then undoes what SI Remote changed (the workspace settings of people, the
/// firewall rules, the data files), stops and deletes the two services, and deletes the program folder, the data folder and the
/// settings in the registry. This server's entry in the SI Remote console is not touched here: it is removed there
/// (open the server, then Remove server), because that cannot be undone and is not decided on the server itself.
/// Every step is tried on its own and logged; a step that fails never stops the others, and the result lists what is left.
/// The button shows only while there is something of SI Remote on this server to remove, and never while a setup or an update runs.
/// </summary>
internal static class RemoveApp
{
    const int DelayUntilReboot = 0x4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "MoveFileExW")]
    static extern bool MoveFileEx(string lpExistingFileName, string? lpNewFileName, int dwFlags);

    /// <summary>True when something of SI Remote is on this server: its settings, a service or the program folder.</summary>
    public static bool IsInstalled()
    {
        var there = ServerConfig.Load() is not null || MonitorInstaller.IsInstalled() || Directory.Exists(ServerConfig.InstallDir);
        using (var link = Svc.Find(LinkInstaller.ServiceName)) there |= link is not null;
        return there;
    }

    /// <summary>"SIRemoteServer.exe --remove": asks, then removes SI Remote in a window of its own. Returns when that window is closed.</summary>
    public static void Run()
    {
        if (!IsInstalled())
        {
            MessageBox.Show("SI Remote is not installed on this server.", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!Confirm(null)) return;

        Log.Write("remove: confirmed");
        Application.Run(new RemoveForm());
    }

    /// <summary>
    /// The Uninstall… button of Server Setup: the same question and the same removal, in a window over Server Setup. True when the
    /// removal ran (Server Setup then closes, there is nothing left for it to show); false when there was nothing to remove or the
    /// answer was No. <paramref name="beforeRemoval"/> runs after the answer Yes and before the removal starts: Server Setup uses it to
    /// stop reading the usage monitor that is about to be deleted.
    /// </summary>
    public static bool RunFrom(IWin32Window owner, Action? beforeRemoval = null)
    {
        if (!IsInstalled())
        {
            MessageBox.Show(owner, "SI Remote is not installed on this server.", "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        if (!Confirm(owner)) return false;

        Log.Write("remove: confirmed (Uninstall button)");
        beforeRemoval?.Invoke();
        using var form = new RemoveForm { ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent };
        form.ShowDialog(owner);
        return true;
    }

    /// <summary>The question. "No" is the default answer. True when the person answered Yes.</summary>
    static bool Confirm(IWin32Window? owner)
    {
        const string question =
            "Remove SI Remote from this server?\n\n" +
            "•  People who use the SI Remote workspace get the normal Windows desktop again: SI Remote's settings are taken out of their Windows profile, also for people who are signed out right now. If that does not work for someone, the program folder stays on the server until that person has signed in once, and you then delete it by hand; the result window tells you if so.\n" +
            "•  SI Remote's firewall rules are deleted. The Remote Desktop port is then open the way Windows has it set, so check the firewall afterwards if you want it closed.\n" +
            "•  The SI Remote link and the usage monitor are stopped and deleted. This server can no longer be reached through SI Remote.\n" +
            "•  The program, its settings and the history it kept on this server are deleted.\n\n" +
            "If you are connected to this server through SI Remote right now, that connection ends.";
        var answer = owner is null
            ? MessageBox.Show(question, "SI Remote", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
            : MessageBox.Show(owner, question, "SI Remote", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        return answer == DialogResult.Yes;
    }

    /// <summary>The window that shows the removal and its result.</summary>
    sealed class RemoveForm : Form
    {
        readonly Label message;
        readonly ProgressBar bar;
        readonly Button close;
        // The removal is running. The window cannot be closed meanwhile (also not with Alt+F4): a program that stops half way leaves the server half removed.
        bool working = true;

        public RemoveForm()
        {
            Text = "SI Remote";
            ClientSize = new Size(560, 400);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ControlBox = false;
            Font = new Font("Segoe UI", 10f);

            // Tall enough for the longest result: up to eight lines of "what is left", one of them (the program folder) several lines long.
            message = new Label { Left = 20, Top = 20, Width = 520, Height = 320, Text = "Removing SI Remote from this server…" };
            bar = new ProgressBar { Left = 20, Top = 355, Width = 520, Height = 12, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
            close = new Button { Text = "Close", Left = 440, Top = 354, Width = 100, Height = 34, Visible = false };
            close.Click += (_, _) => Close();
            Controls.Add(message);
            Controls.Add(bar);
            Controls.Add(close);
            FormClosing += (_, e) =>
            {
                if (working && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            };
            Shown += async (_, _) => await WorkAsync();
        }

        async Task WorkAsync()
        {
            string result;
            try { result = await Task.Run(() => RemoveEverythingAsync(Say)); }
            catch (Exception e)
            {
                Log.Write($"remove: failed: {e}");
                result = "SI Remote could not be removed completely.\n\n" + e.Message + "\n\nDetails are in " + Log.FilePath + ".";
            }
            working = false;
            bar.Visible = false;
            message.Text = result;
            close.Visible = true;
            ControlBox = true;
            AcceptButton = close;
        }

        void Say(string text)
        {
            if (IsDisposed) return;
            try { BeginInvoke(new Action(() => message.Text = text)); }
            catch (InvalidOperationException) { /* the window is closing */ }
        }
    }

    /// <summary>Does the removal and returns the text of the result. Steps that fail are listed, not thrown.</summary>
    static async Task<string> RemoveEverythingAsync(Action<string> say)
    {
        Log.Write("remove: taking SI Remote off this server");
        var left = new List<string>();

        // The usage monitor first: it writes the firewall rules and the workspace settings again if they are taken away while it runs.
        say("Stopping the usage monitor…");
        await Try("the usage monitor service is still there (it is deleted when Windows restarts)", left, async () =>
        {
            await Svc.StopAndDeleteAsync(MonitorInstaller.ServiceName);
            await Task.Run(MonitorInstaller.EndStuckMonitor);
            Svc.DeleteEventSource(MonitorInstaller.ServiceName);
            using var still = Svc.Find(MonitorInstaller.ServiceName);
            if (still is not null) throw new InvalidOperationException("still listed");
        });

        // 2.1: decoy files of the ransomware shield, read-only shared folders after a lockdown, the program block for user folders. The monitor is stopped, so nothing writes them again.
        say("Taking off the security features…");
        await Try("the ransomware shield or the program block could not be taken off completely (see the log)", left, () => Task.Run(SIRemote.Monitor.HardenCleanup.RemoveAll));

        say("Undoing the changes SI Remote made on this server…");
        await Task.Run(Cleanup.RemoveAll);   // never throws; logs every step

        // Cleanup.RemoveAll opened the registry file of every signed-out workspace person for a moment and took SI Remote's values out (Windows
        // makes the policy keys read-only to the person themselves, so nobody else could do it later). Someone it could not reach (the file is
        // in use, or the profile lives on a profile disk) still has Windows start SI Remote's program as their shell at the next sign-in: the
        // program finds no workspace, removes the shell value and starts the normal desktop. For those people the program folder has to stay
        // until they have signed in once, or Windows would find no shell and show a blank screen.
        var signedOut = new List<string>();
        try { signedOut = Workspace.ShellRegistry.LeftBehind(); }
        catch (Exception e) { Log.Write($"remove: could not list the workspace accounts that are signed out ({e.GetType().Name}: {e.Message})"); }

        say("Stopping the SI Remote link…");
        await Try("the link service is still there (it is deleted when Windows restarts)", left, async () =>
        {
            await Svc.StopAndDeleteAsync(LinkInstaller.ServiceName);
            await Task.Run(LinkInstaller.KillOwnTunnel);
            Svc.DeleteEventSource(LinkInstaller.ServiceName);
            using var still = Svc.Find(LinkInstaller.ServiceName);
            if (still is not null) throw new InvalidOperationException("still listed");
        });

        say("Deleting the program, its settings and its history…");
        await Task.Run(() => DeleteTree(ServerConfig.DataDir, "the history and settings SI Remote kept on this server", left));
        if (signedOut.Count == 0)
        {
            await Task.Run(() => DeleteTree(ServerConfig.InstallDir, "the program folder", left));
        }
        else
        {
            Log.Write($"remove: the program folder is kept for {signedOut.Count} workspace account(s): {string.Join(", ", signedOut)}");
            // "A", "A and B", "A, B and C", "A, B, C, D, E and 2 more"
            var shown = signedOut.Take(5).ToList();
            var names = signedOut.Count > 5 ? string.Join(", ", shown) + $" and {signedOut.Count - 5} more"
                      : shown.Count == 1 ? shown[0]
                      : string.Join(", ", shown.Take(shown.Count - 1)) + " and " + shown[^1];
            left.Add($"the program folder ({ServerConfig.InstallDir}) stays for now: SI Remote could not reach the Windows settings of {names}. At their next sign-in the program starts the normal desktop, but the limits SI Remote set (hidden drives, blocked programs) stay in their Windows profile until an administrator removes them (see Removing things in the guide). Delete the folder after that");
        }
        await Try("the settings in the registry could not be deleted", left, () => Task.Run(() =>
            Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\SIRemoteServer", false)));

        Log.Write(left.Count == 0 ? "remove: finished" : "remove: finished, with " + left.Count + " thing(s) left");
        if (left.Count == 0)
            return "SI Remote was removed from this server.\n\n" +
                   "This server is still in your SI Remote console. Remove it there too: open the server, then choose Remove server.";
        return "SI Remote was removed, except for:\n" + string.Join("\n", left.Take(8).Select(x => "•  " + x)) +
               "\n\nDetails are in " + Log.FilePath + ".\nThis server is still in your SI Remote console. Remove it there too.";
    }

    /// <summary>Runs one step. When it fails, the failure is logged and <paramref name="whenItFails"/> goes on the list of what is left.</summary>
    static async Task Try(string whenItFails, List<string> left, Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception e)
        {
            Log.Write($"remove: {whenItFails} ({e.GetType().Name}: {e.Message})");
            left.Add(whenItFails);
        }
    }

    /// <summary>
    /// Deletes a folder with everything in it. A file that is in use (SI Remote's program, while someone still has the workspace open)
    /// is deleted when Windows restarts. Never throws; adds one line to <paramref name="left"/> when something is left.
    /// </summary>
    static void DeleteTree(string dir, string what, List<string> left)
    {
        var atRestart = false;
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList())
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Log.Write($"remove: {file} is in use ({e.Message}); it is deleted when Windows restarts");
                    MoveFileEx(file, null, DelayUntilReboot);
                    atRestart = true;
                }
            }

            // Folders: the deepest first, the folder itself last. Windows deletes them in this order at the restart.
            var folders = Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList();
            folders.Add(dir);
            foreach (var folder in folders)
            {
                try { Directory.Delete(folder); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (!Directory.Exists(folder)) continue;
                    MoveFileEx(folder, null, DelayUntilReboot);
                    atRestart = true;
                }
            }
        }
        catch (Exception e)
        {
            Log.Write($"remove: {what}: {e.GetType().Name}: {e.Message}");
            left.Add(what + " could not be deleted");
            return;
        }
        if (atRestart) left.Add(what + ": files that Windows still uses are deleted when it restarts");
    }
}
