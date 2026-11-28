using System.Text.Json;

namespace SIRemote;

/// <summary>
/// 2.9: browser history of a managed PC. While a server has device control on for this PC, the service (SYSTEM) reads the new Chrome and Edge
/// visits of every person every 15 minutes (<see cref="BrowserHistory"/>) into <c>&lt;DataDir&gt;\history-out.json</c> and sends them with the
/// check-ins, at most 300 at a time, to every server that manages the PC. Each server's position is kept, so nothing is sent twice and a
/// failed check-in sends the same visits again. Visits are kept on the PC until every managing server has them (14 days at most).
/// </summary>
internal static class DeviceHistory
{
    const int BatchMax = 300;
    const int KeepItems = 20_000;
    const int FirstReadDays = 7;
    static readonly object Gate = new();
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    static string FilePath => Path.Combine(ClientConfig.DataDir, "history-out.json");
    static Spool? spool;
    static DateTime lastReadUtc = DateTime.MinValue;
    static readonly Dictionary<string, long> Inflight = new();

    sealed class Item
    {
        public long Seq { get; set; }
        public long At { get; set; }
        public string User { get; set; } = "";
        public string Browser { get; set; } = "";
        public string Url { get; set; } = "";
        public string Title { get; set; } = "";
    }
    sealed class Spool
    {
        public long Seq { get; set; }
        public Dictionary<string, long> Files { get; set; } = new();
        public Dictionary<string, long> Sent { get; set; } = new();
        public List<Item> Items { get; set; } = new();
    }

    static Spool Load()
    {
        if (spool is not null) return spool;
        try { spool = JsonSerializer.Deserialize<Spool>(File.ReadAllText(FilePath), Web); } catch { spool = null; }
        return spool ??= new Spool();
    }
    static void Save()
    {
        if (spool is null) return;
        try { var tmp = FilePath + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(spool, Web)); File.Move(tmp, FilePath, true); }
        catch (Exception e) { Log.Write($"browser history spool: {e.GetType().Name}"); }
    }

    /// <summary>Reads new visits when due. <paramref name="managedBy"/>: the servers that manage this PC now (none: nothing is read).</summary>
    public static void Tick(IReadOnlyCollection<string> managedBy)
    {
        if (managedBy.Count == 0) return;
        if ((DateTime.UtcNow - lastReadUtc).TotalMinutes < 15) return;
        lastReadUtc = DateTime.UtcNow;
        var found = new List<BrowserVisit>();
        Dictionary<string, long> files;
        lock (Gate) files = new Dictionary<string, long>(Load().Files);
        var since = DateTimeOffset.UtcNow.AddDays(-FirstReadDays).ToUnixTimeMilliseconds();
        foreach (var (user, browser, profile, path) in BrowserHistory.Files())
        {
            var key = path.ToLowerInvariant();
            var after = files.TryGetValue(key, out var a) ? a : 0;
            var last = BrowserHistory.Read(path, user, browser, profile, after, after > 0 ? 0 : since, 5000, found);
            if (last < 0) continue;
            if (last < after) { last = BrowserHistory.Read(path, user, browser, profile, 0, since, 5000, found); if (last < 0) continue; }   // the file was started again
            files[key] = last;
        }
        lock (Gate)
        {
            var s = Load();
            s.Files = files;
            foreach (var v in found.OrderBy(v => v.At))
                s.Items.Add(new Item { Seq = ++s.Seq, At = v.At, User = v.User, Browser = v.Browser, Url = v.Url, Title = v.Title });
            // keep what some managing server still needs, never more than 14 days or 20 000 visits
            foreach (var gone in s.Sent.Keys.Where(k => !managedBy.Contains(k)).ToList()) s.Sent.Remove(gone);
            var low = managedBy.Select(m => s.Sent.TryGetValue(m, out var x) ? x : 0).DefaultIfEmpty(0).Min();
            var old = DateTimeOffset.UtcNow.AddDays(-14).ToUnixTimeMilliseconds();
            s.Items.RemoveAll(i => i.Seq <= low || i.At < old);
            if (s.Items.Count > KeepItems) s.Items.RemoveRange(0, s.Items.Count - KeepItems);
            Save();
        }
        if (found.Count > 0) Log.Write($"browser history: {found.Count} new visits to send");
    }

    /// <summary>The next visits for one server's check-in (null when it has them all). Remembered until <see cref="Delivered"/>.</summary>
    public static List<Dictionary<string, object?>>? Batch(string serverId)
    {
        lock (Gate)
        {
            var s = Load();
            var from = s.Sent.TryGetValue(serverId, out var x) ? x : 0;
            var batch = s.Items.Where(i => i.Seq > from).Take(BatchMax).ToList();
            if (batch.Count == 0) { Inflight.Remove(serverId); return null; }
            Inflight[serverId] = batch[^1].Seq;
            return batch.Select(i => new Dictionary<string, object?> { ["at"] = i.At, ["user"] = i.User, ["browser"] = i.Browser, ["url"] = i.Url, ["title"] = i.Title }).ToList();
        }
    }

    /// <summary>The check-in that carried the last batch went through: that server has those visits.</summary>
    public static void Delivered(string serverId)
    {
        lock (Gate)
        {
            if (!Inflight.Remove(serverId, out var upto)) return;
            var s = Load();
            s.Sent[serverId] = upto;
            Save();
        }
    }
}
