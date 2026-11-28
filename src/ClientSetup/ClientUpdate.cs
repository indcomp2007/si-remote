using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SIRemote;

/// <summary>
/// 2.4: what the SI Remote service offers in a check-in answer under <c>update.user</c> (or <c>update.server</c> for servers):
/// the version PCs should move to, the size of its UserSetup.exe and the SHA-256 the service computed when it was uploaded.
/// </summary>
internal sealed record UpdateOffer(string Version, long Size, string Sha256)
{
    static readonly Regex VersionRe = new(@"^\d{1,3}\.\d{1,4}(\.\d{1,5})?$", RegexOptions.Compiled);
    static readonly Regex ShaRe = new("^[0-9a-f]{64}$", RegexOptions.Compiled);

    /// <summary>The offer under root.update.&lt;member&gt;, or null when there is none or it is not in the agreed form.</summary>
    public static UpdateOffer? Parse(JsonElement root, string member)
    {
        try
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("update", out var u) || u.ValueKind != JsonValueKind.Object) return null;
            if (!u.TryGetProperty(member, out var o) || o.ValueKind != JsonValueKind.Object) return null;
            return FromObject(o);
        }
        catch { return null; }
    }

    /// <summary>2.7: an offer given as the object itself ({ version, size, sha256 }: the admin app's GET /api/a/release/check), or null.</summary>
    public static UpdateOffer? FromObject(JsonElement o)
    {
        try
        {
            if (o.ValueKind != JsonValueKind.Object) return null;
            var version = Jx.Str(o, "version");
            var sha = Jx.Str(o, "sha256").ToLowerInvariant();
            var size = Jx.Long(o, "size") ?? 0;
            if (!VersionRe.IsMatch(version) || !ShaRe.IsMatch(sha) || size <= 0 || size > 200L * 1024 * 1024) return null;
            return new UpdateOffer(version, size, sha);
        }
        catch { return null; }
    }

    /// <summary>True when <paramref name="a"/> is a higher version than <paramref name="b"/> ("2.10" is higher than "2.9").</summary>
    public static bool Newer(string a, string b)
    {
        var x = a.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var y = b.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
            if (p != q) return p > q;
        }
        return false;
    }
}

/// <summary>
/// 2.4: the connector service updates the PC program by itself. When a check-in answer offers a newer UserSetup, the file is fetched
/// from the SI Remote service (device-authenticated, resumed with Range after a break) into <c>%ProgramData%\SIRemote\update\UserSetup-&lt;version&gt;.exe.part</c>,
/// checked against the SHA-256 the service gave, renamed to <c>.exe</c>, and started as <c>UserSetup-&lt;version&gt;.exe --update-silent</c>
/// (as SYSTEM, from the service) once nobody on this PC has a remote screen open. While someone has, it tries again every 10 minutes.
/// The installer (<see cref="RunSilent"/> → <see cref="ClientInstaller.UpdateAsync"/>) replaces SIRemote.exe and restarts this service.
/// The folder is open to SYSTEM and administrators only, and the file is hashed again right before it is started. Everything is logged to connector.log.
/// 2.7: every step is also written to notice.json (<see cref="UpdateNotice"/>: waiting / updating / updated / failed) so the people on the PC see it,
/// the installer starts 12 seconds after "updating" was announced, and the check-in reports <see cref="Report"/> (upd).
/// </summary>
internal static class ClientUpdater
{
    public static string Dir => Path.Combine(ClientConfig.DataDir, "update");
    static readonly TimeSpan BusyRetry = TimeSpan.FromMinutes(10);
    static readonly TimeSpan FailRetry = TimeSpan.FromMinutes(30);
    /// <summary>2.7: between "SI Remote is updating to X…" (notice.json, shown by the helpers that poll every 10 s) and the installer, which ends those helpers.</summary>
    static readonly TimeSpan AnnounceDelay = TimeSpan.FromSeconds(12);
    static readonly HttpClient Http = new() { BaseAddress = new Uri(Secrets.ProvisionBase), Timeout = TimeSpan.FromMinutes(30) };

    static readonly object Gate = new();
    static UpdateOffer? wanted;                // the newest offer heard (null until one arrives)
    static (string Id, string Secret) device;   // the registration the offer came with (used to download)
    static Task? downloading;
    static string? ready;                       // the verified installer, when there is one
    static DateTime nextTryUtc = DateTime.MinValue;
    static DateTime nextDownloadUtc = DateTime.MinValue;
    static bool busyLogged, started;
    static int failures, attempts;
    const int MaxAttempts = 3;

    // ───────── on the service's side ─────────

    /// <summary>A check-in answer offered an update. Only a version newer than this program's is kept; the download starts in the background.</summary>
    public static void Offer(UpdateOffer offer, (string Id, string Secret) dev)
    {
        if (!UpdateOffer.Newer(offer.Version, AppInfo.Version)) return;
        lock (Gate)
        {
            if (started) return;
            var same = wanted is not null && wanted.Version == offer.Version && wanted.Sha256 == offer.Sha256;
            if (!same)
            {
                wanted = offer; device = dev; ready = null; failures = 0; attempts = 0; nextDownloadUtc = DateTime.MinValue; busyLogged = false;
                Log.Write($"the SI Remote service offers version {offer.Version} ({offer.Size / 1048576} MB); this PC runs {AppInfo.Version}");
            }
            else device = dev;
            if (ready is null && downloading is null && DateTime.UtcNow >= nextDownloadUtc)
                downloading = Task.Run(() => DownloadAsync(offer, dev));
        }
    }

    /// <summary>
    /// Called at the end of every check-in round: starts the installer when a verified file is here and no remote screen is open
    /// on this PC (no live connection to any server's local port). While one is open, it tries again 10 minutes later.
    /// </summary>
    public static void Tick(IEnumerable<ClientConfig> servers)
    {
        string path;
        UpdateOffer offer;
        lock (Gate)
        {
            if (started || ready is null || wanted is null || DateTime.UtcNow < nextTryUtc || attempts >= MaxAttempts) return;
            path = ready; offer = wanted;
        }
        var list = servers.ToList();
        if (!Idle(list))
        {
            if (!busyLogged) Log.Write($"update to {offer.Version} is ready; waiting until no remote screen is open on this PC (checked every 10 minutes)");
            lock (Gate) { busyLogged = true; nextTryUtc = DateTime.UtcNow + BusyRetry; }
            UpdateNotice.Write("waiting", offer.Version);   // 2.7: the sign-in window's footer says an update is ready
            return;
        }
        try
        {
            if (!File.Exists(path) || !string.Equals(Hash(path), offer.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                Log.Write($"the downloaded installer for {offer.Version} no longer matches its fingerprint; it is fetched again");
                try { File.Delete(path); } catch { }
                lock (Gate) { ready = null; nextDownloadUtc = DateTime.MinValue; if (downloading is null) downloading = Task.Run(() => DownloadAsync(offer, device)); }
                return;
            }
            lock (Gate) { attempts++; started = true; }
            // 2.7: first the notice, so every signed-in person sees "SI Remote is updating to X…"; the installer follows a few seconds later
            UpdateNotice.Write("updating", offer.Version);
            _ = Task.Run(async () =>
            {
                await Task.Delay(AnnounceDelay);
                Launch(path, offer, list);
            });
        }
        catch (Exception e)
        {
            Log.Write($"update to {offer.Version} could not be started: {Redact.Text(e.Message)}");
            lock (Gate) { started = false; nextTryUtc = DateTime.UtcNow + BusyRetry; }
        }
    }

    /// <summary>Starts the installer (after the notice went out), unless someone opened a remote screen in the meantime. Never throws.</summary>
    static void Launch(string path, UpdateOffer offer, List<ClientConfig> servers)
    {
        try
        {
            if (!Idle(servers))
            {
                Log.Write($"a remote screen was opened just before the update to {offer.Version}; it waits");
                lock (Gate) { started = false; attempts = Math.Max(0, attempts - 1); busyLogged = true; nextTryUtc = DateTime.UtcNow + BusyRetry; }
                UpdateNotice.Write("waiting", offer.Version);
                return;
            }
            var p = Process.Start(new ProcessStartInfo(path, "--update-silent") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Dir })
                ?? throw new InvalidOperationException("the installer did not start");
            Log.Write($"update to {offer.Version} started (pid {p.Id}, attempt {attempts} of {MaxAttempts}); this service will be stopped and started again by it");
            // Normally this service is gone before the installer ends. If it is still here, the installer gave up: try again later, a few times.
            _ = Task.Run(async () =>
            {
                try
                {
                    await p.WaitForExitAsync();
                    var code = p.ExitCode;
                    Log.Write($"the installer for {offer.Version} ended with code {code} while this service still runs" + (attempts >= MaxAttempts ? "; giving up on this version until the service offers another" : "; trying again in 30 minutes"));
                    lock (Gate) { started = false; nextTryUtc = DateTime.UtcNow + FailRetry; }
                    UpdateNotice.Write("failed", offer.Version);
                }
                catch { lock (Gate) started = false; }
                finally { p.Dispose(); }
            });
        }
        catch (Exception e)
        {
            Log.Write($"update to {offer.Version} could not be started: {Redact.Text(e.Message)}");
            lock (Gate) { started = false; nextTryUtc = DateTime.UtcNow + BusyRetry; }
            UpdateNotice.Write("failed", offer.Version);
        }
    }

    /// <summary>
    /// 2.7: what this PC tells the service in its check-in (upd): { state, version } while it works on an update — "downloading", "ready"
    /// (downloaded, about to install), "waiting" (a remote screen is open), "updating", "failed" (gave up after 3 attempts) — or null.
    /// </summary>
    public static Dictionary<string, string>? Report()
    {
        lock (Gate)
        {
            if (wanted is null || !UpdateOffer.Newer(wanted.Version, AppInfo.Version)) return null;
            var state = started ? "updating" : attempts >= MaxAttempts ? "failed" : ready is not null ? (busyLogged ? "waiting" : "ready") : "downloading";
            return new Dictionary<string, string> { ["state"] = state, ["version"] = wanted.Version };
        }
    }

    /// <summary>At service start: installers of this version or older are of no use any more, and a half-finished download of them neither.</summary>
    public static void CleanUp()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir, "UserSetup-*.exe*"))
            {
                var m = Regex.Match(Path.GetFileName(f), @"^UserSetup-(\d+(?:\.\d+)*)\.exe(\.part)?$");
                if (!m.Success) continue;
                if (UpdateOffer.Newer(m.Groups[1].Value, AppInfo.Version)) continue;
                try { File.Delete(f); Log.Write($"removed the installer {Path.GetFileName(f)} (this PC now runs {AppInfo.Version})"); } catch { }
            }
        }
        catch (Exception e) { Log.Write($"update folder: {e.GetType().Name}"); }
    }

    /// <summary>True when no live connection to any server's local port exists, i.e. no remote screen is open on this PC.</summary>
    static bool Idle(IEnumerable<ClientConfig> servers)
    {
        try
        {
            var ports = servers.Select(s => s.LocalPort).Where(p => p > 0).ToHashSet();
            if (ports.Count == 0) return true;
            foreach (var c in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
            {
                if (c.State != TcpState.Established) continue;
                if (ports.Contains(c.LocalEndPoint.Port) || ports.Contains(c.RemoteEndPoint.Port)) return false;
            }
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"could not tell whether a remote screen is open ({e.GetType().Name}); the update waits");
            return false;
        }
    }

    static async Task DownloadAsync(UpdateOffer offer, (string Id, string Secret) dev)
    {
        var final = Path.Combine(Dir, $"UserSetup-{offer.Version}.exe");
        var part = final + ".part";
        try
        {
            EnsureDir();
            if (File.Exists(final) && string.Equals(Hash(final), offer.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                Log.Write($"the installer for {offer.Version} was already here and matches its fingerprint");
                lock (Gate) { ready = final; nextTryUtc = DateTime.MinValue; }
                return;
            }
            try { File.Delete(final); } catch { }
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (have > offer.Size) { File.Delete(part); have = 0; }
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/pc/release/user/{offer.Version}");
            request.Headers.TryAddWithoutValidation("X-Device-Id", dev.Id);
            request.Headers.TryAddWithoutValidation("X-Device-Secret", dev.Secret);
            if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
            using var r = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            if ((int)r.StatusCode == 416) { File.Delete(part); throw new InvalidOperationException("the service refused to resume the download; starting over"); }
            if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"the service answered {(int)r.StatusCode}");
            if (r.Headers.TryGetValues("X-Sha256", out var fps) && fps.FirstOrDefault() is { } fp && !string.Equals(fp, offer.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(part); } catch { }
                throw new InvalidOperationException("the file on the service changed; it is fetched again at the next check-in");
            }
            var resumed = (int)r.StatusCode == 206 && have > 0;
            if (!resumed && have > 0) { File.Delete(part); have = 0; }
            Log.Write(resumed ? $"resuming the download of version {offer.Version} at {have / 1048576} MB" : $"downloading version {offer.Version} ({offer.Size / 1048576} MB)");
            await using (var fs = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            await using (var body = await r.Content.ReadAsStreamAsync())
            {
                var buf = new byte[1 << 16];
                int n;
                while ((n = await body.ReadAsync(buf)) > 0) await fs.WriteAsync(buf.AsMemory(0, n));
            }
            var len = new FileInfo(part).Length;
            if (len != offer.Size) throw new InvalidOperationException($"the file is {len} bytes, the service said {offer.Size}; it is resumed at the next check-in");
            var hash = Hash(part);
            if (!string.Equals(hash, offer.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(part); } catch { }
                throw new InvalidOperationException("the downloaded file does not match its fingerprint; it is fetched again");
            }
            File.Move(part, final, true);
            Log.Write($"version {offer.Version} downloaded and verified; it is installed when no remote screen is open");
            lock (Gate) { ready = final; failures = 0; nextTryUtc = DateTime.MinValue; }
        }
        catch (Exception e)
        {
            lock (Gate)
            {
                failures++;
                nextDownloadUtc = DateTime.UtcNow + TimeSpan.FromMinutes(Math.Min(240, 30 * failures));
            }
            Log.Write($"download of version {offer.Version} failed: {Redact.Text(e.Message)} (next try in {Math.Min(240, 30 * failures)} minutes)");
        }
        finally
        {
            lock (Gate) downloading = null;
        }
    }

    /// <summary>The update folder, open to SYSTEM and administrators only (a standard user must not be able to swap the file the service starts).</summary>
    internal static void EnsureDir()
    {
        Directory.CreateDirectory(Dir);
        try
        {
            var di = new DirectoryInfo(Dir);
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            var flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
        }
        catch (Exception e) { Log.Write($"update folder permissions: {e.GetType().Name}"); }
    }

    static string Hash(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    // ───────── in the installer started by the service (UserSetup-<version>.exe --update-silent) ─────────

    /// <summary>
    /// <c>--update-silent</c>: installs this program over the one on this PC with no window (started by the connector service as SYSTEM).
    /// Returns the exit code: 0 done, 1 failed, 2 no administrator permission. Everything goes to connector.log.
    /// </summary>
    public static int RunSilent()
    {
        try { Log.FilePath = Path.Combine(ClientConfig.DataDir, "connector.log"); } catch { }
        Log.Write($"silent update to {AppInfo.Version} started from {Path.GetFileName(Environment.ProcessPath ?? "")}");
        if (!Env.IsAdmin()) { Log.Write("silent update: no administrator permission; nothing was changed"); return 2; }
        var installed = ClientInstaller.InstalledVersion();
        if (installed is not null && !UpdateOffer.Newer(AppInfo.Version, installed) && installed != AppInfo.Version)
        {
            Log.Write($"silent update: this PC already runs {installed}, which is newer than {AppInfo.Version}; nothing was changed");
            return 0;
        }
        try
        {
            ClientInstaller.UpdateAsync(silent: true).GetAwaiter().GetResult();
            Log.Write($"silent update to {AppInfo.Version} complete");
            UpdateNotice.Write("updated", AppInfo.Version);   // 2.7: the helpers (already started again) show "SI Remote was updated to X"
            return 0;
        }
        catch (Exception e)
        {
            Log.Write($"silent update to {AppInfo.Version} failed: {Redact.Text(e.Message)}");
            UpdateNotice.Write("failed", AppInfo.Version);   // 2.7: "SI Remote could not be updated to X. It keeps working as before."
            try { RestartHelpersInSessions(); } catch { }   // 2.7: the helpers were ended for the copy; bring them back so the notice is seen (each runs once per session)
            // the service must run again whatever happened, or this PC loses its connections
            try
            {
                using var s = Svc.Find(ClientConfig.ServiceName);
                if (s is not null && s.Status != System.ServiceProcess.ServiceControllerStatus.Running && s.Status != System.ServiceProcess.ServiceControllerStatus.StartPending) s.Start();
            }
            catch (Exception e2) { Log.Write($"silent update: the service could not be started again: {e2.Message}"); }
            return 1;
        }
    }

    /// <summary>
    /// After a silent update the per-user helpers (the hotkey listener and the USB-drive notice) were ended in every session so the program file
    /// could be replaced; this starts them again in each signed-in session, as that person. Only SYSTEM can do this. Never throws.
    /// </summary>
    public static void RestartHelpersInSessions()
    {
        var sessions = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            using (p) { try { if (p.SessionId > 0) sessions.Add(p.SessionId); } catch { } }
        }
        foreach (var sid in sessions)
        {
            var a = UserSession.StartAsUser(sid, ClientConfig.ExePath, "--hotkey");
            var b = UserSession.StartAsUser(sid, ClientConfig.ExePath, "--usb-watch");
            var c = UserSession.StartAsUser(sid, ClientConfig.ExePath, "--device");   // 2.6: the device-control helper
            Log.Write(a > 0 && b > 0 && c > 0 ? $"the hotkey, USB and device helpers were started again in session {sid}" : $"the helpers could not all be started again in session {sid}; they start at the next sign-in");
        }
        if (sessions.Count == 0) Log.Write("nobody is signed in; the helpers start at the next sign-in");
    }
}

/// <summary>Starts a program in a signed-in person's session, as that person (WTSQueryUserToken + CreateProcessAsUser; SYSTEM only).</summary>
internal static class UserSession
{
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool DuplicateTokenEx(IntPtr existingToken, uint desiredAccess, IntPtr tokenAttributes, int impersonationLevel, int tokenType, out IntPtr newToken);

    [DllImport("userenv.dll", SetLastError = true)]
    static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessAsUserW(IntPtr token, string? applicationName, string? commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint creationFlags, IntPtr environment, string? currentDirectory, ref StartupInfo startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int Cb;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved2Ptr;
        public IntPtr StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public int ProcessId;
        public int ThreadId;
    }

    const uint MaximumAllowed = 0x02000000;
    const int SecurityImpersonation = 2;
    const int TokenPrimary = 1;
    const uint CreateUnicodeEnvironment = 0x00000400;

    /// <summary>The new process id, or 0 when it could not be started. Never throws.</summary>
    public static int StartAsUser(int sessionId, string exe, string args)
    {
        var token = IntPtr.Zero;
        var primary = IntPtr.Zero;
        var env = IntPtr.Zero;
        var haveEnv = false;
        var pi = new ProcessInformation();
        try
        {
            if (!WTSQueryUserToken((uint)sessionId, out token) || token == IntPtr.Zero) return 0;
            if (!DuplicateTokenEx(token, MaximumAllowed, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out primary) || primary == IntPtr.Zero) return 0;
            haveEnv = CreateEnvironmentBlock(out env, primary, false);
            var commandLine = $"\"{exe}\" {args}".TrimEnd();
            var startup = new StartupInfo { Cb = Marshal.SizeOf<StartupInfo>(), Desktop = @"winsta0\default" };
            var ok = CreateProcessAsUserW(primary, exe, commandLine, IntPtr.Zero, IntPtr.Zero, false, CreateUnicodeEnvironment,
                haveEnv ? env : IntPtr.Zero, Path.GetDirectoryName(exe), ref startup, out pi);
            if (!ok) { Log.Write($"could not start {Path.GetFileName(exe)} {args} in session {sessionId}: Win32 error {Marshal.GetLastWin32Error()}"); return 0; }
            return pi.ProcessId;
        }
        catch (Exception e)
        {
            Log.Write($"could not start {Path.GetFileName(exe)} {args} in session {sessionId}: {e.Message}");
            return 0;
        }
        finally
        {
            if (pi.Thread != IntPtr.Zero) CloseHandle(pi.Thread);
            if (pi.Process != IntPtr.Zero) CloseHandle(pi.Process);
            if (haveEnv && env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            if (primary != IntPtr.Zero) CloseHandle(primary);
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }
}
