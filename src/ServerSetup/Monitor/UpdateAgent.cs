using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SIRemote.Monitor;

/// <summary>2.4: what the SI Remote service offers in a heartbeat answer under <c>update.server</c>: the version, the size of its ServerSetup.exe and its SHA-256.</summary>
internal sealed record ServerUpdateOffer(string Version, long Size, string Sha256)
{
    static readonly Regex VersionRe = new(@"^\d{1,3}\.\d{1,4}(\.\d{1,5})?$", RegexOptions.Compiled);
    static readonly Regex ShaRe = new("^[0-9a-f]{64}$", RegexOptions.Compiled);
    public const string DefaultWindow = "02:00-05:00";
    static readonly Regex WindowRe = new(@"^([01]\d|2[0-3]):([0-5]\d)-([01]\d|2[0-3]):([0-5]\d)$", RegexOptions.Compiled);

    /// <summary>The offer under root.update.server, or null when there is none or it is not in the agreed form.</summary>
    public static ServerUpdateOffer? Parse(JsonElement root)
    {
        try
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("update", out var u) || u.ValueKind != JsonValueKind.Object) return null;
            if (!u.TryGetProperty("server", out var o) || o.ValueKind != JsonValueKind.Object) return null;
            var version = Text(o, "version");
            var sha = Text(o, "sha256").ToLowerInvariant();
            long size = o.TryGetProperty("size", out var sv) && sv.ValueKind == JsonValueKind.Number && sv.TryGetInt64(out var n) ? n : 0;
            if (!VersionRe.IsMatch(version) || !ShaRe.IsMatch(sha) || size <= 0 || size > 200L * 1024 * 1024) return null;
            return new ServerUpdateOffer(version, size, sha);
        }
        catch { return null; }
    }

    /// <summary>root.update.window ("HH:MM-HH:MM"), or null when absent or not valid.</summary>
    public static string? WindowOf(JsonElement root)
    {
        try
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("update", out var u) || u.ValueKind != JsonValueKind.Object) return null;
            var w = Text(u, "window");
            return WindowRe.IsMatch(w) ? w : null;
        }
        catch { return null; }
    }

    /// <summary>2.7: root.update.installNow — a super-admin pressed "Update now" for this server (sent once).</summary>
    public static bool InstallNowOf(JsonElement root)
    {
        try
        {
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("update", out var u) && u.ValueKind == JsonValueKind.Object
                && u.TryGetProperty("installNow", out var v) && v.ValueKind == JsonValueKind.True;
        }
        catch { return false; }
    }

    static string Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    /// <summary>True when <paramref name="a"/> is a higher version than <paramref name="b"/>.</summary>
    public static bool Newer(string a, string b)
    {
        var x = a.Split('.').Select(p => int.TryParse(p, out var k) ? k : 0).ToArray();
        var y = b.Split('.').Select(p => int.TryParse(p, out var k) ? k : 0).ToArray();
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
            if (p != q) return p > q;
        }
        return false;
    }

    /// <summary>The window as minutes of the day (start, end); the default when the text is not valid.</summary>
    public static (int Start, int End) WindowMinutes(string? window)
    {
        var m = WindowRe.Match(window ?? "");
        if (!m.Success) m = WindowRe.Match(DefaultWindow);
        return (int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value) * 60 + int.Parse(m.Groups[4].Value));
    }

    /// <summary>True when the local time <paramref name="now"/> lies inside the window (a window may pass midnight).</summary>
    public static bool InWindow(string? window, DateTime now)
    {
        var (s, e) = WindowMinutes(window);
        var t = now.Hour * 60 + now.Minute;
        return s <= e ? t >= s && t < e : t >= s || t < e;
    }

    /// <summary>The next moment (local time) the window starts, at or after <paramref name="now"/>.</summary>
    public static DateTime NextWindowStart(string? window, DateTime now)
    {
        var (s, _) = WindowMinutes(window);
        var today = now.Date.AddMinutes(s);
        return InWindow(window, now) ? now : today > now ? today : today.AddDays(1);
    }
}

/// <summary>What the monitor remembers about a downloaded update, in <c>&lt;DataDir&gt;\update\state.json</c>.</summary>
internal sealed class UpdateState
{
    public string Version { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>ISO 8601, local time with offset.</summary>
    public string DownloadedAt { get; set; } = "";
    public int Attempts { get; set; }
    public string LastAttemptAt { get; set; } = "";
    public string Window { get; set; } = ServerUpdateOffer.DefaultWindow;
    /// <summary>2.7: "Update now" was asked for: install outside the window, at <see cref="InstallNowAt"/> (ISO 8601, local time with offset).</summary>
    public bool InstallNow { get; set; }
    public string InstallNowAt { get; set; } = "";
    /// <summary>2.7: the window start (ISO) the administrators were already told about, so they are told once.</summary>
    public string WarnedFor { get; set; } = "";
}

/// <summary>
/// 2.4: the usage monitor updates this server by itself. When a heartbeat answer offers a newer ServerSetup, the file is fetched from the
/// SI Remote service (agent-authenticated, resumed with Range after a break) into <c>&lt;DataDir&gt;\update\ServerSetup-&lt;version&gt;.exe</c>, checked
/// against the SHA-256 the service gave, and started as <c>ServerSetup-&lt;version&gt;.exe --update-silent</c> inside the update window (server local
/// time) when nobody is signed in — or, when people are signed in every night, on the fourth night anyway. The installer (<see cref="RunSilent"/>)
/// replaces SIRemoteServer.exe, restarts the monitor and refreshes the link service. After three failed attempts it stops and the admins are told.
/// Shown on the Details tab through <see cref="LiveInfo"/>. Everything is logged to monitor.log.
/// 2.7: the heartbeat reports the state (<see cref="Report"/>); Windows administrators signed in are told 10 minutes before the window
/// (<see cref="WarnAdmins"/>); "Update now" from the console (update.installNow in a heartbeat answer) installs outside the window within a
/// minute or two, after a 5-minute notice to everyone signed in.
/// </summary>
internal sealed class UpdateAgent : IApiModule, IBackground
{
    public static string Dir => Path.Combine(ServerConfig.DataDir, "update");
    static string StatePath => Path.Combine(Dir, "state.json");
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    static readonly object FileGate = new();
    const int MaxAttempts = 3;
    static readonly TimeSpan ForceAfter = TimeSpan.FromDays(3);
    /// <summary>2.7: administrators signed in are told this long before the window opens.</summary>
    static readonly TimeSpan WarnBefore = TimeSpan.FromMinutes(10);
    /// <summary>2.7: "Update now" with people signed in: they are told, and the update starts this much later.</summary>
    static readonly TimeSpan NowNotice = TimeSpan.FromMinutes(5);
    const string NoticeTitle = "SI Remote";
    const int NoticeSeconds = 60;
    // 2.7: what Report() says between the moments the state file can tell (shared with the heartbeat, which has no instance at hand)
    static volatile string? downloadingVersion, installingVersion;

    readonly MonitorContext ctx;
    readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(30) };
    Task? downloading;
    int downloadFailures;
    DateTime nextDownloadUtc = DateTime.MinValue;
    bool waitingLogged, withdrawnLogged;
    bool installNowPending;   // 2.7: "Update now" arrived before the file was here: it applies as soon as it is

    public UpdateAgent(MonitorContext ctx)
    {
        this.ctx = ctx;
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"SIRemote-Monitor/{AppInfo.Version}");
    }

    /// <summary>No dashboard routes of its own.</summary>
    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        reply = null!;
        return false;
    }

    public void Start(CancellationToken stop)
    {
        try { Arrived(); } catch (Exception e) { Log.Write($"update state: {e.Message}"); }
        _ = Task.Run(() => Loop(stop));
    }

    /// <summary>At monitor start: the state left by an update that ran (or did not) in the night.</summary>
    static void Arrived()
    {
        var st = LoadState();
        if (st is null) return;
        if (st.Version == AppInfo.Version || !ServerUpdateOffer.Newer(st.Version, AppInfo.Version))
        {
            Log.Write(st.Version == AppInfo.Version ? $"updated to {AppInfo.Version}" : $"the downloaded update {st.Version} is not newer than this version {AppInfo.Version}; it is removed");
            Forget(st);
            return;
        }
        if (st.Attempts > 0) Log.Write($"the update to {st.Version} did not complete (attempt {st.Attempts} of {MaxAttempts}); this monitor still runs {AppInfo.Version}");
    }

    async Task Loop(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(60), stop); } catch (OperationCanceledException) { break; }
            try { Tick(stop); }
            catch (Exception e) { Log.Write($"update check failed: {SafeText.Clean(e.Message)}"); }
        }
    }

    void Tick(CancellationToken stop)
    {
        var agent = ctx.Agent;
        if (agent.LastReport == default) return;   // nothing heard from the service since the monitor started
        var offer = agent.Update;
        var window = agent.UpdateWindow;
        var st = LoadState();
        if (agent.TakeInstallNow()) installNowPending = true;   // 2.7: "Update now"

        if (offer is null || !ServerUpdateOffer.Newer(offer.Version, AppInfo.Version))
        {
            installNowPending = false;   // 2.7: nothing to install now
            if (st is not null && !withdrawnLogged)
            {
                Log.Write($"the SI Remote service no longer offers version {st.Version}; the downloaded file is removed");
                withdrawnLogged = true;
                Forget(st);
            }
            return;
        }
        withdrawnLogged = false;

        // a different version than the one here: the old file goes, the new one is fetched
        if (st is not null && (st.Version != offer.Version || !string.Equals(st.Sha256, offer.Sha256, StringComparison.OrdinalIgnoreCase)))
        {
            Log.Write($"the service now offers {offer.Version} instead of {st.Version}");
            Forget(st);
            st = null;
        }
        if (st is null)
        {
            if (downloading is null && (DateTime.UtcNow >= nextDownloadUtc || installNowPending)) downloading = Task.Run(() => DownloadAsync(offer, window, stop), stop);
            return;
        }
        if (st.Window != window) { st.Window = window; SaveState(st); }
        var now = DateTime.Now;

        // 2.7: "Update now": outside the window, a fresh set of attempts; people signed in get 5 minutes' notice first
        if (installNowPending)
        {
            installNowPending = false;
            st.InstallNow = true;
            st.Attempts = 0;
            st.LastAttemptAt = "";
            var busy = SignedInSessions();
            var at = busy.Count == 0 ? now : now + NowNotice;
            st.InstallNowAt = new DateTimeOffset(at).ToString("o");
            SaveState(st);
            if (busy.Count > 0)
            {
                var text = $"The SI Remote service on this server will update in 5 minutes (at {at:HH:mm}); sessions are not interrupted.";
                var told = busy.Count(id => SessionTools.ShowMessage(id, NoticeTitle, text, NoticeSeconds));
                Log.Write($"update to {st.Version} asked for now: {told} of {busy.Count} signed-in session(s) told; it starts at {at:HH:mm}");
            }
            else Log.Write($"update to {st.Version} asked for now: nobody is signed in, it starts within a minute");
        }
        if (st.InstallNow)
        {
            var due = DateTimeOffset.TryParse(st.InstallNowAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dueAt) ? dueAt.LocalDateTime : now;
            if (now < due) return;
            st.InstallNow = false;
            st.InstallNowAt = "";
            Install(st, false, true);
            return;
        }

        if (st.Attempts >= MaxAttempts) return;   // given up on this version (the admins were told); a newer offer starts again

        if (!ServerUpdateOffer.InWindow(window, now)) { waitingLogged = false; WarnAdmins(st, window, now); return; }
        var downloadedAt = DateTimeOffset.TryParse(st.DownloadedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d.LocalDateTime : now;
        var overdue = now - downloadedAt >= ForceAfter;
        if (!overdue && !NobodySignedIn())
        {
            if (!waitingLogged) Log.Write($"update to {st.Version}: people are signed in; waiting (it is installed on the fourth night at the latest)");
            waitingLogged = true;
            return;
        }
        if (DateTimeOffset.TryParse(st.LastAttemptAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var last) && now - last.LocalDateTime < TimeSpan.FromHours(6)) return;   // one attempt per night
        Install(st, overdue, false);
    }

    /// <summary>
    /// 2.7: ten minutes before the window opens, the Windows administrators signed in on this server are told once (a message box that closes
    /// by itself after 60 seconds). When the update will start then whoever is signed in (the fourth night), it says so; otherwise it says it
    /// waits until nobody is signed in. Nobody else is told, and nothing is shown when no administrator is signed in.
    /// </summary>
    void WarnAdmins(UpdateState st, string window, DateTime now)
    {
        var start = ServerUpdateOffer.NextWindowStart(window, now);
        var left = start - now;
        if (left <= TimeSpan.Zero || left > WarnBefore) return;
        var key = new DateTimeOffset(start).ToString("o");
        if (st.WarnedFor == key) return;
        st.WarnedFor = key;
        SaveState(st);
        var downloadedAt = DateTimeOffset.TryParse(st.DownloadedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d.LocalDateTime : now;
        var certain = start - downloadedAt >= ForceAfter || NobodySignedIn();
        var text = certain
            ? $"The SI Remote service on this server will update at {start:HH:mm}; sessions are not interrupted."
            : $"The SI Remote service on this server will update at {start:HH:mm} once nobody is signed in; sessions are not interrupted.";
        var admins = AdminSessions();
        if (admins.Count == 0) return;
        var told = admins.Count(id => SessionTools.ShowMessage(id, NoticeTitle, text, NoticeSeconds));
        Log.Write($"update to {st.Version} at {start:HH:mm}: {told} administrator session(s) told");
    }

    /// <summary>2.7: the sessions of people signed in now (Active or Connected) per the latest sample.</summary>
    List<int> SignedInSessions()
    {
        var s = ctx.Latest();
        if (s is null) return new List<int>();
        return s.Users.Where(u => !string.Equals(u.State, "Disconnected", StringComparison.OrdinalIgnoreCase) && u.SessionId > 0)
            .Select(u => u.SessionId).Distinct().ToList();
    }

    /// <summary>2.7: the Active sessions of members of this server's Administrators group.</summary>
    List<int> AdminSessions()
    {
        var s = ctx.Latest();
        if (s is null) return new List<int>();
        var ids = new List<int>();
        var active = s.Users.Where(u => u.SessionId > 0 && string.Equals(u.State, "Active", StringComparison.OrdinalIgnoreCase))
            .Select(u => (Domain: string.IsNullOrEmpty(u.Domain) ? Environment.MachineName : u.Domain, u.User, u.SessionId)).ToList();
        if (active.Count == 0) return ids;
        try { Identity.WarmAdmins(active.Select(a => (a.Domain, a.User)), 20, TimeSpan.FromSeconds(3)); } catch { }
        foreach (var a in active)
        {
            try { if (Identity.AdminPeek(a.Domain, a.User) == true) ids.Add(a.SessionId); } catch { }   // only a known administrator (an unknown answer tells nobody)
        }
        return ids.Distinct().ToList();
    }

    /// <summary>True when every session on this server is disconnected or there is none (the live sample is at most 30 seconds old).</summary>
    bool NobodySignedIn()
    {
        var s = ctx.Latest();
        if (s is null) return false;
        if (DateTime.Now - s.Time > TimeSpan.FromMinutes(5)) return false;   // a stale sample is no proof
        return s.Users.All(u => string.Equals(u.State, "Disconnected", StringComparison.OrdinalIgnoreCase));
    }

    void Install(UpdateState st, bool forced, bool asked)
    {
        try
        {
            if (!File.Exists(st.Path) || !string.Equals(Hash(st.Path), st.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                Log.Write($"the downloaded installer for {st.Version} no longer matches its fingerprint; it is fetched again");
                Forget(st);
                return;
            }
            st.Attempts++;
            st.LastAttemptAt = DateTimeOffset.Now.ToString("o");
            SaveState(st);
            installingVersion = st.Version;
            var p = Process.Start(new ProcessStartInfo(st.Path, "--update-silent") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Dir })
                ?? throw new InvalidOperationException("the installer did not start");
            Log.Write($"update to {st.Version} started (pid {p.Id}, attempt {st.Attempts}{(forced ? ", people were still signed in after 3 days" : asked ? ", asked for from the console" : "")}); the monitor is stopped and started again by it");
            p.Dispose();
        }
        catch (Exception e)
        {
            installingVersion = null;
            Log.Write($"update to {st.Version} could not be started: {SafeText.Clean(e.Message)}");
            if (st.Attempts >= MaxAttempts)
                ctx.Alerts.Raise("update-failed", $"The update to SI Remote {st.Version} could not be installed on this server after {MaxAttempts} attempts. Run ServerSetup.exe on it by hand.", TimeSpan.FromDays(1));
        }
    }

    async Task DownloadAsync(ServerUpdateOffer offer, string window, CancellationToken stop)
    {
        var final = Path.Combine(Dir, $"ServerSetup-{offer.Version}.exe");
        var part = final + ".part";
        downloadingVersion = offer.Version;
        try
        {
            Directory.CreateDirectory(Dir);
            var secret = ServerConfig.LoadAgentSecret() ?? throw new InvalidOperationException("no agent secret");
            if (File.Exists(final) && string.Equals(Hash(final), offer.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                Log.Write($"the installer for {offer.Version} was already here and matches its fingerprint");
                Ready(offer, final, window);
                return;
            }
            try { File.Delete(final); } catch { }
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (have > offer.Size) { File.Delete(part); have = 0; }
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ctx.Config.ProvisionBase.TrimEnd('/')}/api/agent/release/server/{offer.Version}");
            request.Headers.Add("X-Agent-Server", ctx.Config.Subdomain);
            request.Headers.Add("X-Agent-Key", secret);
            if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
            using var r = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
            if ((int)r.StatusCode == 416) { File.Delete(part); throw new InvalidOperationException("the service refused to resume the download; starting over"); }
            if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"the service answered {(int)r.StatusCode}");
            if (r.Headers.TryGetValues("X-Sha256", out var fps) && fps.FirstOrDefault() is { } fp && !string.Equals(fp, offer.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(part); } catch { }
                throw new InvalidOperationException("the file on the service changed; it is fetched again after the next report");
            }
            var resumed = (int)r.StatusCode == 206 && have > 0;
            if (!resumed && have > 0) { File.Delete(part); have = 0; }
            Log.Write(resumed ? $"resuming the download of version {offer.Version} at {have / 1048576} MB" : $"downloading version {offer.Version} ({offer.Size / 1048576} MB)");
            await using (var fs = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            await using (var body = await r.Content.ReadAsStreamAsync(stop))
            {
                var buf = new byte[1 << 16];
                int n;
                while ((n = await body.ReadAsync(buf, stop)) > 0) await fs.WriteAsync(buf.AsMemory(0, n), stop);
            }
            var len = new FileInfo(part).Length;
            if (len != offer.Size) throw new InvalidOperationException($"the file is {len} bytes, the service said {offer.Size}; it is resumed later");
            if (!string.Equals(Hash(part), offer.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(part); } catch { }
                throw new InvalidOperationException("the downloaded file does not match its fingerprint; it is fetched again");
            }
            File.Move(part, final, true);
            Ready(offer, final, window);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            downloadFailures++;
            var minutes = Math.Min(240, 30 * downloadFailures);
            nextDownloadUtc = DateTime.UtcNow + TimeSpan.FromMinutes(minutes);
            Log.Write($"download of version {offer.Version} failed: {SafeText.Clean(e.Message)} (next try in {minutes} minutes)");
        }
        finally { downloading = null; downloadingVersion = null; }
    }

    void Ready(ServerUpdateOffer offer, string path, string window)
    {
        downloadFailures = 0;
        SaveState(new UpdateState { Version = offer.Version, Size = offer.Size, Sha256 = offer.Sha256, Path = path, DownloadedAt = DateTimeOffset.Now.ToString("o"), Window = window });
        var at = ServerUpdateOffer.NextWindowStart(window, DateTime.Now);
        Log.Write($"version {offer.Version} downloaded and verified; it is installed from {at:d MMM HH:mm} when nobody is signed in");
    }

    // ───────── state ─────────

    static UpdateState? LoadState()
    {
        try
        {
            lock (FileGate)
            {
                if (!File.Exists(StatePath)) return null;
                var st = JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(StatePath), Json);
                return st is null || st.Version.Length == 0 ? null : st;
            }
        }
        catch (Exception e) { Log.Write($"update state could not be read: {e.Message}"); return null; }
    }

    static void SaveState(UpdateState st)
    {
        lock (FileGate)
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(st, Json));
        }
    }

    static void Forget(UpdateState st)
    {
        lock (FileGate)
        {
            try { if (st.Path.Length > 0) File.Delete(st.Path); } catch { }
            try { if (st.Path.Length > 0) File.Delete(st.Path + ".part"); } catch { }
            try { File.Delete(StatePath); } catch { }
        }
    }

    static string Hash(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    /// <summary>
    /// 2.7: what this server tells the service in its heartbeat (upd): { state, version } — "downloading", "waiting" (downloaded; the window or
    /// people signed in), "updating" (the installer was started), "failed" (gave up after 3 attempts) — or null when nothing newer is pending.
    /// </summary>
    public static Dictionary<string, string>? Report()
    {
        try
        {
            if (installingVersion is { } iv && ServerUpdateOffer.Newer(iv, AppInfo.Version)) return Upd("updating", iv);
            var st = LoadState();
            if (st is not null && ServerUpdateOffer.Newer(st.Version, AppInfo.Version))
                return Upd(st.Attempts >= MaxAttempts && !st.InstallNow ? "failed" : "waiting", st.Version);
            if (downloadingVersion is { } dv && ServerUpdateOffer.Newer(dv, AppInfo.Version)) return Upd("downloading", dv);
            return null;
        }
        catch { return null; }
    }

    static Dictionary<string, string> Upd(string state, string version) => new() { ["state"] = state, ["version"] = version };

    /// <summary>The "update" part of /api/live: { pending: version, at: ISO 8601|null, window } while an update is downloaded and not yet installed; null otherwise.</summary>
    public static JsonNode? LiveInfo()
    {
        var st = LoadState();
        if (st is null || !ServerUpdateOffer.Newer(st.Version, AppInfo.Version)) return null;
        DateTime? at = st.Attempts >= MaxAttempts ? null : ServerUpdateOffer.NextWindowStart(st.Window, DateTime.Now);
        if (st.InstallNow && DateTimeOffset.TryParse(st.InstallNowAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var nowAt)) at = nowAt.LocalDateTime;   // 2.7: "Update now"
        return new JsonObject
        {
            ["pending"] = st.Version,
            ["at"] = at is { } t ? new DateTimeOffset(t).ToString("o") : null,
            ["window"] = st.Window,
            ["attempts"] = st.Attempts,
        };
    }

    // ───────── in the installer started by the monitor (ServerSetup-<version>.exe --update-silent) ─────────

    /// <summary>
    /// <c>--update-silent</c>: installs this program over the one on this server with no window (started by the usage monitor as SYSTEM
    /// inside the update window). Returns the exit code: 0 done, 1 failed, 2 not allowed. Everything goes to monitor.log.
    /// </summary>
    public static int RunSilent()
    {
        try { Log.FilePath = Path.Combine(ServerConfig.DataDir, "monitor.log"); } catch { }
        Log.Write($"silent update to {AppInfo.Version} started from {Path.GetFileName(Environment.ProcessPath ?? "")}");
        if (!Env.IsAdmin()) { Log.Write("silent update: no administrator permission; nothing was changed"); return 2; }
        var cfg = ServerConfig.Load();
        if (cfg is null) { Log.Write("silent update: the server settings are missing; nothing was changed"); return 1; }
        var installed = ServerConfig.InstalledVersion();
        if (installed is not null && installed != AppInfo.Version && !ServerUpdateOffer.Newer(AppInfo.Version, installed))
        {
            Log.Write($"silent update: this server already runs {installed}, which is newer than {AppInfo.Version}; nothing was changed");
            return 0;
        }
        try
        {
            MonitorInstaller.UpdateAsync(cfg).GetAwaiter().GetResult();
            try { Log.Write("link service: " + LinkInstaller.EnsureAsync(cfg).GetAwaiter().GetResult()); }
            catch (Exception e) { Log.Write($"silent update: the link service could not be refreshed: {SafeText.Clean(e.Message)} (the monitor is updated; run ServerSetup by hand if the link stays down)"); }
            Log.Write($"silent update to {AppInfo.Version} complete");
            return 0;
        }
        catch (Exception e)
        {
            Log.Write($"silent update to {AppInfo.Version} failed: {SafeText.Clean(e.Message)}");
            try
            {
                using var s = Svc.Find(MonitorInstaller.ServiceName);
                if (s is not null && s.Status != System.ServiceProcess.ServiceControllerStatus.Running && s.Status != System.ServiceProcess.ServiceControllerStatus.StartPending) s.Start();
            }
            catch (Exception e2) { Log.Write($"silent update: the usage monitor could not be started again: {e2.Message}"); }
            return 1;
        }
    }
}
