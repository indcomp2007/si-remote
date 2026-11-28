using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;

namespace SIRemote;

/// <summary>Server-side settings, stored in HKLM\SOFTWARE\SIRemoteServer (written by setup, read by the monitor service).</summary>
internal sealed record ServerConfig(string Hostname, string MonitorHostname, int MonitorPort, string AccessTeam, string MonitorAud, string Label,
    string Subdomain, string ProvisionBase)
{
    const string KeyPath = @"SOFTWARE\SIRemoteServer";
    const string AgentPath = KeyPath + @"\Agent"; // readable only by SYSTEM and Administrators
    const string LinkPath = KeyPath + @"\Link";   // same: holds the connection key of the link service
    const string LocalPath = KeyPath + @"\Local"; // same: signs the "Open dashboard" sign-in links

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SIRemote Server");
    public static string ExePath => Path.Combine(InstallDir, "SIRemoteServer.exe");
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SIRemote", "monitor");

    /// <summary>
    /// Makes the data folder of the usage monitor open to SYSTEM and administrators only. It holds the rules, the sign-in history, the list of
    /// devices on the network and the folders given to people, which standard users on this server must not read. The two subfolders the staff
    /// workspace reads (workspace, notices) keep their own permissions (Users read), which they get when they are created. Never throws.
    /// </summary>
    public static void HardenDataDir()
    {
        try
        {
            var di = new DirectoryInfo(DataDir);
            if (!di.Exists) return;
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false); // nothing inherited from C:\ProgramData (which gives Users read access)
            foreach (var w in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(w, null), FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            FileSystemAclExtensions.SetAccessControl(di, sec);
        }
        catch (Exception e) { Log.Write($"could not restrict the data folder to administrators: {e.Message}"); }
    }

    /// <summary>Version of SI Remote last installed on this server, from the registry.</summary>
    public static string? InstalledVersion()
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(KeyPath); return k?.GetValue("Version") as string; }
        catch { return null; }
    }

    public static ServerConfig? Load()
    {
        using var k = Registry.LocalMachine.OpenSubKey(KeyPath);
        if (k is null) return null;
        return new ServerConfig(
            k.GetValue("Hostname") as string ?? "",
            k.GetValue("MonitorHostname") as string ?? "",
            k.GetValue("MonitorPort") is int p && p > 0 ? p : 8765,
            k.GetValue("AccessTeam") as string ?? "",
            k.GetValue("MonitorAud") as string ?? "",
            k.GetValue("Label") as string ?? Environment.MachineName,
            k.GetValue("Subdomain") as string ?? "",
            k.GetValue("ProvisionBase") as string ?? Secrets.ProvisionBase);
    }

    public void Save()
    {
        using var k = Registry.LocalMachine.CreateSubKey(KeyPath);
        k.SetValue("Hostname", Hostname);
        k.SetValue("MonitorHostname", MonitorHostname);
        k.SetValue("MonitorPort", MonitorPort, RegistryValueKind.DWord);
        k.SetValue("AccessTeam", AccessTeam);
        k.SetValue("MonitorAud", MonitorAud);
        k.SetValue("Label", Label);
        k.SetValue("Subdomain", Subdomain);
        k.SetValue("ProvisionBase", ProvisionBase);
        k.SetValue("Version", AppInfo.Version);
    }

    /// <summary>Opens (or creates) a key that only SYSTEM and Administrators can read, so standard users on this server cannot see its values.</summary>
    static RegistryKey OpenProtected(string path)
    {
        var sec = new RegistrySecurity();
        sec.SetAccessRuleProtection(true, false); // no inherited "Users: Read"
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            sec.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(sid, null), RegistryRights.FullControl,
                InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        return Registry.LocalMachine.CreateSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, sec);
    }

    /// <summary>The secret this server uses to report to the SI Remote service.</summary>
    public static void SaveAgentSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return;
        Registry.LocalMachine.DeleteSubKeyTree(AgentPath, false);
        using var k = OpenProtected(AgentPath);
        k.SetValue("Secret", secret);
    }

    public static string? LoadAgentSecret()
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(AgentPath); return k?.GetValue("Secret") as string; }
        catch { return null; }
    }

    // ───────── Link service (keeps this server's private connection open) ─────────

    /// <summary>The key the link service connects with. Stored where standard users cannot read it.</summary>
    public static void SaveLinkToken(string token)
    {
        using var k = OpenProtected(LinkPath);
        k.SetValue("Token", token);
    }

    public static string? LoadLinkToken()
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(LinkPath); return k?.GetValue("Token") as string; }
        catch { return null; }
    }

    /// <summary>Revision of the link service program that is installed (see LinkInstaller.Revision). 0 = none.</summary>
    public static int LoadLinkRevision()
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(LinkPath); return k?.GetValue("Revision") is int r ? r : 0; }
        catch { return 0; }
    }

    public static void SaveLinkRevision(int revision)
    {
        using var k = OpenProtected(LinkPath);
        k.SetValue("Revision", revision, RegistryValueKind.DWord);
    }

    /// <summary>Local port where the running connection program reports its health (written by the link service). 0 = unknown.</summary>
    public static int LoadLinkHealthPort()
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(LinkPath); return k?.GetValue("HealthPort") is int p ? p : 0; }
        catch { return 0; }
    }

    public static void SaveLinkHealthPort(int port)
    {
        using var k = OpenProtected(LinkPath);
        k.SetValue("HealthPort", port, RegistryValueKind.DWord);
    }

    public static void DeleteLink() => Registry.LocalMachine.DeleteSubKeyTree(LinkPath, false);

    // ───────── Dashboard sign-in on this server ─────────

    /// <summary>Key that signs the short-lived links "Open dashboard" uses. Null when it has not been created yet.</summary>
    public static byte[]? LoadLocalKey()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(LocalPath);
            return k?.GetValue("Key") is string s && s.Length >= 64 ? Convert.FromHexString(s) : null;
        }
        catch { return null; }
    }

    /// <summary>Returns the sign-in key, creating it on first use. Needs administrator rights.</summary>
    public static byte[] EnsureLocalKey()
    {
        if (LoadLocalKey() is { } existing) return existing;
        var key = RandomNumberGenerator.GetBytes(32);
        using var k = OpenProtected(LocalPath);
        k.SetValue("Key", Convert.ToHexString(key));
        return key;
    }
}

internal static class MonitorInstaller
{
    public const string ServiceName = "SIRemoteMonitor";

    /// <summary>Picks a free loopback port for the dashboard (8765 unless something already uses it).</summary>
    public static int PickPort()
    {
        var used = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.Port).ToHashSet();
        var existing = ServerConfig.Load()?.MonitorPort;
        if (existing is int e0 && Svc.Find(ServiceName) is not null) return e0; // keep the port of an existing monitor
        for (var p = 8765; p < 8865; p++) if (!used.Contains(p)) return p;
        throw new InvalidOperationException("No free local port for the usage monitor.");
    }

    /// <summary>Replaces the monitor program with this version and restarts it. Settings, data and rules stay.</summary>
    public static async Task UpdateAsync(ServerConfig cfg)
    {
        if (Svc.Find(ServiceName) is null) { await InstallAsync(cfg, ServerConfig.LoadAgentSecret()); return; }
        Log.Write($"updating usage monitor to {AppInfo.Version}");
        using (var s = Svc.Find(ServiceName))
        {
            if (s is not null && s.Status != ServiceControllerStatus.Stopped)
                try { s.Stop(); } catch (Exception e) { Log.Write($"stop {ServiceName}: {e.Message}"); }
        }
        await Svc.WaitForStatusAsync(ServiceName, ServiceControllerStatus.Stopped, 30);
        await Task.Run(EndStuckMonitor);
        await Task.Run(() =>
        {
            PlaceProgram();
            cfg.Save(); // records the new version
            ServerConfig.EnsureLocalKey();
            Directory.CreateDirectory(ServerConfig.DataDir);
            ServerConfig.HardenDataDir();
        });
        using (var s = Svc.Find(ServiceName) ?? throw new InvalidOperationException("The usage monitor service disappeared."))
            s.Start();
        if (!await Svc.WaitForStatusAsync(ServiceName, ServiceControllerStatus.Running, 30))
            throw new InvalidOperationException("The usage monitor did not start again. See " + Path.Combine(ServerConfig.DataDir, "monitor.log"));
        for (var i = 0; i < 40 && !Listening(cfg.MonitorPort); i++) await Task.Delay(500);
        await CreateShortcutAsync();
        Log.Write("usage monitor updated");
    }

    public static async Task InstallAsync(ServerConfig cfg, string? agentSecret)
    {
        Log.Write("installing the usage monitor");
        await Svc.StopAndDeleteAsync(ServiceName);
        await Task.Run(EndStuckMonitor);
        await Task.Run(() =>
        {
            Directory.CreateDirectory(ServerConfig.InstallDir);
            Directory.CreateDirectory(ServerConfig.DataDir);
            PlaceProgram();
            cfg.Save();
            ServerConfig.SaveAgentSecret(agentSecret);
            ServerConfig.EnsureLocalKey();
            ServerConfig.HardenDataDir();
        });

        var (code, output) = await Proc.RunAsync(Proc.Sc,
            $"create {ServiceName} binPath= \"\\\"{ServerConfig.ExePath}\\\" --monitor\" start= auto DisplayName= \"SI Remote Usage Monitor\"");
        if (code != 0) throw new InvalidOperationException($"Could not create the usage monitor service:\n{output}");
        await Proc.RunAsync(Proc.Sc, $"description {ServiceName} \"Collects per-user CPU, memory and logins for the SI Remote dashboard. Listens on 127.0.0.1 only.\"");
        await Proc.RunAsync(Proc.Sc, $"failure {ServiceName} reset= 86400 actions= restart/5000/restart/5000/restart/60000");
        using (var s = Svc.Find(ServiceName) ?? throw new InvalidOperationException("Usage monitor service was not created."))
            s.Start();
        if (!await Svc.WaitForStatusAsync(ServiceName, ServiceControllerStatus.Running, 30))
            throw new InvalidOperationException("The usage monitor service did not start.");
        for (var i = 0; i < 40 && !Listening(cfg.MonitorPort); i++) await Task.Delay(500);
        if (!Listening(cfg.MonitorPort))
            throw new InvalidOperationException($"The usage monitor started but does not answer yet. See {Path.Combine(ServerConfig.DataDir, "monitor.log")}.");
        await CreateShortcutAsync();
        Log.Write("usage monitor running");
    }

    public static bool IsInstalled()
    {
        using var s = Svc.Find(ServiceName);
        return s is not null;
    }

    public static bool IsRunning()
    {
        using var s = Svc.Find(ServiceName);
        if (s is null) return false;
        s.Refresh();
        return s.Status == ServiceControllerStatus.Running;
    }

    /// <summary>The Start menu shortcut "SI Remote Dashboard" for all users. It starts SIRemoteServer.exe --dashboard and holds no address.</summary>
    public static string ShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "SI Remote Dashboard.lnk");

    /// <summary>
    /// Adds (or, on every update, rewrites) "SI Remote Dashboard" in the Start menu for all users. It opens the admin window of this server.
    /// Failing to do so never stops an install.
    /// </summary>
    static async Task CreateShortcutAsync()
    {
        // 2.8: the server has no dashboard of its own any more: the "SI Remote Dashboard" Start menu shortcut of 2.5–2.7 is removed
        try { if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath); }
        catch (Exception e) { Log.Write($"Start menu shortcut: {e.Message}"); }
        // 2.3: "SI Remote Server" on the Public Desktop (opens this setup/management window). Logs its own problems; never throws.
        await Task.Run(ServerShortcut.Create);
    }

    static bool Listening(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);

    // ───────── replacing SIRemoteServer.exe while people use it ─────────

    /// <summary>
    /// Ends a usage monitor that did not stop (services run in session 0). Copies of this program in people's sessions (their
    /// SI Remote workspace, notice windows, an open admin window) are left alone: ending the workspace would also end every
    /// program the person opened from it, with their unsaved work.
    /// </summary>
    internal static void EndStuckMonitor()
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ServerConfig.ExePath)))
        {
            using (p)
            {
                try
                {
                    if (p.Id == Environment.ProcessId || p.SessionId != 0) continue;
                    p.Kill();
                    p.WaitForExit(5000);
                    Log.Write($"ended a usage monitor that did not stop (pid {p.Id})");
                }
                catch (Exception e) { Log.Write($"could not end a usage monitor that did not stop: {e.Message}"); }
            }
        }
    }

    /// <summary>
    /// Puts this program in place as SIRemoteServer.exe. While people's workspace or notice windows still run from the old file it
    /// cannot be overwritten; it is then renamed (Windows allows that for a running program), they keep running from it, and it is
    /// deleted when it is free: at the next update, or when the server restarts. New sign-ins use the new file.
    /// </summary>
    static void PlaceProgram()
    {
        var self = Environment.ProcessPath!;
        var target = ServerConfig.ExePath;
        if (string.Equals(Path.GetFullPath(self), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return;
        RemoveSetAside();
        for (var i = 0; ; i++)
        {
            try
            {
                File.Copy(self, target, true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (i < 6)
                {
                    Thread.Sleep(500); // a service that is stopping may still hold the file
                    continue;
                }
                if (!File.Exists(target)) throw;
                var aside = Path.Combine(ServerConfig.InstallDir, $"SIRemoteServer.old-{Guid.NewGuid():N}.exe");
                File.Move(target, aside);
                Log.Write("the previous program file is still in use in people's sessions; it was set aside and is deleted when it is free");
                if (!MoveFileEx(aside, null, MovefileDelayUntilReboot)) Log.Write("it will be deleted at the next update instead");
                File.Copy(self, target, true);
                return;
            }
        }
    }

    static void RemoveSetAside()
    {
        try
        {
            if (!Directory.Exists(ServerConfig.InstallDir)) return;
            foreach (var old in Directory.EnumerateFiles(ServerConfig.InstallDir, "SIRemoteServer.old-*.exe"))
            {
                try { File.Delete(old); }
                catch { /* still in use in someone's session: deleted next time */ }
            }
        }
        catch (Exception e) { Log.Write($"old program files: {e.Message}"); }
    }

    const int MovefileDelayUntilReboot = 0x4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "MoveFileExW")]
    static extern bool MoveFileEx(string lpExistingFileName, string? lpNewFileName, int dwFlags);
}
