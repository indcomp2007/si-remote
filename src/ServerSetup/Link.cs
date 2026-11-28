using System.Diagnostics;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SIRemote;

/// <summary>
/// The "SI Remote Link" service keeps this server's private connection to SI Remote open.
/// It runs the connection program (middleman.exe) with the server's key, which is kept in the registry
/// where only administrators can read it (never on a command line, so "sc qc" and Task Manager do not show it).
/// </summary>
internal static class LinkInstaller
{
    public const string ServiceName = "SIRemoteLink";

    /// <summary>Name the connection service had in SI Remote 1.4 and earlier.</summary>
    public const string EarlierServiceName = "Cloudflared";

    /// <summary>Raise this when LinkService itself changes. The next update then restarts the service, and the connection drops for a few seconds.</summary>
    public const int Revision = 2;

    /// <summary>Folder with the connection program and the copy of this program that hosts the service.</summary>
    public static string Dir => Path.Combine(ServerConfig.InstallDir, "link");
    public static string BinaryPath => Path.Combine(Dir, Env.TunnelFile);

    /// <summary>The service runs from its own copy, so updating SIRemoteServer.exe never interrupts the connection.</summary>
    public static string HostPath => Path.Combine(Dir, "SIRemoteLink.exe");

    static string EarlierDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "cloudflared");

    static readonly HttpClient Probe = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };

    /// <summary>"running", "stopped" or "missing" for the service that carries this server's connection (the new one, or the one from 1.4).</summary>
    public static string TunnelState()
    {
        var found = false;
        foreach (var name in new[] { ServiceName, EarlierServiceName })
        {
            try
            {
                using var s = new ServiceController(name);
                var status = s.Status; // throws when the service does not exist
                found = true;
                if (status == ServiceControllerStatus.Running) return "running";
            }
            catch (InvalidOperationException) { /* not installed */ }
        }
        return found ? "stopped" : "missing";
    }

    /// <summary>Text for the "Link service" line on the setup screens.</summary>
    public static string StateText()
    {
        using (var mine = Svc.Find(ServiceName))
        {
            if (mine is not null)
            {
                mine.Refresh();
                return mine.Status == ServiceControllerStatus.Running ? "Running" : mine.Status.ToString();
            }
        }
        using var earlier = Svc.Find(EarlierServiceName);
        return earlier is not null ? "Earlier version (moves to the new service on update)" : "Not installed";
    }

    /// <summary>Connection services already on this server: ours from an earlier setup, or the one from SI Remote 1.4.</summary>
    public static List<string> EarlierServices()
    {
        var names = Svc.FindLike("cloudflared");
        using (var mine = Svc.Find(ServiceName))
        {
            if (mine is not null) names.Add(ServiceName);
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ───────── Direct link ─────────

    /// <summary>Text for the "Connection" line: "Direct (port 443)" or "Private tunnel".</summary>
    public static string ConnectionText()
    {
        var s = DirectStore.LoadSettings();
        return s.Mode == "direct" ? $"Direct (port {s.Port})" : "Private tunnel";
    }

    /// <summary>Text for the "Direct link" line, or an empty text in tunnel mode.</summary>
    public static string DirectStatusText()
    {
        var s = DirectStore.LoadSettings();
        if (s.Mode != "direct") return "";
        var st = DirectStore.LoadState();
        if (!DirectStore.IsFresh(st) || st is null) return "Starting…";
        if (st.Listening) return $"Listening on port {st.Port}";
        return st.LastError.Length > 0 ? st.LastError : "Not listening";
    }

    /// <summary>Writes the service host and the server certificate and stores the direct settings. No connection program and no key are needed. Safe to repeat.</summary>
    public static async Task PrepareDirectAsync(int rdpPort)
    {
        await StopAndRemoveOwnAsync();
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Dir);
            CopyHost();
            DirectStore.EnsureServerCert();
            var port = DirectStore.SuggestPort();
            DirectStore.SaveSettings(new DirectSettings { Mode = "direct", Port = port, RdpPort = rdpPort, WorkerPort = 0 });
            ServerConfig.SaveLinkRevision(Revision);
            Log.Write($"direct link prepared for port {port}");
        });
    }

    /// <summary>Waits until the direct link reports that it listens. Throws the link's own sentence when it does not within the time.</summary>
    public static async Task WaitDirectReadyAsync(int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            var st = DirectStore.LoadState();
            if (DirectStore.IsFresh(st) && st is not null && st.Listening) return;
            await Task.Delay(1000);
        }
        var last = DirectStore.LoadState();
        var why = last is not null && last.LastError.Length > 0 ? last.LastError : "The direct link did not start listening in time. See the log for details.";
        throw new InvalidOperationException(why);
    }

    /// <summary>Gets the connection key and the connection program ready for tunnel mode (used by the monitor when the SI Remote service switches this server to the private tunnel).</summary>
    public static async Task PrepareTunnelAsync(ServerConfig cfg)
    {
        var token = await FetchTokenAsync(cfg);
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Dir);
            if (!Env.TunnelBinaryUpToDate(BinaryPath)) Env.ExtractTunnelBinary(BinaryPath);
            ServerConfig.SaveLinkToken(token);
        });
    }

    /// <summary>Server Setup without the monitor: opens the direct port in Windows Firewall. With the monitor installed it keeps the rule instead.</summary>
    public static void EnsureOwnRule(int port)
    {
        try
        {
            if (MonitorInstaller.IsInstalled()) return;
            Proc.RunAsync(Proc.Netsh, $"advfirewall firewall delete rule name=\"{Monitor.Firewall.LinkRuleName}\"").GetAwaiter().GetResult();
            Proc.RunAsync(Proc.Netsh, $"advfirewall firewall add rule name=\"{Monitor.Firewall.LinkRuleName}\" dir=in action=allow protocol=TCP localport={port} profile=any program=\"{HostPath}\" enable=yes").GetAwaiter().GetResult();
        }
        catch (Exception e) { Log.Write($"direct: could not open the port in the firewall: {e.Message}"); }
    }

    public static void RemoveOwnRule()
    {
        try
        {
            if (MonitorInstaller.IsInstalled()) return;
            Proc.RunAsync(Proc.Netsh, $"advfirewall firewall delete rule name=\"{Monitor.Firewall.LinkRuleName}\"").GetAwaiter().GetResult();
        }
        catch (Exception e) { Log.Write($"direct: could not remove the firewall rule: {e.Message}"); }
    }

    // ───────── Fresh install ─────────

    /// <summary>Writes the connection program and the service host, and stores the key. Safe to repeat.</summary>
    public static async Task PrepareAsync(string token)
    {
        await StopAndRemoveOwnAsync();
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Dir);
            CopyHost();
            Env.ExtractTunnelBinary(BinaryPath);
            ServerConfig.SaveLinkToken(token);
            ServerConfig.SaveLinkRevision(Revision);
        });
    }

    /// <summary>Creates the service, starts it and waits until Windows reports it running.</summary>
    public static async Task StartServiceAsync()
    {
        var (code, output) = await Proc.RunAsync(Proc.Sc,
            $"create {ServiceName} binPath= \"\\\"{HostPath}\\\" --link\" start= auto DisplayName= \"SI Remote Link\"");
        if (code != 0) throw new InvalidOperationException($"Could not create the link service:\n{output}");
        await Proc.RunAsync(Proc.Sc, $"description {ServiceName} \"Keeps this server's private SI Remote connection open.\"");
        await Proc.RunAsync(Proc.Sc, $"failure {ServiceName} reset= 86400 actions= restart/5000/restart/5000/restart/30000");
        using (var s = Svc.Find(ServiceName) ?? throw new InvalidOperationException("The link service was not created."))
            s.Start();
        if (!await Svc.WaitForStatusAsync(ServiceName, ServiceControllerStatus.Running, 60))
            throw new InvalidOperationException("The link service did not start. See the log for details.");
    }

    public static async Task InstallAsync(string token)
    {
        Log.Write("installing the link service");
        await PrepareAsync(token);
        await StartServiceAsync();
    }

    // ───────── Update and move from SI Remote 1.4 ─────────

    /// <summary>
    /// Brings the link service up to date. A server still on SI Remote 1.4 moves to the new service: the new one starts next to the old one
    /// (a connection can have several connectors), and the old one is removed only after the new one is connected.
    /// Returns the text for the setup screen.
    /// </summary>
    public static async Task<string> EnsureAsync(ServerConfig cfg)
    {
        bool installed;
        using (var probe = Svc.Find(ServiceName)) installed = probe is not null;
        if (installed) return await RefreshAsync(cfg);

        bool earlier;
        using (var old = Svc.Find(EarlierServiceName)) earlier = old is not null;
        if (!earlier) throw new InvalidOperationException("The SI Remote link service is missing on this server. Use Set up again.");

        Log.Write("moving this server to the new link service");
        var token = await FetchTokenAsync(cfg);
        await InstallAsync(token);
        if (!await WaitReadyAsync(90))
        {
            Log.Write("the new link service did not connect; keeping the earlier one");
            await StopAndRemoveOwnAsync();
            ServerConfig.DeleteLink();
            throw new InvalidOperationException(
                "The new link service could not connect, so the earlier one was kept and nothing changed.\n\n" +
                "Check this server's internet connection, then try again.");
        }
        await RetireEarlierAsync();
        return "Moved to the new link service";
    }

    static async Task<string> RefreshAsync(ServerConfig cfg)
    {
        if (DirectStore.LoadSettings().Mode == "direct") return await RefreshDirectAsync();
        var token = ServerConfig.LoadLinkToken();
        var programOk = Env.TunnelBinaryUpToDate(BinaryPath);
        var hostOk = ServerConfig.LoadLinkRevision() == Revision && File.Exists(HostPath);
        if (token is not null && programOk && hostOk)
        {
            using (var running = Svc.Find(ServiceName))
            {
                if (running is not null && running.Status != ServiceControllerStatus.Running)
                {
                    try { running.Start(); } catch (Exception e) { Log.Write($"start {ServiceName}: {e.Message}"); }
                }
            }
            return "Already up to date";
        }

        Log.Write("updating the link service");
        var key = token ?? await FetchTokenAsync(cfg);
        using (var s = Svc.Find(ServiceName))
        {
            if (s is not null && s.Status != ServiceControllerStatus.Stopped)
            {
                try { s.Stop(); } catch (Exception e) { Log.Write($"stop {ServiceName}: {e.Message}"); }
            }
        }
        await Svc.WaitForStatusAsync(ServiceName, ServiceControllerStatus.Stopped, 30);
        await Task.Run(() => KillOwnTunnel());
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Dir);
            if (!hostOk) CopyHost();
            if (!programOk) Env.ExtractTunnelBinary(BinaryPath);
            ServerConfig.SaveLinkToken(key);
            ServerConfig.SaveLinkRevision(Revision);
        });
        using (var s = Svc.Find(ServiceName) ?? throw new InvalidOperationException("The link service disappeared."))
            s.Start();
        if (!await Svc.WaitForStatusAsync(ServiceName, ServiceControllerStatus.Running, 60))
            throw new InvalidOperationException("The link service did not start again. See the log for details.");
        if (!await WaitReadyAsync(90))
            throw new InvalidOperationException("The link service started but is not connected yet. Check this server's internet connection, then click Retry.");
        return "Updated and running";
    }

    static async Task<string> RefreshDirectAsync()
    {
        var hostOk = ServerConfig.LoadLinkRevision() == Revision && File.Exists(HostPath);
        if (hostOk)
        {
            using (var running = Svc.Find(ServiceName))
            {
                if (running is not null && running.Status != ServiceControllerStatus.Running)
                {
                    try { running.Start(); } catch (Exception e) { Log.Write($"start {ServiceName}: {e.Message}"); }
                }
            }
            return "Already up to date";
        }

        Log.Write("updating the link service");
        using (var s = Svc.Find(ServiceName))
        {
            if (s is not null && s.Status != ServiceControllerStatus.Stopped)
            {
                try { s.Stop(); } catch (Exception e) { Log.Write($"stop {ServiceName}: {e.Message}"); }
            }
        }
        await Svc.WaitForStatusAsync(ServiceName, ServiceControllerStatus.Stopped, 30);
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Dir);
            CopyHost();
            ServerConfig.SaveLinkRevision(Revision);
        });
        using (var s = Svc.Find(ServiceName) ?? throw new InvalidOperationException("The link service disappeared."))
            s.Start();
        if (!await Svc.WaitForStatusAsync(ServiceName, ServiceControllerStatus.Running, 60))
            throw new InvalidOperationException("The link service did not start again. See the log for details.");
        await WaitDirectReadyAsync(60);
        return "Updated and running";
    }

    /// <summary>
    /// "Restart the link" in Server Setup: stops the link service, ends a connection program left behind, and starts the service again.
    /// PCs reconnect by themselves within a minute. Works without the usage monitor. Throws with a plain sentence when it cannot.
    /// </summary>
    public static async Task RestartAsync()
    {
        bool installed;
        using (var probe = Svc.Find(ServiceName)) installed = probe is not null;
        if (!installed) throw new InvalidOperationException("The SI Remote link service is not installed on this server.");
        Log.Write("restarting the link service");
        using (var s = Svc.Find(ServiceName))
        {
            if (s is not null && s.Status != ServiceControllerStatus.Stopped)
            {
                try { s.Stop(); } catch (Exception e) { Log.Write($"stop {ServiceName}: {e.Message}"); }
            }
        }
        await Svc.WaitForStatusAsync(ServiceName, ServiceControllerStatus.Stopped, 30);
        KillOwnTunnel();
        using (var s = Svc.Find(ServiceName) ?? throw new InvalidOperationException("The SI Remote link service is not installed on this server."))
        {
            try
            {
                s.Refresh();
                if (s.Status != ServiceControllerStatus.Running) s.Start();
            }
            catch (InvalidOperationException e)
            {
                Log.Write($"start {ServiceName}: {e.Message}");
                throw new InvalidOperationException("The link service did not start again. See the log for details.");
            }
        }
        if (!await Svc.WaitForStatusAsync(ServiceName, ServiceControllerStatus.Running, 60))
            throw new InvalidOperationException("The link service did not start again. See the log for details.");
        Log.Write("link service restarted");
    }

    /// <summary>True once the connection program reports at least one live connection.</summary>
    public static async Task<bool> WaitReadyAsync(int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            var port = ServerConfig.LoadLinkHealthPort();
            if (port > 0)
            {
                try
                {
                    using var r = await Probe.GetAsync($"http://127.0.0.1:{port}/ready");
                    if (r.IsSuccessStatusCode) return true;
                }
                catch { /* not up yet */ }
            }
            await Task.Delay(1000);
        }
        return false;
    }

    // ───────── Helpers ─────────

    static void CopyHost()
    {
        var self = Environment.ProcessPath!;
        if (string.Equals(Path.GetFullPath(self), Path.GetFullPath(HostPath), StringComparison.OrdinalIgnoreCase)) return;
        for (var i = 0; ; i++)
        {
            try { File.Copy(self, HostPath, true); break; }
            catch (IOException) when (i < 20) { Thread.Sleep(500); } // the old service may still be releasing the file
        }
    }

    static async Task StopAndRemoveOwnAsync()
    {
        await Svc.StopAndDeleteAsync(ServiceName);
        await Task.Run(() => KillOwnTunnel());
    }

    /// <summary>Ends connection programs started from this server's link folder. A copy left running would lock the file.</summary>
    public static void KillOwnTunnel()
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Env.TunnelFile)))
        {
            using (p)
            {
                try
                {
                    if (p.MainModule?.FileName is { } f && f.StartsWith(Dir, StringComparison.OrdinalIgnoreCase)) { p.Kill(true); p.WaitForExit(5000); }
                }
                catch { /* already gone, or not ours */ }
            }
        }
    }

    /// <summary>Removes the connection service SI Remote 1.4 installed, with its program, event-log entry and folder.</summary>
    static async Task RetireEarlierAsync()
    {
        Log.Write("removing the earlier connection service");
        await Svc.StopAndDeleteAsync(EarlierServiceName);
        Svc.DeleteEventSource(EarlierServiceName);
        await Task.Run(() =>
        {
            foreach (var p in Process.GetProcessesByName("cloudflared"))
            {
                using (p)
                {
                    try
                    {
                        if (p.MainModule?.FileName is { } f && f.StartsWith(EarlierDir, StringComparison.OrdinalIgnoreCase)) { p.Kill(true); p.WaitForExit(5000); }
                    }
                    catch { /* already gone, or not ours */ }
                }
            }
            try { if (Directory.Exists(EarlierDir)) Directory.Delete(EarlierDir, true); }
            catch (Exception e) { Log.Write($"could not remove the earlier folder: {e.Message}"); }
        });
    }

    /// <summary>This server's connection key: from the SI Remote service, else read from the service SI Remote 1.4 installed.</summary>
    static async Task<string> FetchTokenAsync(ServerConfig cfg)
    {
        var secret = ServerConfig.LoadAgentSecret();
        if (secret is not null && cfg.Subdomain.Length > 0)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                using var msg = new HttpRequestMessage(HttpMethod.Post, $"{cfg.ProvisionBase.TrimEnd('/')}/api/agent/tunnel-token");
                msg.Headers.Add("X-Agent-Server", cfg.Subdomain);
                msg.Headers.Add("X-Agent-Key", secret);
                using var r = await http.SendAsync(msg);
                if (r.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                    if (doc.RootElement.TryGetProperty("token", out var t) && t.GetString() is { Length: > 20 } token) return token;
                }
                else Log.Write($"connection key request refused ({(int)r.StatusCode})");
            }
            catch (Exception e) { Log.Write($"connection key request failed: {SafeText.Clean(e.Message)}"); }
        }
        return FromEarlierService()
            ?? throw new InvalidOperationException("Could not get this server's connection key from the SI Remote service.\n\n" +
                "Check the internet connection and that the SI Remote service has been updated to this version, then try again.");
    }

    static string? FromEarlierService()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{EarlierServiceName}");
            if (k?.GetValue("ImagePath") is not string image) return null;
            var m = Regex.Match(image, @"--token\s+([A-Za-z0-9_\-=+/.]{40,})");
            return m.Success ? m.Groups[1].Value : null;
        }
        catch { return null; }
    }
}

/// <summary>
/// Windows service that keeps this server's link open. In tunnel mode it runs the connection program and starts it again whenever it stops;
/// in direct mode it runs the direct listener inside this process. It reads the mode again every 10 seconds and switches without a restart.
/// </summary>
internal sealed class LinkService : ServiceBase
{
    Thread? worker;
    volatile bool stopping;
    Process? child;
    readonly CancellationTokenSource stopSource = new();

    public LinkService()
    {
        ServiceName = LinkInstaller.ServiceName;
        CanStop = true;
        CanShutdown = true;
    }

    protected override void OnStart(string[] args)
    {
        Log.FilePath = Path.Combine(ServerConfig.DataDir, "link.log");
        worker = new Thread(Run) { IsBackground = true, Name = "link" };
        worker.Start();
    }

    static DirectSettings ReadSettings()
    {
        try { return DirectStore.LoadSettings(); }
        catch { return new DirectSettings(); }
    }

    void Run()
    {
        var quick = 0;
        var lastMode = "";
        while (!stopping)
        {
            if (ReadSettings().Mode == "direct")
            {
                if (lastMode != "direct") { lastMode = "direct"; Log.Write("link mode: direct"); }
                try { RunDirect(); }
                catch (Exception e) { Log.Write($"direct link error: {Env.Scrub(e.Message)}"); Pause(10_000); }
                continue;
            }
            if (lastMode != "tunnel")
            {
                lastMode = "tunnel";
                Log.Write("link mode: private tunnel");
                try { DirectStore.SaveState(new DirectState { Mode = "tunnel", Listening = false, At = DateTimeOffset.Now.ToString("o") }); } catch { }
                LinkInstaller.RemoveOwnRule();
            }

            var started = DateTime.UtcNow;
            var switched = false;
            try
            {
                var token = ServerConfig.LoadLinkToken();
                if (string.IsNullOrEmpty(token)) { Log.Write("no connection key stored; waiting"); Pause(30_000); continue; }
                if (!File.Exists(LinkInstaller.BinaryPath)) { Log.Write("connection program is missing; waiting"); Pause(30_000); continue; }

                LinkInstaller.KillOwnTunnel(); // a copy left behind by an earlier crash
                var port = FreeHealthPort();
                ServerConfig.SaveLinkHealthPort(port);
                var psi = new ProcessStartInfo(LinkInstaller.BinaryPath, $"tunnel --no-autoupdate --metrics 127.0.0.1:{port} --loglevel info run")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = LinkInstaller.Dir,
                };
                // Passed through the environment so the key never shows on a command line.
                psi.Environment["TUNNEL_TOKEN"] = token;
                var proc = Process.Start(psi) ?? throw new InvalidOperationException("the connection program did not start");
                child = proc;
                proc.OutputDataReceived += (_, e) => { if (e.Data is not null) Log.Write(Env.Scrub(e.Data)); };
                proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) Log.Write(Env.Scrub(e.Data)); };
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                Log.Write($"link started (pid {proc.Id}), health port {port}");
                var modeCheck = DateTime.UtcNow;
                while (!proc.WaitForExit(2000))
                {
                    if (stopping) break;
                    if ((DateTime.UtcNow - modeCheck).TotalSeconds < 10) continue;
                    modeCheck = DateTime.UtcNow;
                    if (ReadSettings().Mode == "direct")
                    {
                        Log.Write("switching to the direct link");
                        switched = true;
                        try { proc.Kill(true); } catch { }
                        proc.WaitForExit(5000);
                        break;
                    }
                }
                if (proc.HasExited) Log.Write($"link exited ({proc.ExitCode})");
            }
            catch (Exception e) { Log.Write($"link error: {Env.Scrub(e.Message)}"); }
            if (switched) { quick = 0; continue; }

            // Start again quickly after a one-off stop, but slow down when it keeps failing right away.
            quick = (DateTime.UtcNow - started).TotalSeconds < 30 ? Math.Min(quick + 1, 6) : 0;
            Pause(Math.Min(60_000, 5_000 * (1 << quick)));
        }
    }

    /// <summary>Runs the direct listener until the mode or the port changes, or the service stops.</summary>
    void RunDirect()
    {
        LinkInstaller.KillOwnTunnel();   // a connection program left over from tunnel mode
        var settings = ReadSettings();
        var port = settings.Port;
        LinkInstaller.EnsureOwnRule(port);

        // The same local health answer the connection program gives, so the usage monitor and Server Setup need no special case.
        var healthPort = FreeHealthPort();
        try { ServerConfig.SaveLinkHealthPort(healthPort); } catch (Exception e) { Log.Write($"health port: {e.Message}"); }
        using var listener = new DirectListener(port);
        DirectHealth? health = null;
        try
        {
            health = new DirectHealth(healthPort, () => listener.Listening);
            health.Start();
        }
        catch (Exception e)
        {
            Log.Write($"direct: health answer not started: {e.Message}");
            health = null;
        }
        try
        {
            listener.Start(stopSource.Token);
            var check = DateTime.UtcNow;
            while (!stopping)
            {
                Pause(1000);
                if ((DateTime.UtcNow - check).TotalSeconds < 10) continue;
                check = DateTime.UtcNow;
                var now = ReadSettings();
                if (now.Mode != "direct" || now.Port != port) { Log.Write("direct link: settings changed"); break; }
            }
        }
        finally
        {
            try { health?.Dispose(); } catch { }
        }
    }

    static int FreeHealthPort()
    {
        var used = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.Port).ToHashSet();
        for (var p = 20260; p < 20360; p++) if (!used.Contains(p)) return p;
        return 20260;
    }

    void Pause(int ms)
    {
        for (var i = 0; i < ms / 250 && !stopping; i++) Thread.Sleep(250);
    }

    protected override void OnStop()
    {
        stopping = true;
        try { stopSource.Cancel(); } catch { }
        try { child?.Kill(true); } catch { }
        worker?.Join(8000);
    }

    protected override void OnShutdown() => OnStop();
}
