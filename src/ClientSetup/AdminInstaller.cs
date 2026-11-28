using System.Diagnostics;
using Microsoft.Win32;

namespace SIRemote;

/// <summary>
/// AdminSetup.exe puts SI Remote Admin on the PC for the current Windows user only (no Windows administrator permission):
/// a copy of the program in %LocalAppData%\Programs\SI Remote Admin, a Desktop shortcut, a Start menu entry and an entry under
/// "Apps" (HKCU Uninstall). It can be removed again with "Remove SI Remote Admin" (sign-in screen, the Start menu folder or Windows Settings).
/// </summary>
internal static class AdminInstaller
{
    const string UninstallKey = AppFlavor.UninstallKey;
    public const string ExeName = AppFlavor.ExeName;

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppFlavor.Name);
    public static string ExePath => Path.Combine(InstallDir, ExeName);
    static string StartMenuFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Shortcuts.AdminMainName + ".lnk");

    /// <summary>True when this process is the installed copy.</summary>
    public static bool IsInstalledCopy()
    {
        try
        {
            return string.Equals(Path.GetFullPath(Environment.ProcessPath!), Path.GetFullPath(ExePath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    public static bool IsInstalled() => File.Exists(ExePath);

    /// <summary>
    /// Makes sure the installed copy is this version and starts it with the same arguments. Returns true when the installed copy
    /// was started (the caller ends this process); false when this process should simply go on (it is the installed copy, or the
    /// copy could not be made: SI Remote Admin then runs from where it is).
    /// </summary>
    public static bool EnsureInstalledAndStart(string[] args)
    {
        if (IsInstalledCopy()) return false;
        try
        {
            var self = Environment.ProcessPath!;
            Directory.CreateDirectory(InstallDir);
            if (!SameFile(self, ExePath))
            {
                var done = false;
                for (var i = 0; i < 20 && !done; i++)
                {
                    try { File.Copy(self, ExePath, true); done = true; }
                    catch (IOException) when (i < 19) { Thread.Sleep(500); } // an older copy that is still closing
                }
            }
            Shortcuts.CreateAdmin(null, null);
            MakeStartMenu();
            Register();
            // the shortcuts the person made for single servers keep working after an update: they point at ExePath
            var psi = new ProcessStartInfo(ExePath) { UseShellExecute = false, WorkingDirectory = InstallDir };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            return p is not null;
        }
        catch (Exception e)
        {
            Log.Write($"{AppFlavor.Name} could not be installed for this user ({e.GetType().Name}): {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// 2.7: <c>AdminSetup-&lt;v&gt;.exe --update --parent &lt;pid&gt; [args]</c>, started by the running SI Remote Admin ("Restart now", or at its
    /// start after "Later"; see <see cref="AdminUpdater"/>). Waits until that process has ended (up to a minute), copies this program over the
    /// installed copy (10 tries, a second apart: the old one may still be closing), refreshes the Apps entry and the Start menu, and starts the
    /// installed copy with the remaining arguments. When the copy cannot be made, the update is forgotten (so the next start does not try again
    /// and again) and the old copy is started, so the admin is never left without the window. Returns the exit code: 0 done, 1 not copied.
    /// </summary>
    public static int RunUpdate(string[] args)
    {
        try { Log.FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", AppFlavor.DataTag + ".log"); } catch { }
        var passOn = new List<string>();
        var parent = 0;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--update", StringComparison.OrdinalIgnoreCase)) continue;
            if (args[i].Equals("--parent", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { int.TryParse(args[++i], out parent); continue; }
            passOn.Add(args[i]);
        }
        Log.Write($"installing SI Remote Admin {AppInfo.Version} over the installed copy");
        if (parent > 0 && parent != Environment.ProcessId)
        {
            try
            {
                using var p = Process.GetProcessById(parent);
                if (!p.WaitForExit(60_000)) Log.Write("the old SI Remote Admin did not close within a minute; trying anyway");
            }
            catch (ArgumentException) { /* already gone */ }
            catch (Exception e) { Log.Write($"waiting for the old window: {e.GetType().Name}"); }
        }
        var copied = false;
        try
        {
            Directory.CreateDirectory(InstallDir);
            var self = Environment.ProcessPath!;
            for (var i = 0; i < 10 && !copied; i++)
            {
                try { File.Copy(self, ExePath, true); copied = true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (i == 9) Log.Write($"the installed copy could not be replaced: {e.Message}");
                    else Thread.Sleep(1000);
                }
            }
        }
        catch (Exception e) { Log.Write($"the update could not be installed ({e.GetType().Name}): {e.Message}"); }
        if (copied)
        {
            MakeStartMenu();
            Register();
            Log.Write($"{AppFlavor.Name} {AppInfo.Version} installed");
        }
        else AdminUpdater.Forget();
        try
        {
            var psi = new ProcessStartInfo(ExePath) { UseShellExecute = false, WorkingDirectory = InstallDir };
            foreach (var a in passOn) psi.ArgumentList.Add(a);
            using var started = Process.Start(psi);
        }
        catch (Exception e) { Log.Write($"{AppFlavor.Name} could not be started again ({e.GetType().Name}); start it from the Desktop"); }
        return copied ? 0 : 1;
    }

    static bool SameFile(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            return fb.Exists && fa.Length == fb.Length && fa.LastWriteTimeUtc == fb.LastWriteTimeUtc;
        }
        catch (Exception) { return false; }
    }

    static void MakeStartMenu()
    {
        try
        {
            Shortcuts.MakeAt(StartMenuFile, ExePath, "", AppFlavor.Purpose);
        }
        catch (Exception e)
        {
            Log.Write($"the Start menu entry could not be made ({e.GetType().Name})");
        }
    }

    static void Register()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
            k.SetValue("DisplayName", AppFlavor.Name);
            k.SetValue("DisplayVersion", AppInfo.Version);
            k.SetValue("Publisher", "Solution Infotech");
            k.SetValue("DisplayIcon", ExePath + ",0");
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("UninstallString", $"\"{ExePath}\" --remove");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            try { k.SetValue("EstimatedSize", (int)(new FileInfo(ExePath).Length / 1024), RegistryValueKind.DWord); }
            catch (Exception) { /* the size is only shown in Settings */ }
        }
        catch (Exception e)
        {
            Log.Write($"the Apps entry could not be made ({e.GetType().Name})");
        }
    }

    /// <summary>
    /// "Remove SI Remote Admin": asks once, signs this PC out of the service (best effort), deletes the shortcuts, the saved sign-in,
    /// the Apps entry and the program folder. A running copy cannot delete itself, so a hidden helper deletes the folder a moment later.
    /// Returns true when it was removed.
    /// </summary>
    public static bool RemoveInteractive(IWin32Window? owner = null)
    {
        const string title = AppFlavor.Name;
        var text = "Remove " + AppFlavor.Name + " from this PC?\n\nIts Desktop shortcuts, Start menu entry and saved sign-in are removed. " +
            "This PC is also signed out of the service, so you need a new pairing code to use Admin here again.";
        var ask = owner is null ? MessageBox.Show(text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question)
            : MessageBox.Show(owner, text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (ask != DialogResult.Yes) return false;
        try
        {
            try
            {
                if (AdminStore.Load() is { } login)
                    Task.Run(async () => await new AdminApi(login).LogoutAsync()).Wait(TimeSpan.FromSeconds(10));
            }
            catch (Exception e) { Log.Write($"sign-out on the service did not work ({e.GetType().Name}); the PC stays in the device list until it is removed there"); }
            AdminStore.Clear();
            Shortcuts.RemoveAllAdmin();
            try { File.Delete(StartMenuFile); } catch (Exception) { /* already gone */ }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch (Exception) { /* already gone */ }
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote");
            try { if (Directory.Exists(Path.Combine(local, AppFlavor.WebViewFolder))) Directory.Delete(Path.Combine(local, AppFlavor.WebViewFolder), true); }
            catch (Exception) { /* the folder of the page's own data; Windows removes what it can */ }
            try { File.Delete(Path.Combine(local, AppFlavor.DataTag + "-shortcuts.txt")); } catch (Exception) { /* not there */ }
            DeleteFolderSoon(InstallDir);
        }
        catch (Exception e)
        {
            Log.Write($"{AppFlavor.Name} could not be removed ({e.GetType().Name}): {e.Message}");
            MessageBox.Show(AppFlavor.Name + " could not be removed completely: " + e.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        MessageBox.Show(AppFlavor.Name + " was removed from this PC.", title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    static void DeleteFolderSoon(string folder)
    {
        try
        {
            var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var psi = new ProcessStartInfo(cmd)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add($"ping -n 4 127.0.0.1 >nul & rmdir /s /q \"{folder}\"");
            Process.Start(psi)?.Dispose();
        }
        catch (Exception e)
        {
            Log.Write($"the program folder was not deleted ({e.GetType().Name})");
        }
    }
}
