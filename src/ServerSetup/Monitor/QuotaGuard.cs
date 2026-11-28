using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SIRemote.Workspace;

namespace SIRemote.Monitor;

/// <summary>
/// 2.2 folder quota (CONTRACT-2.2.md, package C). Every 60 seconds it measures each read-and-write folder of a workspace person that has a quota
/// (the sum of the file sizes; a walk gets 20 seconds per round and carries on in the next round, so a huge folder is measured in pieces),
/// raises the alert kind "quota" at 90 % (once per 24 hours per folder) and when the folder becomes full, and while a folder is full it
/// adds a DENY rule for that person (add files and subfolders only; reading and deleting stay allowed so the person can free space).
/// Every rule is recorded in <c>&lt;DataDir&gt;\quota.json</c> so it can be taken off exactly: when the usage falls below 95 %, when the quota, the
/// folder, the person or the workspace is removed, and at uninstall (<see cref="RemoveAll"/>). Administrators and SYSTEM are never limited.
/// </summary>
internal sealed class QuotaGuard
{
    public const int LoopSeconds = 60, BudgetSeconds = 20, WarnPercent = 90, LiftPercent = 95;
    const long BytesPerMb = 1024L * 1024L;
    static readonly TimeSpan WarnEvery = TimeSpan.FromHours(24);

    static readonly object Gate = new();
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    static string LedgerPath => Path.Combine(ServerConfig.DataDir, "quota.json");
    static QuotaFile? ledger;
    static QuotaGuard? current;
    static int liveFull, liveWarn;

    // ───────── the ledger (quota.json) ─────────

    sealed class QuotaFile
    {
        public List<DenyEntry> Denies { get; set; } = new();
        public Dictionary<string, AlertMark> Alerts { get; set; } = new();
    }

    sealed class DenyEntry { public string Sid { get; set; } = ""; public string Path { get; set; } = ""; public DateTime AddedAt { get; set; } }

    sealed class AlertMark { public DateTime? WarnedAt { get; set; } public bool FullSent { get; set; } }

    static QuotaFile Ledger()
    {
        if (ledger is not null) return ledger;
        try { ledger = File.Exists(LedgerPath) ? JsonSerializer.Deserialize<QuotaFile>(File.ReadAllText(LedgerPath), Json) : null; }
        catch (Exception e) { Log.Write($"quota: could not read quota.json: {e.Message}"); }
        ledger ??= new QuotaFile();
        ledger.Denies ??= new();
        ledger.Alerts ??= new();
        return ledger;
    }

    static void SaveLedger()
    {
        try
        {
            File.WriteAllText(LedgerPath + ".tmp", JsonSerializer.Serialize(Ledger(), Json));
            File.Move(LedgerPath + ".tmp", LedgerPath, true);
        }
        catch (Exception e) { Log.Write($"quota: could not write quota.json: {e.Message}"); }
    }

    static string DenyKey(string sid, string path) => sid + "\u0000" + path.ToLowerInvariant();

    // ───────── what the rules want ─────────

    /// <summary>One read-and-write folder with a quota, as the rules list it, with the account answers (null = not answered yet).</summary>
    sealed class Want
    {
        public string User = "", Name = "", Path = "", Letter = "";
        public int QuotaMb;
        public string? Sid;            // null while unknown or when there is no such account
        public bool Resolved;          // the account name is answered (an account that does not exist counts as answered)
        public bool Limited;           // a SID is known and the person is not an administrator: the quota applies
        public string PathKey => Path.ToLowerInvariant();
        public string AlertKey => User.ToLowerInvariant() + "|" + Path.ToLowerInvariant();
    }

    /// <summary>One quota folder with its measured state (the line of GET /api/quota).</summary>
    sealed class Row
    {
        public string User = "", Name = "", Path = "", Letter = "", State = "unknown";
        public double UsedMb;
        public int QuotaMb, Percent;
        public DateTimeOffset? CheckedAt;
        public double Pct;             // exact, for the decisions
        public bool Denied;
        public Want? Source;
    }

    static (string Domain, string User) Split(UserRule rule)
    {
        var account = rule.Account ?? "";
        var i = account.IndexOf('\\');
        if (i > 0) return (account[..i], account[(i + 1)..]);
        return (Environment.MachineName, string.IsNullOrEmpty(rule.User) ? account : rule.User);
    }

    /// <summary>The quota folders of the workspace people in the rules. <paramref name="complete"/> is false while an account answer is still missing.</summary>
    static List<Want> Wants(Policy p, out bool complete)
    {
        complete = true;
        var list = new List<Want>();
        var seen = new HashSet<string>();
        foreach (var rule in p.Users)
        {
            if (rule.Mode != "workspace" || rule.Folders is null) continue;
            if (!rule.Folders.Any(f => f is not null && f.QuotaMb > 0 && string.Equals(f.Access, "rw", StringComparison.OrdinalIgnoreCase))) continue;
            var (domain, user) = Split(rule);
            var (known, sid) = Identity.SidIfKnown(domain, user);
            bool? admin = sid is null ? null : Identity.AdminIfKnown(domain, user);
            var resolved = known && (sid is null || admin is not null);
            if (!resolved) complete = false;
            foreach (var f in rule.Folders)
            {
                if (f is null || f.QuotaMb <= 0 || !string.Equals(f.Access, "rw", StringComparison.OrdinalIgnoreCase)) continue;
                string full;
                try { full = System.IO.Path.GetFullPath(f.Path); } catch (Exception) { continue; }
                var w = new Want
                {
                    User = string.IsNullOrEmpty(rule.User) ? user : rule.User, Name = f.Name, Path = full, Letter = f.Letter ?? "",
                    QuotaMb = f.QuotaMb, Sid = sid, Resolved = resolved, Limited = sid is not null && admin == false,
                };
                if (seen.Add(w.AlertKey)) list.Add(w);
            }
        }
        return list;
    }

    // ───────── measuring ─────────

    sealed class Measure { public long Bytes; public DateTimeOffset At; }

    sealed class Scan { public readonly Stack<string> Todo = new(); public long Total; public bool RootFailed; }

    readonly MonitorContext ctx;
    readonly Dictionary<string, Measure> results = new();      // by lower-case path
    readonly Dictionary<string, Scan> scans = new();
    readonly SemaphoreSlim wake = new(0, 1);
    DateTime lastWake = DateTime.MinValue;
    bool aclJobRunning;
    List<(string Sid, string Path)> planAdd = new();
    List<(string Sid, string Path)> planRemove = new();
    readonly Dictionary<string, DateTime> lastLogged = new();

    public QuotaGuard(MonitorContext ctx) { this.ctx = ctx; current = this; }

    public void Start(CancellationToken stop) => _ = Task.Run(() => Loop(stop));

    async Task Loop(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stop); } catch (OperationCanceledException) { return; }   // let the account answers arrive first
        while (!stop.IsCancellationRequested)
        {
            try { Round(); }
            catch (Exception e) { LogLimited($"quota: a check round failed ({e.GetType().Name}: {e.Message})"); }
            try { await wake.WaitAsync(TimeSpan.FromSeconds(LoopSeconds), stop); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Asks the loop to run soon (a quota was just added and has no measurement yet). At most once every 10 seconds.</summary>
    void Wake()
    {
        if ((DateTime.UtcNow - lastWake).TotalSeconds < 10) return;
        lastWake = DateTime.UtcNow;
        try { wake.Release(); } catch (SemaphoreFullException) { /* already asked */ }
    }

    void LogLimited(string message)
    {
        lock (Gate)
        {
            var now = DateTime.Now;
            if (lastLogged.TryGetValue(message, out var at) && now - at < TimeSpan.FromMinutes(10)) return;
            if (lastLogged.Count > 100) lastLogged.Clear();
            lastLogged[message] = now;
        }
        Log.Write(message);
    }

    /// <summary>Walks folders for up to 20 seconds in total. A walk that is not finished carries on in the next round; a finished one replaces the result.</summary>
    void MeasureAll(List<Want> wants)
    {
        var paths = wants.GroupBy(w => w.PathKey).Select(g => g.First().Path).ToList();
        lock (Gate)
        {
            foreach (var k in results.Keys.Where(k => !paths.Any(p => p.ToLowerInvariant() == k)).ToList()) results.Remove(k);
            foreach (var k in scans.Keys.Where(k => !paths.Any(p => p.ToLowerInvariant() == k)).ToList()) scans.Remove(k);
        }
        var order = paths
            .OrderBy(p => { lock (Gate) return scans.ContainsKey(p.ToLowerInvariant()) ? 0 : 1; })
            .ThenBy(p => { lock (Gate) return results.TryGetValue(p.ToLowerInvariant(), out var m) ? m.At : DateTimeOffset.MinValue; })
            .ToList();
        var clock = Stopwatch.StartNew();
        foreach (var path in order)
        {
            if (clock.Elapsed.TotalSeconds >= BudgetSeconds) break;
            if (!Directory.Exists(path)) continue;        // unreachable: the last result stays (or "unknown" if there is none)
            Walk(path, clock);
        }
    }

    void Walk(string path, Stopwatch clock)
    {
        var key = path.ToLowerInvariant();
        Scan scan;
        lock (Gate)
        {
            if (!scans.TryGetValue(key, out scan!))
            {
                scan = new Scan();
                scan.Todo.Push(path);
                scans[key] = scan;
            }
        }
        while (scan.Todo.Count > 0)
        {
            if (clock.Elapsed.TotalSeconds >= BudgetSeconds) return;       // carries on in the next round
            var dir = scan.Todo.Pop();
            try
            {
                foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;   // links lead somewhere else; do not count or follow them
                    if (info is DirectoryInfo) scan.Todo.Push(info.FullName);
                    else if (info is FileInfo file) scan.Total += file.Length;
                }
            }
            catch (Exception e)
            {
                if (dir == path) scan.RootFailed = true;
                LogLimited($"quota: could not read {dir} ({e.GetType().Name})");
            }
        }
        lock (Gate)
        {
            scans.Remove(key);
            if (!scan.RootFailed) results[key] = new Measure { Bytes = scan.Total, At = DateTimeOffset.Now };
        }
    }

    // ───────── states ─────────

    List<Row> BuildRows(List<Want> wants)
    {
        var rows = new List<Row>();
        HashSet<string> denied;
        lock (Gate) denied = Ledger().Denies.Select(d => DenyKey(d.Sid, d.Path)).ToHashSet();
        foreach (var w in wants)
        {
            var quotaBytes = (double)w.QuotaMb * BytesPerMb;
            var isDenied = w.Sid is not null && denied.Contains(DenyKey(w.Sid, w.Path));
            Measure? m;
            lock (Gate) results.TryGetValue(w.PathKey, out m);
            var row = new Row { User = w.User, Name = w.Name, Path = w.Path, Letter = w.Letter, QuotaMb = w.QuotaMb, Denied = isDenied, Source = w };
            if (m is null) row.State = isDenied ? "full" : "unknown";
            else
            {
                row.UsedMb = Math.Round(m.Bytes / (double)BytesPerMb, 1);
                row.Pct = m.Bytes * 100.0 / quotaBytes;
                row.Percent = (int)Math.Min(Math.Floor(row.Pct), 9999);
                row.CheckedAt = m.At;
                // A rule that is in force counts as full until the usage is below 95 %, so the state matches what the person experiences.
                row.State = row.Pct >= 100 || (isDenied && row.Pct >= LiftPercent) ? "full" : row.Pct >= WarnPercent ? "warn" : "ok";
            }
            rows.Add(row);
        }
        return rows;
    }

    void Round()
    {
        var p = ctx.Enforcer.Snapshot();
        var wants = Wants(p, out var complete);
        MeasureAll(wants);
        var rows = BuildRows(wants);
        UpdateLive(rows);
        Alerts(rows, complete);
        PlanAcl(rows, wants, complete);
    }

    static void UpdateLive(List<Row> rows)
    {
        lock (Gate)
        {
            liveFull = rows.Count(r => r.Source!.Limited && r.State == "full");
            liveWarn = rows.Count(r => r.Source!.Limited && r.State == "warn");
        }
    }

    // ───────── alerts ─────────

    static string Size(double mb) => mb >= 1024 ? (mb / 1024).ToString("0.#", CultureInfo.InvariantCulture) + " GB" : mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB";

    void Alerts(List<Row> rows, bool complete)
    {
        var changed = false;
        var now = DateTime.UtcNow;
        lock (Gate)
        {
            var marks = Ledger().Alerts;
            foreach (var r in rows)
            {
                var w = r.Source!;
                if (!w.Limited || r.CheckedAt is null) continue;           // administrators are never limited; no measurement, nothing to say
                var key = w.AlertKey;
                if (!marks.TryGetValue(key, out var mark)) { mark = new AlertMark(); marks[key] = mark; changed = true; }
                var what = $"{r.User}: the folder {(r.Name.Length > 0 ? r.Name : r.Path)}";
                if (r.State == "full" && r.Pct >= 100)
                {
                    if (!mark.FullSent)
                    {
                        mark.FullSent = true; mark.WarnedAt = now; changed = true;
                        ctx.Alerts.Raise("quota", $"{what} is full ({Size(r.UsedMb)} of {Size(r.QuotaMb)}). New files cannot be added until space is freed.", WarnEvery);
                        ctx.Enforcer.Event(r.User, "Quota", "Folder full", $"{r.Name} {Size(r.UsedMb)} of {Size(r.QuotaMb)}; adding files is blocked until it is below {LiftPercent}%");
                    }
                }
                else if (r.Pct >= WarnPercent)
                {
                    if (mark.WarnedAt is null || now - mark.WarnedAt.Value >= WarnEvery)
                    {
                        mark.WarnedAt = now; changed = true;
                        ctx.Alerts.Raise("quota", $"{what} is {r.Percent}% full ({Size(r.UsedMb)} of {Size(r.QuotaMb)}).", WarnEvery);
                    }
                }
                if (r.Pct < LiftPercent && mark.FullSent) { mark.FullSent = false; changed = true; }
            }
            if (complete)
            {
                var keep = rows.Select(r => r.Source!.AlertKey).ToHashSet();
                foreach (var k in marks.Keys.Where(k => !keep.Contains(k)).ToList()) { marks.Remove(k); changed = true; }
            }
            if (changed) SaveLedger();
        }
    }

    // ───────── the deny rules ─────────

    void PlanAcl(List<Row> rows, List<Want> wants, bool complete)
    {
        var add = new List<(string, string)>();
        var keep = new HashSet<string>();
        var resolved = new HashSet<string>();
        foreach (var r in rows)
        {
            var w = r.Source!;
            if (w.Sid is null) continue;
            resolved.Add(DenyKey(w.Sid, w.Path));
            if (!w.Limited) continue;
            if (r.State == "full")
            {
                keep.Add(DenyKey(w.Sid, w.Path));
                if (!r.Denied) add.Add((w.Sid, w.Path));
            }
            else if (r.State == "unknown" && r.Denied) keep.Add(DenyKey(w.Sid, w.Path));   // not measured since the start: leave it as it is
        }
        var remove = new List<(string, string)>();
        lock (Gate)
        {
            foreach (var d in Ledger().Denies)
            {
                var k = DenyKey(d.Sid, d.Path);
                if (keep.Contains(k)) continue;
                // An entry whose person has no answer yet stays until all answers are in; a person who is answered (or gone from the rules) is lifted.
                if (complete || resolved.Contains(k)) remove.Add((d.Sid, d.Path));
            }
            planAdd = add; planRemove = remove;
            if (add.Count == 0 && remove.Count == 0) return;
            if (aclJobRunning) return;
            aclJobRunning = true;
        }
        _ = Task.Run(AclJob);
    }

    void AclJob()
    {
        try
        {
            List<(string Sid, string Path)> add, remove;
            lock (Gate) { add = planAdd; remove = planRemove; }
            foreach (var (sid, path) in add)
            {
                lock (Gate) if (Ledger().Denies.Any(d => DenyKey(d.Sid, d.Path) == DenyKey(sid, path))) continue;
                // Recorded first: if the service stops half-way, the uninstall and the next round still know about a rule that may exist.
                lock (Gate) { Ledger().Denies.Add(new DenyEntry { Sid = sid, Path = path, AddedAt = DateTime.Now }); SaveLedger(); }
                if (!FolderAcl.AddDeny(sid, path, FolderAcl.QuotaDenyRights, "full (quota)"))
                    lock (Gate) { Ledger().Denies.RemoveAll(d => DenyKey(d.Sid, d.Path) == DenyKey(sid, path)); SaveLedger(); }
            }
            foreach (var (sid, path) in remove)
            {
                if (FolderAcl.RemoveDeny(sid, path, FolderAcl.QuotaDenyRights, "writable (quota)"))
                    lock (Gate) { Ledger().Denies.RemoveAll(d => DenyKey(d.Sid, d.Path) == DenyKey(sid, path)); SaveLedger(); }
            }
        }
        catch (Exception e) { Log.Write($"quota: the permission job failed: {e.Message}"); }
        finally { lock (Gate) aclJobRunning = false; }
    }

    /// <summary>Uninstall: takes every rule in quota.json off the folders, then deletes the file. Runs synchronously. Never throws.</summary>
    public static void RemoveAll()
    {
        List<DenyEntry> all;
        lock (Gate) all = Ledger().Denies.ToList();
        var left = 0;
        foreach (var d in all)
        {
            if (FolderAcl.RemoveDeny(d.Sid, d.Path, FolderAcl.QuotaDenyRights, "writable (quota)"))
                lock (Gate) Ledger().Denies.RemoveAll(x => DenyKey(x.Sid, x.Path) == DenyKey(d.Sid, d.Path));
            else left++;
        }
        lock (Gate)
        {
            if (left == 0)
            {
                Ledger().Alerts.Clear();
                try { if (File.Exists(LedgerPath)) File.Delete(LedgerPath); } catch (Exception e) { Log.Write($"quota: could not delete quota.json: {e.Message}"); }
            }
            else SaveLedger();    // a rule Windows refused to take off stays listed
        }
        Log.Write(left == 0 ? "quota: all quota limits taken off the folders" : $"quota: {left} quota limit(s) could not be taken off; see the log");
    }

    // ───────── answers ─────────

    /// <summary>The extra of GET /api/live: how many quota folders are full and how many are at 90 % or more.</summary>
    public static JsonObject LiveInfo()
    {
        lock (Gate) return new JsonObject { ["full"] = liveFull, ["warn"] = liveWarn };
    }

    /// <summary>The body of GET /api/quota. Built from the rules and the last measurements; measuring itself happens in the background.</summary>
    public JsonObject Describe()
    {
        var wants = Wants(ctx.Enforcer.Snapshot(), out _);
        var rows = BuildRows(wants);
        if (rows.Any(r => r.CheckedAt is null)) Wake();
        var items = new JsonArray();
        foreach (var r in rows)
            items.Add(new JsonObject
            {
                ["user"] = r.User, ["name"] = r.Name, ["path"] = r.Path, ["letter"] = r.Letter,
                ["usedMb"] = r.UsedMb, ["quotaMb"] = r.QuotaMb, ["percent"] = r.Percent, ["state"] = r.State,
                ["checkedAt"] = r.CheckedAt is { } at ? at.ToString("o", CultureInfo.InvariantCulture) : null,
            });
        return new JsonObject { ["items"] = items, ["canManage"] = true };
    }
}
