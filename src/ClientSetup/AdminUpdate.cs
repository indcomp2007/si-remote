using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SIRemote;

/// <summary>A verified AdminSetup installer that is newer than this program, ready to be started with <c>--update</c>.</summary>
internal sealed record AdminReady(string Version, string Path, string Sha256);

/// <summary>
/// 2.7: SI Remote Admin updates itself. At start and every 6 hours the admin window asks the SI Remote service
/// (<c>GET /api/a/release/check</c>, with this PC's admin device token and the running version) whether a newer AdminSetup is current.
/// The file is fetched in the background (<c>GET /api/a/release/admin/&lt;v&gt;</c>, resumed with Range after a break) into
/// <c>%LocalAppData%\SIRemote\update\AdminSetup-&lt;v&gt;.exe.part</c>, checked against the SHA-256 the service gave, renamed to <c>.exe</c> and
/// remembered in <c>admin-ready.json</c>. The window then offers "Restart now"; "Later" leaves it for the next start, when
/// <see cref="InstallPendingAtStart"/> starts it before any window opens. The installer (<see cref="AdminInstaller.RunUpdate"/>) waits for this
/// process to end, copies itself over the installed copy and starts it. Everything is in this Windows user's own folders (no administrator
/// permission is ever needed); logged to admin.log.
/// </summary>
internal static class AdminUpdater
{
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", AppFlavor.UpdateFolder);
    static string MarkerPath => Path.Combine(Dir, "admin-ready.json");
    /// <summary>How often a window that stays open asks again.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(6);
    static readonly Regex FileRe = new(@"^" + AppFlavor.SetupName + @"-(\d+(?:\.\d+)*)\.exe(\.part)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly HttpClient Http = CreateClient();
    static readonly SemaphoreSlim Gate = new(1, 1);

    static HttpClient CreateClient()
    {
        var c = new HttpClient { BaseAddress = new Uri(Secrets.ProvisionBase), Timeout = TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"SIRemote-Windows/{AppInfo.Version}");
        return c;
    }

    // ───────── in the admin window ─────────

    /// <summary>
    /// Asks the service and, when it offers a newer version, downloads and verifies it. Returns the ready installer (also one downloaded
    /// earlier that is still the version offered), or null when there is nothing newer or something went wrong (logged; the next check tries
    /// again). Never throws. One at a time.
    /// </summary>
    public static async Task<AdminReady?> CheckAndFetchAsync(AdminLogin login, CancellationToken ct)
    {
        if (!await Gate.WaitAsync(0, ct)) return null;
        try
        {
            UpdateOffer? offer;
            using (var req = new HttpRequestMessage(HttpMethod.Get, $"/api/a/release/check?v={Uri.EscapeDataString(AppInfo.Version)}"))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
                req.Headers.TryAddWithoutValidation("X-App-Version", AppInfo.Version);
                using var r = await Http.SendAsync(req, ct);
                if (!r.IsSuccessStatusCode) { Log.Write($"update check: the service answered {(int)r.StatusCode}"); return null; }
                using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
                offer = UpdateOffer.FromObject(doc.RootElement);
            }
            if (offer is null || !UpdateOffer.Newer(offer.Version, AppInfo.Version)) return null;
            if (Pending() is { } have && have.Version == offer.Version && string.Equals(have.Sha256, offer.Sha256, StringComparison.OrdinalIgnoreCase)) return have;
            Log.Write($"the SI Remote service offers SI Remote Admin {offer.Version} ({offer.Size / 1048576} MB); this is {AppInfo.Version}");
            return await DownloadAsync(offer, login, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
        catch (Exception e)
        {
            Log.Write($"update check failed: {Redact.Text(e.Message)}");
            return null;
        }
        finally { Gate.Release(); }
    }

    static async Task<AdminReady?> DownloadAsync(UpdateOffer offer, AdminLogin login, CancellationToken ct)
    {
        Directory.CreateDirectory(Dir);
        var final = Path.Combine(Dir, $"{AppFlavor.SetupName}-{offer.Version}.exe");
        var part = final + ".part";
        if (File.Exists(final) && string.Equals(Hash(final), offer.Sha256, StringComparison.OrdinalIgnoreCase)) return Remember(offer, final);
        try { File.Delete(final); } catch { }
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have > offer.Size) { File.Delete(part); have = 0; }
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/a/release/{AppFlavor.ReleaseKind}/{offer.Version}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
        using var r = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if ((int)r.StatusCode == 416) { File.Delete(part); throw new InvalidOperationException("the service refused to resume the download; it starts over at the next check"); }
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"the download was refused ({(int)r.StatusCode})");
        if (r.Headers.TryGetValues("X-Sha256", out var fps) && fps.FirstOrDefault() is { } fp && !string.Equals(fp, offer.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(part); } catch { }
            throw new InvalidOperationException("the file on the service changed; it is fetched again at the next check");
        }
        var resumed = (int)r.StatusCode == 206 && have > 0;
        if (!resumed && have > 0) { File.Delete(part); have = 0; }
        Log.Write(resumed ? $"resuming the download of SI Remote Admin {offer.Version} at {have / 1048576} MB" : $"downloading SI Remote Admin {offer.Version}");
        await using (var fs = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        await using (var body = await r.Content.ReadAsStreamAsync(ct))
        {
            var buf = new byte[1 << 16];
            int n;
            while ((n = await body.ReadAsync(buf, ct)) > 0) await fs.WriteAsync(buf.AsMemory(0, n), ct);
        }
        var len = new FileInfo(part).Length;
        if (len != offer.Size) throw new InvalidOperationException($"the file is {len} bytes, the service said {offer.Size}; it is resumed at the next check");
        if (!string.Equals(Hash(part), offer.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(part); } catch { }
            throw new InvalidOperationException("the downloaded file does not match its fingerprint; it is fetched again");
        }
        File.Move(part, final, true);
        Log.Write($"{AppFlavor.Name} {offer.Version} downloaded and verified");
        return Remember(offer, final);
    }

    static AdminReady Remember(UpdateOffer offer, string path)
    {
        var ready = new AdminReady(offer.Version, path, offer.Sha256.ToLowerInvariant());
        File.WriteAllText(MarkerPath, JsonSerializer.Serialize(new Dictionary<string, string> { ["version"] = ready.Version, ["path"] = ready.Path, ["sha256"] = ready.Sha256 }));
        return ready;
    }

    /// <summary>The installer downloaded earlier, when it is still there, still matches its fingerprint and is newer than this program; else null. Never throws.</summary>
    public static AdminReady? Pending()
    {
        try
        {
            if (!File.Exists(MarkerPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(MarkerPath));
            var root = doc.RootElement;
            var version = Jx.Str(root, "version");
            var path = Jx.Str(root, "path");
            var sha = Jx.Str(root, "sha256").ToLowerInvariant();
            if (!UpdateOffer.Newer(version, AppInfo.Version) || sha.Length != 64) return null;
            // only a file of our own folder, named for that version
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(Dir), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFileName(path), $"{AppFlavor.SetupName}-{version}.exe", StringComparison.OrdinalIgnoreCase)) return null;
            if (!File.Exists(path) || Hash(path) != sha) return null;
            return new AdminReady(version, path, sha);
        }
        catch { return null; }
    }

    /// <summary>
    /// Starts the downloaded installer as <c>AdminSetup-&lt;v&gt;.exe --update --parent &lt;this process&gt; [args]</c>; the caller then closes
    /// SI Remote Admin. <paramref name="passOn"/> goes to the updated copy when it starts (such as <c>--server &lt;id&gt;</c>). False when it did not start.
    /// </summary>
    public static bool StartInstaller(AdminReady ready, IEnumerable<string> passOn)
    {
        try
        {
            if (!File.Exists(ready.Path) || Hash(ready.Path) != ready.Sha256)
            {
                Log.Write($"the downloaded SI Remote Admin {ready.Version} no longer matches its fingerprint; it is fetched again");
                Forget();
                return false;
            }
            var psi = new ProcessStartInfo(ready.Path) { UseShellExecute = false, WorkingDirectory = Dir };
            psi.ArgumentList.Add("--update");
            psi.ArgumentList.Add("--parent");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            foreach (var a in passOn) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return false;
            Log.Write($"{AppFlavor.Name} {ready.Version} is being installed (pid {p.Id}); this window closes");
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"the update to SI Remote Admin {ready.Version} could not be started: {Redact.Text(e.Message)}");
            return false;
        }
    }

    /// <summary>
    /// At program start, before any window: an update the admin left for "Later" is installed now. Only the installed copy does this (the
    /// downloaded AdminSetup.exe installs itself anyway). True when the installer was started and this process should end.
    /// </summary>
    public static bool InstallPendingAtStart(string[] args)
    {
        if (!AdminInstaller.IsInstalledCopy()) return false;
        var ready = Pending();
        if (ready is null) { CleanUp(); return false; }
        Log.Write($"{AppFlavor.Name} {ready.Version} was downloaded earlier; it is installed before the window opens");
        return StartInstaller(ready, args);
    }

    /// <summary>Installers of this version or older, half-finished downloads of them, and a marker that names no newer version, are removed. Never throws.</summary>
    public static void CleanUp()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir, AppFlavor.SetupName + "-*.exe*"))
            {
                var m = FileRe.Match(Path.GetFileName(f));
                if (!m.Success || UpdateOffer.Newer(m.Groups[1].Value, AppInfo.Version)) continue;
                try { File.Delete(f); } catch { /* still closing; next time */ }
            }
            if (File.Exists(MarkerPath) && Pending() is null) Forget();
        }
        catch (Exception e) { Log.Write($"update folder: {e.GetType().Name}"); }
    }

    /// <summary>Forgets the downloaded update (the marker only; <see cref="CleanUp"/> removes old files).</summary>
    public static void Forget()
    {
        try { File.Delete(MarkerPath); } catch { }
    }

    static string Hash(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }
}
