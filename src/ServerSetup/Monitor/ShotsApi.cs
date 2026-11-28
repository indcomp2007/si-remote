using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace SIRemote.Monitor;

/// <summary>
/// 2.6 (DEVICE): where the screenshots the PCs send are kept on this server, under <c>&lt;DataDir&gt;\shots\&lt;pcId&gt;\yyyy-MM-dd\HHmmss-xxx.jpg</c>.
/// A direct PC sends its screenshot in-band to the Link service (the SIRS1 branch of <see cref="DirectListener"/>), which calls <see cref="Save"/>;
/// a tunnel PC uploads it to the SI Remote service, and <see cref="ShotsApi"/> pulls the batch at the heartbeat and calls <see cref="Save"/> too.
/// Kept 30 days. Nothing is sent anywhere else: the admin reads them through the relay (<see cref="ShotsApi"/>), never from the internet.
/// </summary>
internal static class ShotStore
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);
    const int MaxList = 200;        // thumbnails returned for one day
    const int ThumbWidth = 240;     // pixels

    public static string Dir => Path.Combine(ServerConfig.DataDir, "shots");

    static string SafeId(string id)
    {
        var chars = (id ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_').Take(64).ToArray();
        var s = new string(chars);
        return s.Length == 0 ? "unknown" : s;
    }

    /// <summary>A date folder name (yyyy-MM-dd) for a moment in UTC.</summary>
    static string DayFolder(DateTime utc) => utc.ToString("yyyy-MM-dd");

    /// <summary>Turns the "yyyymmdd" or "yyyy-MM-dd" the page sends into the folder name, or "" when it is not a date.</summary>
    static string NormDay(string? date)
    {
        var d = new string((date ?? "").Where(char.IsAsciiDigit).ToArray());
        if (d.Length != 8) return "";
        return d.Substring(0, 4) + "-" + d.Substring(4, 2) + "-" + d.Substring(6, 2);
    }

    /// <summary>Stores one screenshot (JPEG bytes) for a PC. Best effort; never throws.</summary>
    public static void Save(string pcId, byte[] jpeg, DateTime atUtc)
    {
        try
        {
            if (jpeg.Length == 0 || jpeg.Length > 3 * 1024 * 1024) return;   // the same limit as the listener's SIRS1 branch
            var dir = Path.Combine(Dir, SafeId(pcId), DayFolder(atUtc));
            Directory.CreateDirectory(dir);
            var name = atUtc.ToString("HHmmss") + "-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(2)).ToLowerInvariant() + ".jpg";
            var tmp = Path.Combine(dir, name + ".tmp");
            File.WriteAllBytes(tmp, jpeg);
            File.Move(tmp, Path.Combine(dir, name), true);
        }
        catch (Exception e) { Log.Write($"screenshot not stored ({e.GetType().Name})"); }
    }

    /// <summary>The screenshots of one day across every PC, newest first, each with a small base64 JPEG thumbnail.</summary>
    public static List<Dictionary<string, object?>> ListDay(string? date)
    {
        var day = NormDay(date);
        var outList = new List<Dictionary<string, object?>>();
        if (day.Length == 0 || !Directory.Exists(Dir)) return outList;
        var files = new List<(string Pc, string Name, string Path, DateTime At)>();
        foreach (var pcDir in Directory.EnumerateDirectories(Dir))
        {
            var dayDir = Path.Combine(pcDir, day);
            if (!Directory.Exists(dayDir)) continue;
            var pc = Path.GetFileName(pcDir);
            foreach (var f in Directory.EnumerateFiles(dayDir, "*.jpg"))
                files.Add((pc, Path.GetFileName(f), f, File.GetLastWriteTimeUtc(f)));
        }
        foreach (var f in files.OrderByDescending(x => x.At).Take(MaxList))
        {
            var thumb = Thumbnail(f.Path);
            outList.Add(new Dictionary<string, object?>
            {
                ["pc"] = f.Pc, ["name"] = f.Name, ["date"] = new string(day.Where(char.IsAsciiDigit).ToArray()),
                ["at"] = new DateTimeOffset(f.At, TimeSpan.Zero).ToUnixTimeMilliseconds(),
                ["thumb"] = thumb,
            });
        }
        return outList;
    }

    /// <summary>The full JPEG of one screenshot as base64, or "" when it is not there.</summary>
    public static string ReadFull(string? pc, string? date, string? name)
    {
        try
        {
            var day = NormDay(date);
            var safeName = new string((name ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '.').ToArray());
            if (day.Length == 0 || !safeName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) return "";
            var path = Path.Combine(Dir, SafeId(pc ?? ""), day, safeName);
            if (!File.Exists(path) || !Path.GetFullPath(path).StartsWith(Path.GetFullPath(Dir), StringComparison.OrdinalIgnoreCase)) return "";
            return Convert.ToBase64String(File.ReadAllBytes(path));
        }
        catch { return ""; }
    }

    /// <summary>A small JPEG thumbnail of a stored screenshot, as base64; "" when it could not be made.</summary>
    static string Thumbnail(string path)
    {
        try
        {
            using var src = new Bitmap(path);
            var w = ThumbWidth;
            var h = Math.Max(1, (int)Math.Round(src.Height * (w / (double)src.Width)));
            using var small = new Bitmap(w, h);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.DrawImage(src, 0, 0, w, h);
            }
            using var ms = new MemoryStream();
            var enc = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(Encoder.Quality, 60L);
            if (enc is not null) small.Save(ms, enc, ep); else small.Save(ms, ImageFormat.Jpeg);
            return Convert.ToBase64String(ms.ToArray());
        }
        catch { return ""; }
    }

    /// <summary>Removes day folders older than 30 days. Best effort.</summary>
    public static void Sweep()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            var cutoff = DateTime.UtcNow - Keep;
            foreach (var pcDir in Directory.EnumerateDirectories(Dir))
            {
                foreach (var dayDir in Directory.EnumerateDirectories(pcDir))
                {
                    if (DateTime.TryParseExact(Path.GetFileName(dayDir), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d) && d.AddDays(1) < cutoff)
                        try { Directory.Delete(dayDir, true); } catch { /* still in use */ }
                }
                try { if (!Directory.EnumerateFileSystemEntries(pcDir).Any()) Directory.Delete(pcDir); } catch { /* keep */ }
            }
        }
        catch (Exception e) { Log.Write($"screenshots cleanup: {e.GetType().Name}"); }
    }
}

/// <summary>
/// 2.6 (DEVICE): serves the screenshots to the admin through the relay (GET /api/shots, /api/shots.file), pulls the batch a tunnel PC
/// uploaded to the SI Remote service (POST /api/agent/shots) into the store, and clears away anything older than 30 days. Both roles may read.
/// </summary>
internal sealed class ShotsApi : IApiModule, IBackground
{
    readonly MonitorContext ctx;
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public ShotsApi(MonitorContext ctx) { this.ctx = ctx; }

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        if (method == "GET" && path == "/api/shots")
        {
            reply = MonitorContext.JsonReply(new Dictionary<string, object?> { ["shots"] = ShotStore.ListDay(query["date"]) });
            return true;
        }
        if (method == "GET" && path == "/api/shots.file")
        {
            reply = MonitorContext.JsonReply(new Dictionary<string, object?> { ["jpeg"] = ShotStore.ReadFull(query["pc"], query["date"], query["name"]) });
            return true;
        }
        reply = new MonitorReply(404, MonitorReply.TextType, "");
        return false;
    }

    public void Start(CancellationToken stop) => _ = Task.Run(() => Loop(stop));

    async Task Loop(CancellationToken stop)
    {
        var lastSweep = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await PullAsync(stop);
                if ((DateTime.UtcNow - lastSweep).TotalHours >= 6) { lastSweep = DateTime.UtcNow; ShotStore.Sweep(); }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) { Log.Write($"screenshots pull: {e.GetType().Name}"); }
            try { await Task.Delay(TimeSpan.FromMinutes(1), stop); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Pulls the screenshots a tunnel PC uploaded (POST /api/agent/shots → { shots:[{ pc, date, name, data }] }) and stores them.</summary>
    async Task PullAsync(CancellationToken ct)
    {
        var secret = ServerConfig.LoadAgentSecret();
        if (secret is null || ctx.Config.Subdomain.Length == 0) return;
        for (var round = 0; round < 10 && !ct.IsCancellationRequested; round++)
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, $"{ctx.Config.ProvisionBase.TrimEnd('/')}/api/agent/shots");
            msg.Headers.Add("X-Agent-Server", ctx.Config.Subdomain);
            msg.Headers.Add("X-Agent-Key", secret);
            msg.Content = JsonContent.Create(new { });
            using var r = await http.SendAsync(msg, ct);
            if (!r.IsSuccessStatusCode) return;
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("shots", out var shots) || shots.ValueKind != JsonValueKind.Array) return;
            var any = false;
            foreach (var s in shots.EnumerateArray())
            {
                any = true;
                var pc = s.TryGetProperty("pc", out var p) ? p.GetString() ?? "" : "";
                var data = s.TryGetProperty("data", out var d) ? d.GetString() ?? "" : "";
                if (pc.Length == 0 || data.Length == 0) continue;
                byte[] bytes;
                try { bytes = Convert.FromBase64String(data); } catch { continue; }
                var at = DateTime.UtcNow;
                var name = s.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (name.Length >= 6 && TimeSpan.TryParseExact(name.Substring(0, 6), "hhmmss", null, out var t)
                    && s.TryGetProperty("date", out var dt) && DateTime.TryParseExact(dt.GetString() ?? "", "yyyyMMdd", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var day))
                    at = day.Date + t;
                ShotStore.Save(pc, bytes, at);
            }
            if (!any) return;   // nothing more waiting
        }
    }
}
