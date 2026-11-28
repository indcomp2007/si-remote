using System.Collections.Specialized;
using System.Text;
using System.Text.Json;

namespace SIRemote.Monitor;

/// <summary>
/// 2.9: browser history, always. Every 10 minutes (and when the page asks, at most every 2 minutes) the monitor reads the new visits of every
/// person's Chrome and Edge (every profile, <see cref="BrowserHistory"/>) and appends them to SI Remote's own files
/// <c>&lt;DataDir&gt;\history\yyyy-MM-dd.jsonl</c>, kept 90 days. Clearing the history in the browser does not remove what SI Remote already has.
/// <c>GET /api/history?from=&amp;to=&amp;user=&amp;q=&amp;page=</c> — the visits of a date range (31 days at most), newest first, 50 a page, with
/// the people and the most visited sites of that range. Open to both roles.
/// </summary>
internal sealed class HistoryApi : IApiModule, IBackground
{
    public const int KeepDays = 90;
    const int PageSize = 50;
    const int FirstReadDays = 30;
    static readonly object Gate = new();
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    static DateTime lastRunUtc = DateTime.MinValue;
    readonly MonitorContext ctx;
    public HistoryApi(MonitorContext ctx) { this.ctx = ctx; }

    static string Dir => Path.Combine(ServerConfig.DataDir, "history");
    static string StatePath => Path.Combine(Dir, "state.json");

    public void Start(CancellationToken stop)
    {
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(60), stop); } catch { return; }
            while (!stop.IsCancellationRequested)
            {
                try { Collect(); } catch (Exception e) { Log.Write($"browser history: {e.GetType().Name}: {e.Message}"); }
                try { await Task.Delay(TimeSpan.FromMinutes(10), stop); } catch { return; }
            }
        }, stop);
    }

    /// <summary>Reads the new visits of every History file and appends them to the day files. Returns how many were added.</summary>
    public static int Collect()
    {
        lock (Gate)
        {
            lastRunUtc = DateTime.UtcNow;
            Directory.CreateDirectory(Dir);
            var state = LoadState();
            var since = DateTimeOffset.UtcNow.AddDays(-FirstReadDays).ToUnixTimeMilliseconds();
            var found = new List<BrowserVisit>();
            foreach (var (user, browser, profile, path) in BrowserHistory.Files())
            {
                var key = path.ToLowerInvariant();
                var after = state.TryGetValue(key, out var a) ? a : 0;
                var last = BrowserHistory.Read(path, user, browser, profile, after, after > 0 ? 0 : since, 20_000, found);
                if (last < 0) continue;
                if (last < after) { last = BrowserHistory.Read(path, user, browser, profile, 0, since, 20_000, found); if (last < 0) continue; }   // the browser started a new file (history cleared): read it again from the start
                state[key] = last;
            }
            if (found.Count > 0)
            {
                foreach (var day in found.GroupBy(v => DateTimeOffset.FromUnixTimeMilliseconds(v.At).ToLocalTime().ToString("yyyy-MM-dd")))
                {
                    var sb = new StringBuilder();
                    foreach (var v in day.OrderBy(v => v.At)) sb.Append(JsonSerializer.Serialize(v, Web)).Append('\n');
                    File.AppendAllText(Path.Combine(Dir, day.Key + ".jsonl"), sb.ToString(), new UTF8Encoding(false));
                }
            }
            SaveState(state);
            Prune();
            return found.Count;
        }
    }

    static Dictionary<string, long> LoadState()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(StatePath)) ?? new(); }
        catch { return new(); }
    }
    static void SaveState(Dictionary<string, long> s)
    {
        try { var tmp = StatePath + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(s)); File.Move(tmp, StatePath, true); }
        catch (Exception e) { Log.Write($"browser history state: {e.GetType().Name}"); }
    }
    static void Prune()
    {
        var cut = DateTime.Today.AddDays(-KeepDays).ToString("yyyy-MM-dd");
        try { foreach (var f in Directory.GetFiles(Dir, "????-??-??.jsonl")) if (string.CompareOrdinal(Path.GetFileNameWithoutExtension(f), cut) < 0) File.Delete(f); }
        catch { /* next time */ }
    }

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        reply = null!;
        if (path != "/api/history") return false;
        if (method != "GET") { reply = MonitorContext.Error("This request is not supported here.", 405); return true; }
        try { reply = List(query); }
        catch (Exception e)
        {
            Log.Write($"history request failed: {e.Message}");
            reply = MonitorContext.Error("Something went wrong on the server. Try again in a moment.", 500);
        }
        return true;
    }

    static DateTime Day(string? s, DateTime fallback) =>
        DateTime.TryParseExact(s ?? "", "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : fallback;

    MonitorReply List(NameValueCollection q)
    {
        if ((DateTime.UtcNow - lastRunUtc).TotalMinutes >= 2) { try { Collect(); } catch (Exception e) { Log.Write($"browser history: {e.GetType().Name}"); } }
        var to = Day(q["to"], DateTime.Today);
        var from = Day(q["from"], to);
        if (from > to) (from, to) = (to, from);
        if ((to - from).TotalDays > 30) from = to.AddDays(-30);
        var user = (q["user"] ?? "").Trim();
        var text = (q["q"] ?? "").Trim();
        var page = int.TryParse(q["page"], out var pg) ? Math.Max(0, pg) : 0;
        var all = new List<BrowserVisit>();
        lock (Gate)
        {
            for (var d = from; d <= to; d = d.AddDays(1))
            {
                var f = Path.Combine(Dir, d.ToString("yyyy-MM-dd") + ".jsonl");
                if (!File.Exists(f)) continue;
                foreach (var line in File.ReadLines(f))
                {
                    if (line.Length == 0) continue;
                    try { if (JsonSerializer.Deserialize<BrowserVisit>(line, Web) is { } v) all.Add(v); } catch { /* a cut line */ }
                }
            }
        }
        var users = all.GroupBy(v => v.User, StringComparer.OrdinalIgnoreCase).Select(g => new { user = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
        IEnumerable<BrowserVisit> sel = all;
        if (user.Length > 0) sel = sel.Where(v => string.Equals(v.User, user, StringComparison.OrdinalIgnoreCase));
        if (text.Length > 0) sel = sel.Where(v => v.Url.Contains(text, StringComparison.OrdinalIgnoreCase) || v.Title.Contains(text, StringComparison.OrdinalIgnoreCase));
        var list = sel.OrderByDescending(v => v.At).ToList();
        var sites = list.GroupBy(v => Host(v.Url)).Select(g => new { site = g.Key, count = g.Count() }).OrderByDescending(x => x.count).Take(10).ToList();
        var pages = Math.Max(1, (list.Count + PageSize - 1) / PageSize);
        if (page >= pages) page = pages - 1;
        string? first = null;
        try { first = Directory.Exists(Dir) ? Directory.GetFiles(Dir, "????-??-??.jsonl").Select(x => Path.GetFileNameWithoutExtension(x)).OrderBy(x => x).FirstOrDefault() : null; } catch { }
        return MonitorContext.JsonReply(new
        {
            at = DateTimeOffset.Now.ToString("o"),
            from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd"), first, keepDays = KeepDays,
            users, sites, total = list.Count, page, pages, pageSize = PageSize,
            items = list.Skip(page * PageSize).Take(PageSize).Select(v => new { at = v.At, user = v.User, browser = v.Browser, profile = v.Profile, url = v.Url, title = v.Title }).ToList(),
        });
    }

    static string Host(string url)
    {
        try { var h = new Uri(url).Host; return h.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? h.Substring(4) : h; } catch { return ""; }
    }
}
