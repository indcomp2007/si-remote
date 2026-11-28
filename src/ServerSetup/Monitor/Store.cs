using System.Diagnostics.Eventing.Reader;
using System.Text.Json;

namespace SIRemote.Monitor;

public sealed class ServerBucket
{
    public double CpuSum { get; set; }
    public double CpuMax { get; set; }
    public double MemSum { get; set; }
    public int N { get; set; }
    public int Users { get; set; }
    public int Active { get; set; }
}

public sealed class UserDay
{
    public string User { get; set; } = "";
    public int Samples { get; set; }
    public int ActiveSamples { get; set; }
    public double CpuSum { get; set; }
    public double CpuMax { get; set; }
    public double MemSum { get; set; }
    public double MemMax { get; set; }
    public DateTime First { get; set; }
    public DateTime Last { get; set; }
    public List<string> Clients { get; set; } = new();
    public double[] HourCpu { get; set; } = new double[24];
    public int[] HourN { get; set; } = new int[24];
}

public sealed class DayData
{
    public string Date { get; set; } = "";
    public int SampleSeconds { get; set; } = 30;
    public Dictionary<int, ServerBucket> Server { get; set; } = new();   // key: 5-minute slot of the day (0–287)
    public Dictionary<string, UserDay> Users { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record LoginEvent(DateTime Time, string Kind, string User, int? Session, string Address, string Client, string Detail);

/// <summary>Keeps daily roll-ups (small JSON files, 90 days) and the sign-in history (31 days) under ProgramData.</summary>
internal sealed class Store
{
    public const int SampleSeconds = 30;
    const int KeepDays = 90, KeepLoginDays = 31;
    const string LsmLog = "Microsoft-Windows-TerminalServices-LocalSessionManager/Operational";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    readonly object gate = new();
    readonly string dir = ServerConfig.DataDir;
    string DaysDir => Path.Combine(dir, "days");
    string LoginsPath => Path.Combine(dir, "logins.json");
    string StatePath => Path.Combine(dir, "state.json");

    DayData today;
    List<LoginEvent> logins = new();
    Dictionary<string, long> bookmarks = new();
    DateTime lastSave = DateTime.MinValue;

    public Store()
    {
        Directory.CreateDirectory(DaysDir);
        today = LoadDay(DateTime.Today) ?? new DayData { Date = Key(DateTime.Today), SampleSeconds = SampleSeconds };
        try { logins = JsonSerializer.Deserialize<List<LoginEvent>>(File.ReadAllText(LoginsPath)) ?? new(); } catch { }
        try { bookmarks = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(StatePath)) ?? new(); } catch { }
    }

    static string Key(DateTime d) => d.ToString("yyyy-MM-dd");

    DayData? LoadDay(DateTime d)
    {
        var p = Path.Combine(DaysDir, Key(d) + ".json");
        try { return File.Exists(p) ? JsonSerializer.Deserialize<DayData>(File.ReadAllText(p)) : null; }
        catch (Exception e) { Log.Write($"could not read {p}: {e.Message}"); return null; }
    }

    // ───────── writing ─────────

    public void Add(Snapshot s)
    {
        lock (gate)
        {
            if (today.Date != Key(s.Time.Date))
            {
                SaveDay();
                today = new DayData { Date = Key(s.Time.Date), SampleSeconds = SampleSeconds };
                Prune();
            }
            var slot = (s.Time.Hour * 60 + s.Time.Minute) / 5;
            if (!today.Server.TryGetValue(slot, out var b)) today.Server[slot] = b = new ServerBucket();
            b.CpuSum += s.Server.Cpu; b.CpuMax = Math.Max(b.CpuMax, s.Server.Cpu); b.MemSum += s.Server.MemPct; b.N++;
            b.Users = Math.Max(b.Users, s.Users.Count);
            b.Active = Math.Max(b.Active, s.Users.Count(IsActive));

            foreach (var u in s.Users.GroupBy(x => x.User, StringComparer.OrdinalIgnoreCase))
            {
                if (!today.Users.TryGetValue(u.Key, out var d))
                    today.Users[u.Key] = d = new UserDay { User = u.Key, First = s.Time };
                var cpu = u.Sum(x => x.Cpu); var mem = u.Sum(x => x.MemMb);
                d.Samples++;
                if (u.Any(IsActive)) d.ActiveSamples++;
                d.CpuSum += cpu; d.CpuMax = Math.Max(d.CpuMax, cpu);
                d.MemSum += mem; d.MemMax = Math.Max(d.MemMax, mem);
                d.Last = s.Time;
                d.HourCpu[s.Time.Hour] += cpu; d.HourN[s.Time.Hour]++;
                foreach (var c in u.Select(x => x.Client).Where(c => c.Length > 0))
                    if (!d.Clients.Contains(c, StringComparer.OrdinalIgnoreCase) && d.Clients.Count < 10) d.Clients.Add(c);
            }
            if ((DateTime.Now - lastSave).TotalSeconds >= 120) SaveDay();
        }
    }

    public static bool IsActive(UserNow u) => u.State == "Active" && u.IdleMinutes < 5;

    public void Flush() { lock (gate) { SaveDay(); SaveLogins(); } }

    void SaveDay()
    {
        try
        {
            var p = Path.Combine(DaysDir, today.Date + ".json");
            File.WriteAllText(p + ".tmp", JsonSerializer.Serialize(today, Json));
            File.Move(p + ".tmp", p, true);
            lastSave = DateTime.Now;
        }
        catch (Exception e) { Log.Write($"save day failed: {e.Message}"); }
    }

    void SaveLogins()
    {
        try
        {
            File.WriteAllText(LoginsPath, JsonSerializer.Serialize(logins, Json));
            File.WriteAllText(StatePath, JsonSerializer.Serialize(bookmarks, Json));
        }
        catch (Exception e) { Log.Write($"save logins failed: {e.Message}"); }
    }

    void Prune()
    {
        foreach (var f in Directory.GetFiles(DaysDir, "*.json"))
        {
            if (DateTime.TryParse(Path.GetFileNameWithoutExtension(f), out var d) && d < DateTime.Today.AddDays(-KeepDays))
                try { File.Delete(f); } catch { }
        }
    }

    // ───────── sign-in history from the Windows event logs ─────────

    /// <summary>Reads new Remote Desktop session events (logon, logoff, disconnect, reconnect) and failed sign-ins.</summary>
    public void ReadEvents(IReadOnlyList<UserNow> current)
    {
        var added = new List<LoginEvent>();
        added.AddRange(Read(LsmLog, "EventID=21 or EventID=23 or EventID=24 or EventID=25", r =>
        {
            var kind = r.Id switch { 21 => "Logon", 23 => "Logoff", 24 => "Disconnect", 25 => "Reconnect", _ => "" };
            var user = Prop(r, 0);
            int? session = int.TryParse(Prop(r, 1), out var sid) ? sid : null;
            var addr = r.Id == 23 ? "" : Prop(r, 2);
            var client = session is null ? "" : current.FirstOrDefault(u => u.SessionId == session)?.Client ?? "";
            return string.IsNullOrEmpty(user) ? null : new LoginEvent(r.TimeCreated ?? DateTime.Now, kind, ShortUser(user), session, addr, client, "");
        }));
        added.AddRange(Read("Security", "EventID=4625", r =>
        {
            var user = Prop(r, 5);
            if (string.IsNullOrEmpty(user) || user.EndsWith('$') || user == "-") return null;
            var type = Prop(r, 10);
            var detail = type switch { "2" => "console", "3" => "network / NLA", "10" => "remote desktop", _ => $"type {type}" };
            return new LoginEvent(r.TimeCreated ?? DateTime.Now, "Failed", user, null, Prop(r, 19), Prop(r, 13), detail);
        }));
        lock (gate)
        {
            if (added.Count > 0) logins.AddRange(added);
            var cut = DateTime.Now.AddDays(-KeepLoginDays);
            logins = logins.Where(e => e.Time >= cut).OrderBy(e => e.Time).ToList();
            if (logins.Count > MaxHistory) logins = TrimHistory(logins, MaxHistory);
            if (added.Count > 0) SaveLogins();
        }
    }

    IEnumerable<LoginEvent> Read(string log, string ids, Func<EventRecord, LoginEvent?> map)
    {
        var result = new List<LoginEvent>();
        try
        {
            var since = bookmarks.GetValueOrDefault(log);
            var filter = since > 0
                ? $"*[System[({ids}) and (EventRecordID > {since})]]"
                : $"*[System[({ids}) and TimeCreated[timediff(@SystemTime) <= {KeepLoginDays * 86400000L}]]]";
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, filter));
            var n = 0;
            for (var r = reader.ReadEvent(); r is not null && n < 20000; r = reader.ReadEvent(), n++)
            {
                using (r)
                {
                    if (r.RecordId is long id && id > since) bookmarks[log] = Math.Max(bookmarks.GetValueOrDefault(log), id);
                    var e = map(r);
                    if (e is not null) result.Add(e);
                }
            }
        }
        catch (Exception e) { Log.Write($"read {log}: {e.Message}"); }
        return result;
    }

    static string Prop(EventRecord r, int i) =>
        r.Properties.Count > i ? Convert.ToString(r.Properties[i].Value)?.Trim() ?? "" : "";

    static string ShortUser(string u) { var i = u.LastIndexOf('\\'); return i >= 0 ? u[(i + 1)..] : u; }

    // ───────── reading (for the dashboard) ─────────

    IEnumerable<DayData> Days(int days)
    {
        for (var i = days - 1; i >= 0; i--)
        {
            var d = DateTime.Today.AddDays(-i);
            DayData? data;
            lock (gate) data = d == DateTime.Today ? today : null;
            data ??= LoadDay(d);
            if (data is not null) yield return data;
        }
    }

    /// <summary>Server CPU / memory series. 1 day → 5-minute points over the last 24 h; more → hourly points.</summary>
    public object ServerSeries(int days)
    {
        var points = new List<object>();
        if (days <= 1)
        {
            var from = DateTime.Now.AddHours(-24);
            foreach (var d in Days(2))
            {
                var date = DateTime.Parse(d.Date);
                lock (gate)
                    foreach (var (slot, b) in d.Server.OrderBy(x => x.Key))
                    {
                        var t = date.AddMinutes(slot * 5);
                        if (t < from || b.N == 0) continue;
                        points.Add(new { t, cpu = Math.Round(b.CpuSum / b.N, 1), cpuMax = Math.Round(b.CpuMax, 1), mem = Math.Round(b.MemSum / b.N, 1), users = b.Users, active = b.Active });
                    }
            }
        }
        else
        {
            foreach (var d in Days(days))
            {
                var date = DateTime.Parse(d.Date);
                lock (gate)
                    foreach (var h in d.Server.Where(x => x.Value.N > 0).GroupBy(x => x.Key / 12).OrderBy(g => g.Key))
                    {
                        var n = h.Sum(x => x.Value.N);
                        points.Add(new
                        {
                            t = date.AddHours(h.Key), cpu = Math.Round(h.Sum(x => x.Value.CpuSum) / n, 1),
                            cpuMax = Math.Round(h.Max(x => x.Value.CpuMax), 1), mem = Math.Round(h.Sum(x => x.Value.MemSum) / n, 1),
                            users = h.Max(x => x.Value.Users), active = h.Max(x => x.Value.Active),
                        });
                    }
            }
        }
        return points;
    }

    public sealed record UserSummary(string User, double ConnectedHours, double ActiveHours, double AvgCpu, double PeakCpu,
        double AvgMemMb, double PeakMemMb, DateTime FirstSeen, DateTime LastSeen, int DaysSeen, List<string> Clients);

    public List<UserSummary> UsersSummary(int days)
    {
        var acc = new Dictionary<string, (UserDay Sum, int Days, int Sec)>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Days(days))
            lock (gate)
                foreach (var u in d.Users.Values)
                {
                    if (!acc.TryGetValue(u.User, out var a)) a = (new UserDay { User = u.User, First = u.First }, 0, d.SampleSeconds);
                    var s = a.Sum;
                    s.Samples += u.Samples; s.ActiveSamples += u.ActiveSamples; s.CpuSum += u.CpuSum; s.MemSum += u.MemSum;
                    s.CpuMax = Math.Max(s.CpuMax, u.CpuMax); s.MemMax = Math.Max(s.MemMax, u.MemMax);
                    if (u.First < s.First) s.First = u.First;
                    if (u.Last > s.Last) s.Last = u.Last;
                    foreach (var c in u.Clients) if (!s.Clients.Contains(c, StringComparer.OrdinalIgnoreCase)) s.Clients.Add(c);
                    acc[u.User] = (s, a.Days + 1, d.SampleSeconds);
                }
        return acc.Values.Select(a => new UserSummary(
                a.Sum.User,
                Math.Round(a.Sum.Samples * a.Sec / 3600.0, 1), Math.Round(a.Sum.ActiveSamples * a.Sec / 3600.0, 1),
                a.Sum.Samples == 0 ? 0 : Math.Round(a.Sum.CpuSum / a.Sum.Samples, 1), Math.Round(a.Sum.CpuMax, 1),
                a.Sum.Samples == 0 ? 0 : Math.Round(a.Sum.MemSum / a.Sum.Samples), Math.Round(a.Sum.MemMax),
                a.Sum.First, a.Sum.Last, a.Days, a.Sum.Clients))
            .OrderByDescending(u => u.ConnectedHours).ToList();
    }

    public object UserDetail(string user, int days)
    {
        var perDay = new List<object>();
        double[] hourly = new double[24];
        foreach (var d in Days(days))
        {
            UserDay? u;
            lock (gate) d.Users.TryGetValue(user, out u);
            if (u is null) continue;
            perDay.Add(new
            {
                date = d.Date, connectedHours = Math.Round(u.Samples * d.SampleSeconds / 3600.0, 1),
                activeHours = Math.Round(u.ActiveSamples * d.SampleSeconds / 3600.0, 1),
                avgCpu = u.Samples == 0 ? 0 : Math.Round(u.CpuSum / u.Samples, 1), peakCpu = Math.Round(u.CpuMax, 1),
                avgMemMb = u.Samples == 0 ? 0 : Math.Round(u.MemSum / u.Samples), peakMemMb = Math.Round(u.MemMax),
                first = u.First, last = u.Last,
            });
            if (d.Date == Key(DateTime.Today))
                for (var h = 0; h < 24; h++) hourly[h] = u.HourN[h] == 0 ? 0 : Math.Round(u.HourCpu[h] / u.HourN[h], 1);
        }
        List<LoginEvent> events;
        lock (gate) events = logins.Where(e => e.User.Equals(user, StringComparison.OrdinalIgnoreCase)).TakeLast(50).Reverse().ToList();
        return new { user, perDay, hourlyCpuToday = hourly, events };
    }

    /// <summary>The sign-in history, newest first. At most <paramref name="max"/> events: when there are more, every real sign-in is kept
    /// and the newest failed attempts fill the rest, so that an attack cannot push the real sign-ins out of the list.</summary>
    public List<LoginEvent> Logins(int days, int max = 5000)
    {
        var cut = DateTime.Now.AddDays(-days);
        lock (gate)
        {
            var all = logins.Where(e => e.Time >= cut).OrderByDescending(e => e.Time).ToList();
            if (all.Count <= max) return all;
            var other = all.Count(e => e.Kind != "Failed");
            var room = Math.Max(max / 5, max - other);          // room for failed attempts, at least a fifth of the list
            var failed = 0;
            return all.Where(e => e.Kind != "Failed" || ++failed <= room).Take(max).ToList();
        }
    }

    /// <summary>The history is kept to this many events.</summary>
    const int MaxHistory = 20000;

    /// <summary>Brings the history (oldest first) down to <paramref name="max"/> events. Failed attempts go first, oldest first,
    /// so that an attack cannot push real sign-ins out of the history.</summary>
    static List<LoginEvent> TrimHistory(List<LoginEvent> all, int max)
    {
        var over = all.Count - max;
        if (over <= 0) return all;
        var result = new List<LoginEvent>(max + over);
        foreach (var e in all)
        {
            if (over > 0 && e.Kind == "Failed") { over--; continue; }
            result.Add(e);
        }
        return over > 0 ? result.Skip(over).ToList() : result;
    }
}
