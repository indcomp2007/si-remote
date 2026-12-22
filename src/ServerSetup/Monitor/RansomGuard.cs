using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

internal sealed class RansomMark
{
    public string At { get; set; } = "";
    public string Text { get; set; } = "";
}

internal sealed class RansomEvent
{
    public string At { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>The stored settings and state of the ransomware shield, in <c>harden\ransom.json</c>.</summary>
internal sealed class RansomSettings
{
    public bool On { get; set; }
    /// <summary>"stop", "alert" or "lockdown".</summary>
    public string Mode { get; set; } = "stop";
    public List<string> Folders { get; set; } = new();
    public bool Canaries { get; set; } = true;
    public int Sensitivity { get; set; } = 2;
    /// <summary>Set while the state is "alarm"; stays until the main administrator presses Clear.</summary>
    public RansomMark? Alarm { get; set; }
    public RansomMark? Last { get; set; }
    public string Since { get; set; } = "";
    public List<RansomEvent> Events { get; set; } = new();
    /// <summary>4.13: settings revision; below 413 the shield is switched on once (owner, 13 Dec 2026: "on by default"). An admin can switch it off afterwards.</summary>
    public int Rev { get; set; }
}

internal sealed class CanaryRecord
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Hash { get; set; } = "";
    public long Stamp { get; set; }
}

internal sealed class CanaryFile
{
    public List<CanaryRecord> Files { get; set; } = new();
    /// <summary>Decoys that were changed (the shield raised the alarm for them); deleted at Clear.</summary>
    public List<CanaryRecord> Retired { get; set; } = new();
}

/// <summary>
/// The ransomware shield (CONTRACT-2.1.md A1). Watches folders for a sudden mass of changed files, and for changes to decoy files that nothing should touch.
/// On an alarm it finds the programs that are writing most (their write counters over three seconds), and by mode only alerts, stops them and signs the person out,
/// or also signs out everyone else who is not an administrator and makes the shared folders read-only. It never stops, signs out or blocks an administrator,
/// the SI Remote programs or Windows itself. Every action is written to the activity log and to the shield's own list of events.
/// It runs only while switched on; a dry run ("test") sends the same alert without touching anything.
/// </summary>
internal sealed class RansomGuard : IBackground
{
    /// <summary>off | watching | alarm. Read by /api/live.</summary>
    public static volatile string StateNow = "off";

    const int WindowMs = 10_000;
    const int HoldOffMinutes = 2;
    const int MaxQueue = 150_000;
    const int MaxWindow = 200_000;
    const int MaxEvents = 30;
    const int MaxTreeCanaries = 40;
    const int MaxWatchers = 60;
    const long SafeBytes = 1_048_576;      // less than this written by everybody in three seconds: nobody is named

    static readonly HashSet<string> RansomExt = new(StringComparer.OrdinalIgnoreCase)
    {
        "locked", "crypt", "crypted", "encrypted", "enc", "lockbit", "akira", "royal", "blackcat", "conti", "ryk", "ryuk", "wncry", "wnry", "cerber", "zepto",
        "locky", "petya", "djvu", "stop", "phobos", "dharma", "hive", "play", "rhysida", "medusa", "basta", "qilin", "babuk", "cuba", "avos", "trigona",
        "nokoyawa", "egregor", "darkside", "crypto", "cryptolocker", "lukitus", "odin", "thor", "aesir", "osiris",
    };

    static readonly HashSet<string> DocExt = new(StringComparer.OrdinalIgnoreCase)
    {
        "doc", "docx", "xls", "xlsx", "ppt", "pptx", "pdf", "txt", "csv", "jpg", "jpeg", "png", "bmp", "mdb", "accdb", "sql", "bak", "zip", "rar", "7z", "odt", "ods", "rtf", "dwg", "psd", "tif", "tiff",
    };

    static readonly HashSet<string> SafeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "svchost", "searchindexer", "searchprotocolhost", "searchfilterhost", "msmpeng", "nissrv", "mssense", "securityhealthservice",
        "trustedinstaller", "tiworker", "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "dwm", "fontdrvhost",
        "sihost", "taskhostw", "ctfmon", "conhost", "runtimebroker", "wmiprvse", "spoolsv", "middleman", "serversetup",
    };

    /// <summary>4.16: backup and antivirus programs: never stopped or blamed for a changed decoy file (they read, copy and clean folders as their job).
    /// The mass-of-changed-files trigger is unchanged. Matched on the start of the program name.</summary>
    static readonly string[] DecoySafePrefixes =
    {
        "idrive", "id_", "veeam", "acronis", "trueimage", "macrium", "reflect", "cobian", "backblaze", "bzbui", "carbonite", "crashplan", "code42", "duplicati",
        "arcserve", "nakivo", "synology", "activebackup", "backup", "wbengine", "sdclt", "vssvc", "onedrive", "dropbox", "googledrive", "googledrivefs",
        "avp", "kav", "ksde", "ekrn", "egui", "bdagent", "bdservicehost", "vsserv", "avastsvc", "avgsvc", "mbam", "mcshield", "ccsvchost", "sophos", "savservice",
        "quickheal", "scanner", "qhsafe", "qhactive", "k7", "nortonsecurity", "ns", "sentinel", "csfalcon", "cyserver", "tmbmsrv", "ntrtscan", "cleanmgr",
    };

    static bool DecoySafe(string name)
    {
        var n = name.ToLowerInvariant();
        foreach (var p in DecoySafePrefixes)
            if (n == p || n == p + ".exe" || (p.Length >= 4 && n.StartsWith(p, StringComparison.Ordinal))) return true;
        return false;
    }

    static readonly string[] SkipTop =
    {
        "windows", "program files", "program files (x86)", "$recycle.bin", "system volume information", "recovery", "perflogs", "$windows.~bt", "$windows.~ws",
        "windows.old", "config.msi", "msocache", "documents and settings", "boot", "efi",
    };

    static readonly string[] SkipProgramData = { "siremote", "microsoft", "package cache", "packages", "ssh", "usoprivate", "usoshared", "regid.1991-06.com.microsoft" };

    static readonly string[] SkipCanaryFolder =
    {
        "$recycle.bin", "system volume information", "windows", "program files", "program files (x86)", "appdata", "node_modules", ".git", ".svn", "windows.old",
        "recovery", "perflogs", "onedrive", "dropbox", "google drive",
    };

    readonly struct Ev
    {
        public readonly long Ms;
        public readonly string Path;
        public readonly string? Old;
        public readonly byte Kind;     // 1 created, 2 changed, 3 renamed
        public Ev(long ms, string path, string? old, byte kind) { Ms = ms; Path = path; Old = old; Kind = kind; }
    }

    sealed class Watch
    {
        public string Path = "";
        public bool Recursive;
        public FileSystemWatcher? Watcher;
    }

    sealed class Snap
    {
        public bool On;
        public string Mode = "stop";
        public List<string> Folders = new();
        public bool Canaries;
        public int Sensitivity = 2;
        public bool Alarm;
    }

    sealed class IoRow
    {
        public string Name = "";
        public int Session;
        public long Start;
        public ulong Write;
    }

    sealed class Suspect
    {
        public int Pid;
        public string Name = "";
        public int SessionId;
        public long StartTicks;
        public ulong Bytes;
        public string User = "";
    }

    readonly MonitorContext ctx;
    readonly object gate = new();
    RansomSettings settings;                       // gate

    // watching: written by the tick thread; the queues and dictionaries are shared with the file system callbacks
    readonly List<Watch> watchers = new();
    readonly ConcurrentQueue<Ev> queue = new();
    readonly ConcurrentQueue<string> canaryHits = new();
    readonly ConcurrentDictionary<string, CanaryRecord> canaries = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, long> selfWrites = new(StringComparer.OrdinalIgnoreCase);
    readonly List<CanaryRecord> retired = new();
    readonly List<Ev> window = new();
    readonly Dictionary<string, long> noteFolders = new(StringComparer.OrdinalIgnoreCase);
    string[] excludedPrefixes = Array.Empty<string>();
    string[] excludedParts = Array.Empty<string>();
    string watchKey = "";
    List<string> trees = new();
    long queued;
    volatile bool restart = true;
    volatile bool sweepNow;
    volatile bool resyncNow;
    volatile bool running;
    volatile bool removeRetiredNext;
    bool offChecked;
    volatile int watchedCount;
    volatile int canaryCount;
    DateTime lastSync = DateTime.MinValue;
    DateTime lastSweep = DateTime.MinValue;
    DateTime nextStartTry = DateTime.MinValue;
    DateTime lastAlarmAt = DateTime.MinValue;      // gate
    DateTime lastTestAt = DateTime.MinValue;       // gate
    DateTime lastOverflowLog = DateTime.MinValue;
    int canarySeq;

    public static RansomGuard? Current { get; private set; }

    public RansomGuard(MonitorContext ctx)
    {
        this.ctx = ctx;
        settings = Clean(HardenStore.ReadJson<RansomSettings>("ransom.json") ?? new RansomSettings());
        Current = this;
        // 4.13 (owner, 13 Dec 2026: "Ransomware attack protection must be enabled by default"): on for new servers, and switched on once on every server
        // where it was off. The stored mode is kept (default "stop": the program writing the files in a non-administrator's session is stopped and that person
        // signed out; services, administrators and Windows are never touched). An admin may switch it off afterwards; that choice is kept (Rev = 413).
        if (settings.Rev < 413)
        {
            var turnedOn = !settings.On;
            settings.Rev = 413;
            if (turnedOn)
            {
                settings.On = true;
                settings.Since = HardenStore.Now();
                AddEventLocked("info", "The ransomware shield was switched on by the update to SI Remote 4.13 (on by default from now on).");
            }
            SaveLocked();
            if (turnedOn)
            {
                Log.Write("ransomware shield: switched on by the 4.13 update (mode " + settings.Mode + ")");
                try { ctx.Enforcer.Event("SI Remote", "Ransomware shield", "Switched on", "Switched on by the update to SI Remote 4.13 (on by default). Mode: " + settings.Mode + "."); } catch (Exception) { /* not ready yet */ }
            }
        }
        StateNow = !settings.On ? "off" : settings.Alarm is not null ? "alarm" : "watching";
    }

    static RansomSettings Clean(RansomSettings s)
    {
        s.Mode = s.Mode is "stop" or "alert" or "lockdown" ? s.Mode : "stop";
        s.Folders ??= new List<string>();
        if (s.Sensitivity is < 1 or > 3) s.Sensitivity = 2;
        s.Events ??= new List<RansomEvent>();
        if (s.Events.Count > MaxEvents) s.Events.RemoveRange(MaxEvents, s.Events.Count - MaxEvents);
        s.Since ??= "";
        return s;
    }

    // ───────── what the page reads and changes ─────────

    /// <summary>The GET /api/ransom answer.</summary>
    public JsonObject Describe(bool canManage)
    {
        lock (gate)
        {
            var folders = new JsonArray();
            foreach (var f in settings.Folders) folders.Add(f);
            var events = new JsonArray();
            foreach (var e in settings.Events) events.Add(new JsonObject { ["at"] = e.At, ["kind"] = e.Kind, ["text"] = e.Text });
            var state = !settings.On ? "off" : settings.Alarm is not null ? "alarm" : "watching";
            return new JsonObject
            {
                ["on"] = settings.On,
                ["mode"] = settings.Mode,
                ["folders"] = folders,
                ["canaries"] = settings.Canaries,
                ["sensitivity"] = settings.Sensitivity,
                ["state"] = state,
                ["since"] = settings.On && settings.Since.Length > 0 ? settings.Since : null,
                ["watched"] = watchedCount,
                ["canaryCount"] = canaryCount,
                ["last"] = settings.Last is null ? null : new JsonObject { ["at"] = settings.Last.At, ["text"] = settings.Last.Text },
                ["events"] = events,
                ["canManage"] = canManage,
            };
        }
    }

    /// <summary>Checks and stores new settings. Returns a sentence that says what is wrong, or null when it worked.</summary>
    public string? Update(bool? on, string? mode, List<string>? folders, bool? canariesOn, int? sensitivity, string who)
    {
        if (mode is not null && mode is not ("stop" or "alert" or "lockdown")) return "Choose what to do: stop the program, only send an alert, or lock down.";
        if (sensitivity is int sv && (sv < 1 || sv > 3)) return "Sensitivity must be 1, 2 or 3.";
        List<string>? clean = null;
        if (folders is not null)
        {
            if (folders.Count > 20) return "Choose at most 20 folders.";
            clean = new List<string>();
            var windows = Normalize(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            foreach (var raw in folders)
            {
                var text = (raw ?? "").Trim();
                if (text.Length == 0) continue;
                if (text.StartsWith(@"\\", StringComparison.Ordinal)) return "Choose folders on this server's own drives.";
                string full;
                try { full = Normalize(Path.GetFullPath(text)); }
                catch (Exception) { return "\"" + Offenders.Clean(text, 60) + "\" is not a folder on this server."; }
                if (!Directory.Exists(full)) return "The folder \"" + Offenders.Clean(text, 60) + "\" does not exist on this server.";
                if (windows.Length > 0 && (full.Equals(windows, StringComparison.OrdinalIgnoreCase) || full.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)))
                    return "Folders inside the Windows folder cannot be watched.";
                if (!clean.Contains(full, StringComparer.OrdinalIgnoreCase)) clean.Add(full);
            }
        }

        bool wasOn, nowOn;
        lock (gate)
        {
            wasOn = settings.On;
            if (on is bool o) settings.On = o;
            if (mode is not null) settings.Mode = mode;
            if (clean is not null) settings.Folders = clean;
            if (canariesOn is bool c) settings.Canaries = c;
            if (sensitivity is int sens) settings.Sensitivity = sens;
            nowOn = settings.On;
            if (nowOn && !wasOn)
            {
                settings.Since = HardenStore.Now();
                AddEventLocked("info", "The ransomware shield was switched on by " + Offenders.Clean(who, 60) + ".");
            }
            else if (!nowOn && wasOn)
            {
                settings.Alarm = null;
                settings.Since = "";
                AddEventLocked("info", "The ransomware shield was switched off by " + Offenders.Clean(who, 60) + ".");
            }
            else if (nowOn)
            {
                AddEventLocked("info", "The ransomware shield settings were changed by " + Offenders.Clean(who, 60) + ".");
            }
            SaveLocked();
        }
        restart = true;
        if (!nowOn && wasOn)
        {
            _ = Task.Run(() => RansomLockdown.Undo());   // switched off: nothing stays read-only
        }
        ctx.Enforcer.Event(who, "Ransomware shield", nowOn ? (wasOn ? "Changed" : "Switched on") : (wasOn ? "Switched off" : "Changed"), "Settings changed.");
        Log.Write($"ransomware shield: {(nowOn ? "on" : "off")} (settings changed by {who})");
        return null;
    }

    /// <summary>Clear: back to watching. Undoes exactly what a lockdown changed, and puts fresh decoy files in.</summary>
    public void Clear(string who)
    {
        lock (gate)
        {
            settings.Alarm = null;
            if (settings.On) settings.Since = HardenStore.Now();
            AddEventLocked("clear", "The alarm was cleared by " + Offenders.Clean(who, 60) + ".");
            SaveLocked();
            lastAlarmAt = DateTime.MinValue;
        }
        removeRetiredNext = true;
        restart = true;
        _ = Task.Run(() => RansomLockdown.Undo());
        ctx.Enforcer.Event(who, "Ransomware shield", "Cleared", "The alarm was cleared. Anything the lockdown changed is being put back.");
        Log.Write($"ransomware shield: alarm cleared by {who}");
    }

    /// <summary>A test alarm: the same alert, nothing stopped. False when one was sent a moment ago.</summary>
    public bool Test(string who)
    {
        lock (gate)
        {
            if (DateTime.UtcNow - lastTestAt < TimeSpan.FromSeconds(30)) return false;
            lastTestAt = DateTime.UtcNow;
        }
        RaiseAlarm("test", 0, true);
        return true;
    }

    void AddEventLocked(string kind, string text)
    {
        settings.Events.Insert(0, new RansomEvent { At = HardenStore.Now(), Kind = kind, Text = text.Length > 400 ? text.Substring(0, 400) : text });
        if (settings.Events.Count > MaxEvents) settings.Events.RemoveRange(MaxEvents, settings.Events.Count - MaxEvents);
    }

    void SaveLocked()
    {
        try { HardenStore.WriteJson("ransom.json", settings); }
        catch (Exception e) { Log.Write($"ransomware shield: settings could not be saved ({e.GetType().Name})"); }
    }

    Snap Snapshot()
    {
        lock (gate)
        {
            return new Snap
            {
                On = settings.On, Mode = settings.Mode, Folders = new List<string>(settings.Folders), Canaries = settings.Canaries,
                Sensitivity = settings.Sensitivity, Alarm = settings.Alarm is not null,
            };
        }
    }

    static string Normalize(string path)
    {
        var p = path.Trim();
        while (p.Length > 3 && (p.EndsWith("\\", StringComparison.Ordinal) || p.EndsWith("/", StringComparison.Ordinal))) p = p.Substring(0, p.Length - 1);
        return p;
    }

    // ───────── the background loop ─────────

    public void Start(CancellationToken stop)
    {
        _ = Task.Run(() => Loop(stop));
    }

    async Task Loop(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try { Tick(); }
            catch (Exception e) { Log.Write($"ransomware shield: {e.GetType().Name}: {e.Message}"); }
            try { await Task.Delay(2000, stop); } catch (OperationCanceledException) { break; }
        }
        try { StopWatchers(); } catch (Exception) { /* stopping */ }
    }

    void Tick()
    {
        var s = Snapshot();
        if (!s.On)
        {
            if (!offChecked)
            {
                offChecked = true;
                LoadCanaryFile();   // decoy files left from before the monitor stopped are taken away too
            }
            if (running || watchers.Count > 0 || canaries.Count > 0 || retired.Count > 0)
            {
                StopWatchers();
                RemoveCanaries();
                running = false;
                Log.Write("ransomware shield: stopped watching, decoy files removed");
            }
            restart = true;
            StateNow = "off";
            return;
        }

        // a lost-events error (busy disk) may re-create the watchers at most once a minute: setting up walks the folders for decoy files
        if (restart || (resyncNow && DateTime.UtcNow - lastSync > TimeSpan.FromSeconds(60)) || (s.Folders.Count == 0 && running && DateTime.UtcNow - lastSync > TimeSpan.FromMinutes(5)))
        {
            if (DateTime.UtcNow >= nextStartTry) StartAll(s);
        }
        StateNow = s.Alarm ? "alarm" : "watching";
        if (!running) return;

        // events from the file system
        var now = Environment.TickCount64;
        while (queue.TryDequeue(out var ev))
        {
            Interlocked.Decrement(ref queued);
            window.Add(ev);
            if (ev.Kind == 1)
            {
                var name = System.IO.Path.GetFileName(ev.Path);
                if (IsNoteName(name))
                {
                    var folder = System.IO.Path.GetDirectoryName(ev.Path);
                    if (!string.IsNullOrEmpty(folder)) noteFolders[folder] = now;
                }
            }
        }
        if (window.Count > MaxWindow) window.RemoveRange(0, window.Count - MaxWindow);
        window.RemoveAll(e => now - e.Ms > WindowMs);
        foreach (var k in noteFolders.Where(p => now - p.Value > 60_000).Select(p => p.Key).ToList()) noteFolders.Remove(k);
        foreach (var k in selfWrites.Where(p => p.Value < now).Select(p => p.Key).ToList()) selfWrites.TryRemove(k, out _);

        bool held;
        lock (gate) held = DateTime.UtcNow - lastAlarmAt < TimeSpan.FromMinutes(HoldOffMinutes);

        // decoy files
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (canaryHits.TryDequeue(out var hit)) { if (touched.Count < 50) touched.Add(hit); }
        var sweep = sweepNow || DateTime.UtcNow - lastSweep > TimeSpan.FromSeconds(30);
        if (sweep)
        {
            lastSweep = DateTime.UtcNow;
            sweepNow = false;
            foreach (var key in canaries.Keys) touched.Add(key);
        }
        if (touched.Count > 0 && !held)
        {
            var damaged = new List<CanaryRecord>();
            foreach (var key in touched)
                if (canaries.TryGetValue(key, out var rec) && Damaged(rec)) damaged.Add(rec);
            // 4.18 (HPSERVER-2, 21 Dec 2026: 39 decoys under one folder "vanished" when a person renamed or moved that folder): a decoy whose folder is
            // gone left with its folder (renamed, moved or deleted by a person): no alarm, a new one is placed. A decoy deleted alone, the only one
            // this time, is a note in Activity (someone with hidden files shown). An alarm stays for: a decoy changed in place, a decoy renamed to a new
            // ending, two or more decoys deleted at once while their folders stay, and any decoy in the decoy folders SI Remote keeps for itself.
            if (damaged.Count > 0)
            {
                var gone = new List<CanaryRecord>();
                var lone = new List<CanaryRecord>();
                var strong = new List<CanaryRecord>();
                foreach (var rec in damaged)
                {
                    var dir = System.IO.Path.GetDirectoryName(rec.Path) ?? "";
                    bool exists, dirThere;
                    try { exists = File.Exists(rec.Path); dirThere = Directory.Exists(dir); } catch (Exception) { exists = true; dirThere = true; }
                    if (exists || IsVault(dir) || RenamedOnward(rec.Path)) strong.Add(rec);
                    else if (!dirThere) gone.Add(rec);
                    else lone.Add(rec);
                }
                if (strong.Count == 0 && lone.Count >= 2) { strong.AddRange(lone); lone.Clear(); }
                if (gone.Count > 0 || lone.Count > 0)
                {
                    foreach (var rec in gone.Concat(lone)) canaries.TryRemove(rec.Path, out _);
                    canaryCount = canaries.Count;
                    SaveCanaries();
                    resyncNow = true;   // new decoys are placed at the next set-up (within a minute)
                    var folders = gone.Select(r => System.IO.Path.GetDirectoryName(r.Path) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var note = (gone.Count > 0 ? $"{gone.Count} decoy {(gone.Count == 1 ? "file" : "files")} left with {(folders.Count == 1 ? "folder " + folders[0] : folders.Count + " folders, for example " + folders[0])}, which was renamed, moved or deleted (ordinary work); " : "")
                        + (lone.Count > 0 ? $"decoy {lone[0].Path} was deleted on its own (for example by someone who shows hidden files); " : "")
                        + "new decoys are placed. This is not an alarm.";
                    Log.Write("ransomware shield: " + note);
                    lock (gate) { AddEventLocked("info", note); SaveLocked(); }
                }
                damaged = strong;
            }
            // 4.16 (TSTALLY, 14 Dec 2026): the alarm names the decoy file and what happened to it, so it can be checked
            if (damaged.Count > 0) canaryDetail = string.Join("; ", damaged.Take(3).Select(HowDamaged)) + (damaged.Count > 3 ? $"; and {damaged.Count - 3} more" : "");
            if (damaged.Count > 0) Log.Write("ransomware shield: decoy file(s) " + canaryDetail);
            if (damaged.Count > 0 && RaiseAlarm("canary", 0, false))
            {
                foreach (var rec in damaged)
                {
                    if (canaries.TryRemove(rec.Path, out _)) retired.Add(rec);
                }
                canaryCount = canaries.Count;
                SaveCanaries();
                window.Clear();
                return;
            }
        }

        if (held) { window.Clear(); noteFolders.Clear(); return; }
        Detect(s);
    }

    // ───────── the burst detector ─────────

    void Detect(Snap s)
    {
        var threshold = s.Sensitivity switch { 1 => 300, 3 => 60, _ => 150 };
        if (window.Count < threshold) return;
        var distinct = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in window)
        {
            var sus = Suspicious(ev);
            if (distinct.TryGetValue(ev.Path, out var was)) { if (sus && !was) distinct[ev.Path] = true; }
            else distinct[ev.Path] = sus;
        }
        if (distinct.Count < threshold) return;

        // Folders also report "changed" when something inside them changes: only files count. Looked at in a sample of at most 2000.
        int sampled = 0, files = 0, suspicious = 0;
        foreach (var kv in distinct)
        {
            if (sampled >= 2000) break;
            sampled++;
            var exists = false;
            try { exists = File.Exists(kv.Key); } catch (Exception) { exists = false; }
            if (!exists) continue;
            files++;
            if (kv.Value) suspicious++;
        }
        if (sampled == 0 || files == 0) return;
        var estimated = (int)((long)files * distinct.Count / sampled);
        if (estimated < threshold) return;
        var share = (double)suspicious / files;
        var notes = noteFolders.Count >= 5;
        if (share < 0.5 && !notes) return;
        if (RaiseAlarm("burst", estimated, false))
        {
            window.Clear();
            noteFolders.Clear();
        }
    }

    static string ExtOf(string name)
    {
        var i = name.LastIndexOf('.');
        return i <= 0 || i >= name.Length - 1 ? "" : name.Substring(i + 1);
    }

    static bool Suspicious(Ev ev)
    {
        var name = System.IO.Path.GetFileName(ev.Path);
        var ext = ExtOf(name);
        if (ext.Length > 0 && RansomExt.Contains(ext)) return true;
        if (ev.Kind == 3 && !string.IsNullOrEmpty(ev.Old))
        {
            var old = ev.Old;
            // a new ending added to the old name: report.docx becomes report.docx.abc
            if (ev.Path.Length > old.Length && ev.Path.StartsWith(old, StringComparison.OrdinalIgnoreCase) && ev.Path[old.Length] == '.') return true;
            // the ending of a document replaced by something that is not a document ending
            var oldExt = ExtOf(System.IO.Path.GetFileName(old));
            if (oldExt.Length > 0 && DocExt.Contains(oldExt) && !oldExt.Equals(ext, StringComparison.OrdinalIgnoreCase) && !DocExt.Contains(ext)) return true;
        }
        return false;
    }

    static bool IsNoteName(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.StartsWith("readme", StringComparison.Ordinal) && n.EndsWith(".txt", StringComparison.Ordinal)) return true;
        if (n.Contains("decrypt")) return true;
        if (n.Contains("restore") && n.Contains("files")) return true;
        if (n.StartsWith("how_to_", StringComparison.Ordinal)) return true;
        if (n.Contains("recover")) return true;
        return false;
    }

    // ───────── file system callbacks (cheap, never throw) ─────────

    void OnCreated(object sender, FileSystemEventArgs e) => Enqueue(1, e.FullPath, null);
    void OnChanged(object sender, FileSystemEventArgs e) => Enqueue(2, e.FullPath, null);
    void OnDeleted(object sender, FileSystemEventArgs e) => Enqueue(4, e.FullPath, null);
    void OnRenamed(object sender, RenamedEventArgs e) => Enqueue(3, e.FullPath, e.OldFullPath);

    void OnError(object sender, System.IO.ErrorEventArgs e)
    {
        try
        {
            // Events may have been lost (the buffer was full) or a folder went away: look at the decoys at once, and set the watchers up again.
            sweepNow = true;
            resyncNow = true;
            if (DateTime.UtcNow - lastOverflowLog > TimeSpan.FromMinutes(10))
            {
                lastOverflowLog = DateTime.UtcNow;
                Log.Write("ransomware shield: file system events were lost; the decoy files are checked now");
            }
        }
        catch (Exception) { /* nothing to do */ }
    }

    void Enqueue(byte kind, string path, string? old)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return;
            if (!selfWrites.IsEmpty && selfWrites.TryGetValue(path, out var until) && Environment.TickCount64 < until) return;
            if (!canaries.IsEmpty)
            {
                if (canaries.ContainsKey(path)) { canaryHits.Enqueue(path); return; }
                if (old is not null && canaries.ContainsKey(old)) { canaryHits.Enqueue(old); return; }
            }
            if (kind == 4) return;
            if (IsExcluded(path)) return;
            if (Interlocked.Read(ref queued) > MaxQueue) return;
            Interlocked.Increment(ref queued);
            queue.Enqueue(new Ev(Environment.TickCount64, path, old, kind));
        }
        catch (Exception) { /* a callback must never throw */ }
    }

    bool IsExcluded(string path)
    {
        var prefixes = excludedPrefixes;
        for (var i = 0; i < prefixes.Length; i++)
            if (path.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase)) return true;
        var parts = excludedParts;
        for (var i = 0; i < parts.Length; i++)
            if (path.IndexOf(parts[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    void BuildExclusions()
    {
        var prefixes = new List<string>();
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            var d = Normalize(dir);
            if (d.Length > 3) prefixes.Add(d + "\\");
        }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SIRemote"));
        Add(ServerConfig.InstallDir);
        Add(ServerConfig.DataDir);
        excludedPrefixes = prefixes.ToArray();
        // browser caches and temporary files of every person change all the time and hold nothing to protect
        excludedParts = new[] { "\\appdata\\local\\", "\\appdata\\locallow\\", "\\$recycle.bin\\", "\\system volume information\\" };
    }

    // ───────── starting and stopping the watchers ─────────

    void StartAll(Snap s)
    {
        try
        {
            BuildExclusions();
            var want = DesiredWatch(s, out var newTrees);
            trees = newTrees;
            LoadCanaryFile();
            if (removeRetiredNext)
            {
                removeRetiredNext = false;
                RemoveRetired();
            }
            PruneCanaries();
            if (s.Canaries) SeedCanaries();
            else RemoveCanaries();
            var key = string.Join("|", want.Select(w => w.Path + (w.Recursive ? "*" : "")));
            SyncWatchers(want);
            watchKey = key;
            running = true;
            restart = false;
            resyncNow = false;
            lastSync = DateTime.UtcNow;
            lastSweep = DateTime.UtcNow;
            nextStartTry = DateTime.MinValue;
            Log.Write($"ransomware shield: watching {watchers.Count} {(watchers.Count == 1 ? "folder" : "folders")}, {canaries.Count} decoy files");
        }
        catch (Exception e)
        {
            Log.Write($"ransomware shield: could not start watching ({e.GetType().Name}: {e.Message})");
            nextStartTry = DateTime.UtcNow.AddMinutes(1);
        }
    }

    /// <summary>The folders to watch (path, with or without subfolders) and the folder trees for decoy files.</summary>
    List<(string Path, bool Recursive)> DesiredWatch(Snap s, out List<string> decoyTrees)
    {
        var want = DesiredWatchCore(s, out decoyTrees);
        // 4.18: the decoy folder in the root of every drive that holds a watched tree
        var roots = decoyTrees.Select(t => System.IO.Path.GetPathRoot(t) ?? "").Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var r in roots) if (Vault(r) is { } v) decoyTrees.Insert(0, v);
        return want;
    }

    List<(string Path, bool Recursive)> DesiredWatchCore(Snap s, out List<string> decoyTrees)
    {
        var want = new List<(string Path, bool Recursive)>();
        decoyTrees = new List<string>();
        if (s.Folders.Count > 0)
        {
            foreach (var f in s.Folders)
            {
                if (!Directory.Exists(f)) continue;
                want.Add((f, true));
                decoyTrees.Add(f);
            }
            return want;
        }
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var root = drive.RootDirectory.FullName;
                var tops = new List<string>();
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var name = System.IO.Path.GetFileName(dir);
                    if (SkipTop.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    FileAttributes attr;
                    try { attr = File.GetAttributes(dir); } catch (Exception) { continue; }
                    if ((attr & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                    if (name.Equals("ProgramData", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var sub in Directory.EnumerateDirectories(dir))
                        {
                            var subName = System.IO.Path.GetFileName(sub);
                            if (SkipProgramData.Contains(subName, StringComparer.OrdinalIgnoreCase)) continue;
                            try { if ((File.GetAttributes(sub) & (FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue; } catch (Exception) { continue; }
                            tops.Add(sub);
                        }
                        continue;
                    }
                    tops.Add(dir);
                }
                if (tops.Count > 40)
                {
                    // too many separate folders: one watcher for the whole drive (the callbacks skip Windows and Program Files)
                    want.Add((root, true));
                    decoyTrees.AddRange(tops.Take(MaxTreeCanaries));
                }
                else
                {
                    want.Add((root, false));
                    foreach (var t in tops)
                    {
                        want.Add((t, true));
                        decoyTrees.Add(t);
                    }
                }
            }
            catch (Exception) { /* a drive that cannot be read is not watched */ }
        }
        if (want.Count > MaxWatchers) want = want.Take(MaxWatchers).ToList();
        return want;
    }

    void SyncWatchers(List<(string Path, bool Recursive)> want)
    {
        var wantKeys = new HashSet<string>(want.Select(w => w.Path + (w.Recursive ? "*" : "")), StringComparer.OrdinalIgnoreCase);
        foreach (var w in watchers.ToList())
        {
            var k = w.Path + (w.Recursive ? "*" : "");
            if (resyncNow || !wantKeys.Contains(k))
            {
                DisposeWatch(w);
                watchers.Remove(w);
            }
        }
        var have = new HashSet<string>(watchers.Select(w => w.Path + (w.Recursive ? "*" : "")), StringComparer.OrdinalIgnoreCase);
        foreach (var (path, recursive) in want)
        {
            if (have.Contains(path + (recursive ? "*" : ""))) continue;
            try
            {
                var fsw = new FileSystemWatcher(path)
                {
                    IncludeSubdirectories = recursive,
                    InternalBufferSize = 65536,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                };
                fsw.Created += OnCreated;
                fsw.Changed += OnChanged;
                fsw.Deleted += OnDeleted;
                fsw.Renamed += OnRenamed;
                fsw.Error += OnError;
                fsw.EnableRaisingEvents = true;
                watchers.Add(new Watch { Path = path, Recursive = recursive, Watcher = fsw });
            }
            catch (Exception e) { Log.Write($"ransomware shield: a folder could not be watched ({e.GetType().Name})"); }
        }
        watchedCount = watchers.Count;
    }

    static void DisposeWatch(Watch w)
    {
        try
        {
            if (w.Watcher is not null)
            {
                w.Watcher.EnableRaisingEvents = false;
                w.Watcher.Dispose();
            }
        }
        catch (Exception) { /* already gone */ }
    }

    void StopWatchers()
    {
        foreach (var w in watchers) DisposeWatch(w);
        watchers.Clear();
        watchedCount = 0;
        while (queue.TryDequeue(out _)) { }
        Interlocked.Exchange(ref queued, 0);
        window.Clear();
        noteFolders.Clear();
    }

    // ───────── decoy files ─────────

    static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

    void LoadCanaryFile()
    {
        if (canaries.Count > 0 || retired.Count > 0) return;   // already in memory
        var file = HardenStore.ReadJson<CanaryFile>("canaries.json");
        if (file is null) return;
        foreach (var c in file.Files ?? new List<CanaryRecord>())
        {
            if (string.IsNullOrEmpty(c.Path)) continue;
            if (!File.Exists(c.Path)) continue;          // gone while the monitor was not running: not an alarm, a new one is made
            if (Damaged(c)) { retired.Add(c); continue; }
            canaries[c.Path] = c;
        }
        foreach (var c in file.Retired ?? new List<CanaryRecord>())
            if (!string.IsNullOrEmpty(c.Path)) retired.Add(c);
        canaryCount = canaries.Count;
    }

    void SaveCanaries()
    {
        try
        {
            if (canaries.IsEmpty && retired.Count == 0) { HardenStore.DeleteFile("canaries.json"); return; }
            HardenStore.WriteJson("canaries.json", new CanaryFile { Files = canaries.Values.ToList(), Retired = new List<CanaryRecord>(retired) });
        }
        catch (Exception e) { Log.Write($"ransomware shield: the list of decoy files could not be saved ({e.GetType().Name})"); }
    }

    string canaryDetail = "";

    /// <summary>4.18: the decoy file was renamed to a longer name (report.docx → report.docx.locked) in its own folder: what encryption does.</summary>
    static bool RenamedOnward(string path)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            return Directory.EnumerateFiles(dir, System.IO.Path.GetFileName(path) + ".*").Any();
        }
        catch (Exception) { return false; }
    }

    // ───────── 4.18: where decoys go ─────────
    /// <summary>The folder SI Remote keeps in the root of each data drive for decoys only (sorted first, so programs that go through a drive meet it early).</summary>
    public const string VaultName = "!SIRemote-do-not-touch";
    const int VaultDecoys = 3, MaxDecoys = 150;

    static bool IsVault(string dir) => System.IO.Path.GetFileName(dir.TrimEnd('\\')).Equals(VaultName, StringComparison.OrdinalIgnoreCase);

    static string HowDamaged(CanaryRecord c)
    {
        try
        {
            var fi = new FileInfo(c.Path);
            if (!fi.Exists) return c.Path + " deleted or renamed";
            var at = fi.LastWriteTime.ToString("dd MMM HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            return fi.Length != c.Size ? $"{c.Path} changed ({c.Size} → {fi.Length} bytes, written {at})" : $"{c.Path} content changed (written {at})";
        }
        catch (Exception) { return c.Path; }
    }

    static bool Damaged(CanaryRecord c)
    {
        try
        {
            var fi = new FileInfo(c.Path);
            if (!fi.Exists) return true;
            if (fi.Length != c.Size) return true;
            if (fi.LastWriteTimeUtc.Ticks == c.Stamp) return false;
            var hash = Hex(SHA256.HashData(File.ReadAllBytes(c.Path)));
            if (hash == c.Hash)
            {
                c.Stamp = fi.LastWriteTimeUtc.Ticks;   // only touched, the content is the same
                return false;
            }
            return true;
        }
        catch (Exception) { return false; }   // busy or not readable right now: cannot tell, looked at again soon
    }

    void RemoveRetired()
    {
        foreach (var c in retired.ToList())
        {
            DeleteDecoy(c.Path);
        }
        if (retired.Count > 0)
        {
            retired.Clear();
            SaveCanaries();
        }
    }

    /// <summary>
    /// 4.16 (TSTALLY, 14 Dec 2026: the IDrive backup emptied C:\ProgramData\IDrive\LOGTEMP and deleted two decoys, a false alarm): no decoy file in a
    /// program's own data folder (ProgramData) or in any temporary, log, cache or dump folder, which programs empty by themselves. Those folders are
    /// still watched for a mass of changed files.
    /// </summary>
    static bool NoDecoyHere(string folder)
    {
        try
        {
            var pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData).TrimEnd('\\') + "\\";
            if ((folder.TrimEnd('\\') + "\\").StartsWith(pd, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var part in folder.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                var n = part.ToLowerInvariant();
                if (n is "temp" or "tmp" or "cache" or "caches" or "log" or "logs" or "logtemp" or "dump" or "dumps" or "dump_files" or "crashdumps") return true;
                if (n.StartsWith("temp", StringComparison.Ordinal) || n.StartsWith("tmp", StringComparison.Ordinal) || n.EndsWith("temp", StringComparison.Ordinal) || n.EndsWith("cache", StringComparison.Ordinal) || n.EndsWith("logs", StringComparison.Ordinal)) return true;
            }
        }
        catch (Exception) { /* keep the decoy */ }
        return false;
    }

    void PruneCanaries()
    {
        foreach (var c in canaries.Values.ToList())
        {
            var cdir = System.IO.Path.GetDirectoryName(c.Path) ?? "";
            var inside = trees.Any(t => string.Equals(t.TrimEnd('\\'), cdir, StringComparison.OrdinalIgnoreCase))   // 4.18: only in the tree's own folder, never deeper
                && !NoDecoyHere(System.IO.Path.GetDirectoryName(c.Path) ?? "");   // 4.16: decoys placed in such folders before are taken away (no alarm)
            if (inside) continue;
            DeleteDecoy(c.Path);
            canaries.TryRemove(c.Path, out _);
        }
        canaryCount = canaries.Count;
    }

    /// <summary>Deletes every decoy file (switched off). The record is deleted too.</summary>
    void RemoveCanaries()
    {
        foreach (var c in canaries.Values.ToList()) DeleteDecoy(c.Path);
        foreach (var c in retired) DeleteDecoy(c.Path);
        canaries.Clear();
        retired.Clear();
        canaryCount = 0;
        HardenStore.DeleteFile("canaries.json");
    }

    void DeleteDecoy(string path)
    {
        try
        {
            selfWrites[path] = Environment.TickCount64 + 10_000;
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (Exception) { /* left behind; the next switch-off or the uninstall tries again */ }
    }

    void SeedCanaries()
    {
        // 4.18: one decoy in the folder of each watched tree (never deeper, where people copy, move and rename their work) and three in the
        // decoy folder of each data drive; at most 150 in all
        foreach (var tree in trees)
        {
            try
            {
                if (canaries.Count >= MaxDecoys) break;
                var dir = tree.TrimEnd('\\');
                if (dir.Length <= 3 || NoDecoyHere(dir) || !Directory.Exists(dir)) continue;
                var want = IsVault(dir) ? VaultDecoys : 1;
                var have = canaries.Keys.Count(k => string.Equals(System.IO.Path.GetDirectoryName(k), dir, StringComparison.OrdinalIgnoreCase));
                for (var i = have; i < want && canaries.Count < MaxDecoys; i++) if (!WriteCanary(dir)) break;
            }
            catch (Exception e) { Log.Write($"ransomware shield: decoy files could not be placed in a folder ({e.GetType().Name})"); }
        }
        canaryCount = canaries.Count;
        SaveCanaries();
    }

    /// <summary>4.18: the decoy folder in the root of a data drive, made hidden when it is not there yet; null when it cannot be made.</summary>
    static string? Vault(string root)
    {
        try
        {
            var dir = System.IO.Path.Combine(root, VaultName);
            if (!Directory.Exists(dir))
            {
                var di = Directory.CreateDirectory(dir);
                di.Attributes |= FileAttributes.Hidden;
            }
            return dir;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The folder itself and, breadth first, folders up to three levels below it. Never system, hidden or linked folders, never program or sync folders.</summary>
    static List<string> PickFolders(string root, int max)
    {
        var result = new List<string>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        var visited = 0;
        while (queue.Count > 0 && result.Count < max && visited < 600)
        {
            var (dir, depth) = queue.Dequeue();
            visited++;
            result.Add(dir);
            if (depth >= 3) continue;
            try
            {
                var taken = 0;
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (taken >= 150) break;
                    var name = System.IO.Path.GetFileName(sub);
                    if (name.Length == 0 || name[0] == '$' || name[0] == '.') continue;
                    if (SkipCanaryFolder.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    FileAttributes attr;
                    try { attr = File.GetAttributes(sub); } catch (Exception) { continue; }
                    if ((attr & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                    taken++;
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch (Exception) { /* a folder that cannot be listed gets no deeper decoys */ }
        }
        return result;
    }

    bool WriteCanary(string folder)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var n = Interlocked.Increment(ref canarySeq) + canaries.Count;
            var kind = n % 3;
            var name = kind == 0 ? $"~$sirdoc-{n:D4}.docx" : kind == 1 ? $".sir-{n:D4}.xlsx" : $"~sirnote-{n:D4}.pdf";
            var path = System.IO.Path.Combine(folder, name);
            if (File.Exists(path) || canaries.ContainsKey(path)) continue;
            try
            {
                var data = RandomNumberGenerator.GetBytes(4096 + RandomNumberGenerator.GetInt32(0, 4096));
                if (kind != 2) { data[0] = 0x50; data[1] = 0x4B; data[2] = 0x03; data[3] = 0x04; }
                else
                {
                    var head = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n");
                    Array.Copy(head, data, head.Length);
                }
                selfWrites[path] = Environment.TickCount64 + 15_000;
                File.WriteAllBytes(path, data);
                File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.System);
                var fi = new FileInfo(path);
                canaries[path] = new CanaryRecord { Path = path, Size = data.Length, Hash = Hex(SHA256.HashData(data)), Stamp = fi.LastWriteTimeUtc.Ticks };
                return true;
            }
            catch (Exception) { return false; }   // no write access here: no decoy in this folder
        }
        return false;
    }

    /// <summary>Uninstall: deletes the decoy files and puts a lockdown back. Static, because the monitor is already stopped.</summary>
    public static void RemoveAllFromDisk()
    {
        try
        {
            var file = HardenStore.ReadJson<CanaryFile>("canaries.json");
            if (file is not null)
            {
                var all = new List<CanaryRecord>();
                all.AddRange(file.Files ?? new List<CanaryRecord>());
                all.AddRange(file.Retired ?? new List<CanaryRecord>());
                var removed = 0;
                foreach (var c in all)
                {
                    try
                    {
                        if (string.IsNullOrEmpty(c.Path) || !File.Exists(c.Path)) continue;
                        File.SetAttributes(c.Path, FileAttributes.Normal);
                        File.Delete(c.Path);
                        removed++;
                    }
                    catch (Exception) { /* left behind */ }
                }
                Log.Write($"clean-up: {removed} decoy files removed");
            }
        }
        catch (Exception e) { Log.Write($"clean-up: decoy files could not be removed ({e.GetType().Name}: {e.Message})"); }
        RansomLockdown.Undo();
    }

    // ───────── the alarm ─────────

    /// <summary>Raises one alarm and reacts by mode. False when it was held back (one real alarm per two minutes).</summary>
    bool RaiseAlarm(string cause, int files, bool test)
    {
        var s = Snapshot();
        if (!test)
        {
            lock (gate)
            {
                if (DateTime.UtcNow - lastAlarmAt < TimeSpan.FromMinutes(HoldOffMinutes)) return false;
                lastAlarmAt = DateTime.UtcNow;
            }
        }

        var sessions = new List<Native.WtsSession>();
        var suspects = new List<Suspect>();
        if (!test)
        {
            try { sessions = Native.Sessions(); } catch (Exception) { sessions = new List<Native.WtsSession>(); }
            try { suspects = FindSuspects(sessions); if (cause == "canary") suspects.RemoveAll(x => DecoySafe(x.Name)); }   // 4.16
            catch (Exception e) { Log.Write($"ransomware shield: the writing programs could not be found ({e.GetType().Name})"); }
        }

        string text;
        if (test)
        {
            text = "This is a test of the ransomware shield. Nothing was stopped or signed out.";
        }
        else
        {
            var head = cause == "canary"
                ? "Possible ransomware: protected decoy files were changed, renamed to a new ending or deleted together, which ordinary work does not do" + (canaryDetail.Length > 0 ? " (" + canaryDetail + ")." : ".")
                  + " Check the server now: open the folders named and look for files with strange endings or ransom notes (readme, how_to_decrypt)."
                : "Possible ransomware: about " + files + " files were changed within 10 seconds.";
            var who = "";
            if (suspects.Count > 0)
            {
                var people = suspects.Select(x => Offenders.Clean(x.User, 40)).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var programs = suspects.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                who = " The writing comes from " + string.Join(", ", programs) + (people.Count > 0 ? " of " + string.Join(" and ", people) : "") + ".";
            }
            else who = " SI Remote could not tell which program is responsible.";
            string actions;
            if (s.Mode == "alert") actions = " Nothing was stopped (alert only).";
            else actions = Respond(s.Mode, suspects, sessions);
            text = head + who + actions;
        }

        var mark = new RansomMark { At = HardenStore.Now(), Text = text };
        lock (gate)
        {
            if (!test)
            {
                settings.Alarm = mark;
                settings.Last = mark;
                settings.Since = mark.At;
            }
            AddEventLocked(test ? "test" : "alarm", text);
            SaveLocked();
        }
        if (!test) StateNow = "alarm";
        try { ctx.Alerts.Raise("ransomware", text, TimeSpan.FromMinutes(HoldOffMinutes)); }
        catch (Exception e) { Log.Write($"ransomware shield: the alert could not be queued ({e.GetType().Name})"); }
        try { ctx.Enforcer.Event("SI Remote", "Ransomware shield", test ? "Test" : "Alarm", text); }
        catch (Exception) { /* the shield's own list has it */ }
        NoticeAdmins(text);
        Log.Write("ransomware shield: " + (test ? "test alarm sent" : "alarm raised (" + cause + ")"));
        return true;
    }

    /// <summary>The reaction for the modes stop and lockdown. Administrators, the SI Remote service and Windows are never touched. Returns the sentences for the alert.</summary>
    string Respond(string mode, List<Suspect> suspects, List<Native.WtsSession> sessions)
    {
        var killed = new List<string>();
        var signedOut = new List<string>();
        var blocked = 0;
        var left = false;
        var sessionsToEnd = new List<Native.WtsSession>();

        foreach (var sus in suspects)
        {
            var ws = sessions.FirstOrDefault(x => x.Id == sus.SessionId);
            if (ws is null || IsProtected(ws)) { left = true; continue; }
            if (KillSuspect(sus) && !killed.Contains(sus.Name, StringComparer.OrdinalIgnoreCase)) killed.Add(sus.Name);
            if (!sessionsToEnd.Any(x => x.Id == ws.Id)) sessionsToEnd.Add(ws);
        }

        foreach (var ws in sessionsToEnd)
        {
            var address = ClientAddress(ws);
            var person = Offenders.Clean(ws.User, 40);
            if (SessionTools.LogOff(ws.Id) && !signedOut.Contains(person, StringComparer.OrdinalIgnoreCase)) signedOut.Add(person);
            if (address.Length > 0)
            {
                var (ok, _) = BadIps.Add(ctx, address, 1440, "SI Remote", "Ransomware shield: blocked for 24 hours after a possible attack", ws.User);
                if (ok) blocked++;
            }
        }

        var sb = new System.Text.StringBuilder();
        if (killed.Count > 0) sb.Append(" Stopped ").Append(string.Join(", ", killed)).Append('.');
        if (signedOut.Count > 0) sb.Append(" Signed out ").Append(string.Join(" and ", signedOut)).Append('.');
        if (blocked > 0) sb.Append(blocked == 1 ? " Blocked that address for 24 hours." : " Blocked " + blocked + " addresses for 24 hours.");
        if (left) sb.Append(" A program under an administrator account was left alone.");
        if (killed.Count == 0 && signedOut.Count == 0 && !left) sb.Append(" Nothing was stopped.");

        if (mode == "lockdown")
        {
            var others = 0;
            foreach (var ws in sessions)
            {
                if (IsProtected(ws) || sessionsToEnd.Any(x => x.Id == ws.Id)) continue;
                if (SessionTools.LogOff(ws.Id)) others++;
            }
            if (others > 0) sb.Append(others == 1 ? " Signed out 1 other person." : " Signed out " + others + " other people.");
            var shares = 0;
            try { shares = RansomLockdown.Apply(); }
            catch (Exception e) { Log.Write($"ransomware shield: lockdown of shared folders failed ({e.GetType().Name})"); }
            sb.Append(shares > 0
                ? " " + shares + " shared " + (shares == 1 ? "folder is" : "folders are") + " being made read-only until you press Clear."
                : " No shared folder was changed.");
        }
        return sb.ToString();
    }

    /// <summary>Never touched automatically: administrators (or people not known yet), session 0, and sessions without a user.</summary>
    static bool IsProtected(Native.WtsSession ws)
    {
        if (ws.Id < 1 || string.IsNullOrEmpty(ws.User)) return true;
        return Identity.IsAdministrator(ws.Domain, ws.User);   // true for an administrator and for "not known"
    }

    bool KillSuspect(Suspect sus)
    {
        try
        {
            if (sus.Pid <= 4 || sus.Pid == Environment.ProcessId || IsSafeName(sus.Name)) return false;
            using var p = Process.GetProcessById(sus.Pid);
            if (p.SessionId != sus.SessionId || p.SessionId == 0) return false;
            if (sus.StartTicks != 0)
            {
                long started = 0;
                try { started = p.StartTime.Ticks; } catch (Exception) { started = 0; }
                if (started != sus.StartTicks) return false;   // another program has taken the number since
            }
            p.Kill(true);
            Log.Write("ransomware shield: a program was stopped");
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"ransomware shield: a program could not be stopped ({e.GetType().Name})");
            return false;
        }
    }

    static bool IsSafeName(string name)
    {
        var n = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
        return SafeNames.Contains(n) || n.StartsWith("SIRemote", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The outside address a person connected from, when it is known for certain: the address of the session, or the one connection the direct link accepted when they signed in.</summary>
    string ClientAddress(Native.WtsSession ws)
    {
        try
        {
            var (via, address) = SessionOrigin.Of(ctx.Store, ws.Id, ws.User);
            if (via == "direct") return Offenders.Address(address) ?? "";
            if (ws.LogonTime is not DateTime logon) return "";
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in DirectStore.LoadEvents())
            {
                if (e.Kind != "ok" || !DateTimeOffset.TryParse(e.At, out var at)) continue;
                if (Math.Abs((at.LocalDateTime - logon).TotalSeconds) > 45) continue;
                var a = Offenders.Address(e.Addr);
                if (a is not null) found.Add(a);
                else found.Add("?");
            }
            return found.Count == 1 && !found.Contains("?") ? found.First() : "";
        }
        catch (Exception) { return ""; }
    }

    void NoticeAdmins(string text)
    {
        try
        {
            var shortText = text.Length > 250 ? text.Substring(0, 250) : text;
            foreach (var ws in Native.Sessions())
            {
                if (ws.Id < 1 || ws.State != Native.ConnectState.Active) continue;
                if (Identity.AdminIfKnown(ws.Domain, ws.User) != true) continue;
                try { Workspace.Notices.Info(ws.Id, "Ransomware shield", shortText); }
                catch (Exception) { /* no window for this person */ }
            }
        }
        catch (Exception) { /* the alert and the list have it */ }
    }

    // ───────── who is writing ─────────

    List<Suspect> FindSuspects(List<Native.WtsSession> sessions)
    {
        var first = SampleIo();
        Thread.Sleep(3000);
        var second = SampleIo();
        ulong total = 0;
        var rows = new List<Suspect>();
        foreach (var kv in second)
        {
            if (!first.TryGetValue(kv.Key, out var before) || before.Start != kv.Value.Start) continue;
            if (kv.Value.Write < before.Write) continue;
            var delta = kv.Value.Write - before.Write;
            total += delta;
            if (delta == 0 || kv.Key == Environment.ProcessId || IsSafeName(kv.Value.Name)) continue;
            rows.Add(new Suspect { Pid = kv.Key, Name = kv.Value.Name, SessionId = kv.Value.Session, StartTicks = kv.Value.Start, Bytes = delta });
        }
        var picked = new List<Suspect>();
        if (total < (ulong)SafeBytes) return picked;
        rows.Sort((x, y) => y.Bytes.CompareTo(x.Bytes));
        ulong sum = 0;
        foreach (var r in rows)
        {
            if (r.Bytes < 262_144) break;
            picked.Add(r);
            sum += r.Bytes;
            if (sum * 10UL >= total * 6UL || picked.Count >= 5) break;
        }
        if (sum * 10UL < total * 6UL) return new List<Suspect>();   // the writing is spread out: nobody is named
        foreach (var r in picked)
        {
            var ws = sessions.FirstOrDefault(x => x.Id == r.SessionId);
            r.User = ws?.User ?? "";
        }
        return picked;
    }

    static Dictionary<int, IoRow> SampleIo()
    {
        var map = new Dictionary<int, IoRow>();
        Process[] all;
        try { all = Process.GetProcesses(); }
        catch (Exception) { return map; }
        foreach (var p in all)
        {
            try
            {
                if (p.SessionId == 0) continue;
                var handle = OpenProcess(0x1000, false, p.Id);   // PROCESS_QUERY_LIMITED_INFORMATION
                if (handle == IntPtr.Zero) continue;
                try
                {
                    if (!GetProcessIoCounters(handle, out var io)) continue;
                    long start = 0;
                    try { start = p.StartTime.Ticks; } catch (Exception) { start = 0; }
                    map[p.Id] = new IoRow { Name = p.ProcessName, Session = p.SessionId, Start = start, Write = io.WriteTransferCount };
                }
                finally { CloseHandle(handle); }
            }
            catch (Exception) { /* a process that ended or cannot be opened is not counted */ }
            finally { p.Dispose(); }
        }
        return map;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
}

/// <summary>One shared folder that a lockdown made read-only, in <c>harden\lockdown.json</c>.</summary>
internal sealed class LockdownShare
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public int Rights { get; set; }
    public bool Applied { get; set; }
}

internal sealed class LockdownRecord
{
    public string At { get; set; } = "";
    public List<LockdownShare> Shares { get; set; } = new();
}

/// <summary>
/// Lockdown (mode "lockdown"): every shared folder of this server gets an ACL entry that denies writing for Everyone, recorded in <c>harden\lockdown.json</c>
/// before it is made, so that Clear (or switching the shield off, or the uninstall) removes exactly that entry. Windows, Program Files, ProgramData and the
/// SI Remote folders, and anything that holds them, are never changed. Administrative shares (names ending in $) are left alone.
/// </summary>
internal static class RansomLockdown
{
    const FileSystemRights DenyRights =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.WriteAttributes | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.Delete;
    const string FileName = "lockdown.json";
    static readonly object Gate = new();

    /// <summary>The shares to make read-only are recorded here, then the change runs in the background (a big folder takes a while). Returns how many.</summary>
    public static int Apply()
    {
        List<LockdownShare> todo;
        lock (Gate)
        {
            var record = HardenStore.ReadJson<LockdownRecord>(FileName) ?? new LockdownRecord();
            record.Shares ??= new List<LockdownShare>();
            if (record.At.Length == 0) record.At = HardenStore.Now();
            foreach (var (name, path) in ListShares())
            {
                if (record.Shares.Any(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
                if (record.Shares.Count >= 40) break;
                record.Shares.Add(new LockdownShare { Name = name, Path = path, Rights = (int)DenyRights, Applied = false });
            }
            HardenStore.WriteJson(FileName, record);   // written before anything is changed
            todo = record.Shares.Where(x => !x.Applied).ToList();
        }
        if (todo.Count > 0) _ = Task.Run(() => ApplyAll());
        return todo.Count;
    }

    static void ApplyAll()
    {
        try
        {
            LockdownRecord? record;
            lock (Gate) record = HardenStore.ReadJson<LockdownRecord>(FileName);
            if (record is null) return;
            foreach (var share in record.Shares.Where(x => !x.Applied).ToList())
            {
                try
                {
                    var di = new DirectoryInfo(share.Path);
                    if (!di.Exists) continue;
                    var sec = FileSystemAclExtensions.GetAccessControl(di);
                    sec.AddAccessRule(Rule((FileSystemRights)share.Rights));
                    FileSystemAclExtensions.SetAccessControl(di, sec);
                    var withdrawn = false;
                    lock (Gate)
                    {
                        var current = HardenStore.ReadJson<LockdownRecord>(FileName);
                        if (current is not null)
                        {
                            var mine = current.Shares.FirstOrDefault(x => string.Equals(x.Path, share.Path, StringComparison.OrdinalIgnoreCase));
                            if (mine is not null) mine.Applied = true;
                            else withdrawn = true;
                            HardenStore.WriteJson(FileName, current);
                        }
                        else withdrawn = true;   // Clear (or switching off) took the record away while this ran: take this entry back too
                    }
                    if (withdrawn)
                    {
                        var back = FileSystemAclExtensions.GetAccessControl(di);
                        back.RemoveAccessRuleSpecific(Rule((FileSystemRights)share.Rights));
                        FileSystemAclExtensions.SetAccessControl(di, back);
                        continue;
                    }
                    Log.Write("ransomware shield: a shared folder was made read-only");
                }
                catch (Exception e) { Log.Write($"ransomware shield: a shared folder could not be made read-only ({e.GetType().Name})"); }
            }
        }
        catch (Exception e) { Log.Write($"ransomware shield: lockdown failed ({e.GetType().Name})"); }
    }

    /// <summary>Removes exactly the entries a lockdown added. Returns how many folders were put back. Never throws.</summary>
    public static int Undo()
    {
        var restored = 0;
        try
        {
            LockdownRecord? record;
            lock (Gate) record = HardenStore.ReadJson<LockdownRecord>(FileName);
            if (record is null) return 0;
            var failed = false;
            foreach (var share in record.Shares)
            {
                try
                {
                    var di = new DirectoryInfo(share.Path);
                    if (!di.Exists) continue;
                    var sec = FileSystemAclExtensions.GetAccessControl(di);
                    sec.RemoveAccessRuleSpecific(Rule((FileSystemRights)share.Rights));
                    FileSystemAclExtensions.SetAccessControl(di, sec);
                    restored++;
                }
                catch (Exception e)
                {
                    failed = true;
                    Log.Write($"ransomware shield: a shared folder could not be made writable again ({e.GetType().Name}); remove the Deny entry for Everyone from {share.Path} by hand");
                }
            }
            if (!failed) lock (Gate) HardenStore.DeleteFile(FileName);
            if (restored > 0) Log.Write($"ransomware shield: {restored} shared folder(s) can be written to again");
        }
        catch (Exception e) { Log.Write($"ransomware shield: the lockdown could not be undone ({e.GetType().Name})"); }
        return restored;
    }

    static FileSystemAccessRule Rule(FileSystemRights rights) =>
        new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Deny);

    // ───────── the shares of this server ─────────

    static List<(string Name, string Path)> ListShares()
    {
        var list = new List<(string Name, string Path)>();
        var keep = new List<string>();
        void Protect(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            keep.Add(dir.TrimEnd('\\').ToLowerInvariant());
        }
        Protect(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Protect(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Protect(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Protect(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        Protect(Environment.GetFolderPath(Environment.SpecialFolder.System));
        Protect(ServerConfig.InstallDir);
        Protect(ServerConfig.DataDir);

        IntPtr buffer = IntPtr.Zero;
        try
        {
            int resume = 0;
            var rc = NetShareEnum(null, 2, out buffer, -1, out var read, out _, ref resume);
            if (rc != 0 && rc != 234) return list;
            var size = Marshal.SizeOf<ShareInfo2>();
            for (var i = 0; i < read; i++)
            {
                var info = Marshal.PtrToStructure<ShareInfo2>(buffer + i * size);
                var name = info.Name ?? "";
                var path = (info.Path ?? "").Trim();
                if ((info.Type & 0x0FFFFFFF) != 0) continue;            // disk shares only (not printers, pipes)
                if (name.Length == 0 || name.EndsWith("$", StringComparison.Ordinal)) continue;
                if (path.Length < 3 || !Directory.Exists(path)) continue;
                var low = path.TrimEnd('\\').ToLowerInvariant();
                var unsafeShare = false;
                foreach (var k in keep)
                {
                    // the share is, holds, or lies inside a folder that must stay as it is
                    if (low == k || low.StartsWith(k + "\\", StringComparison.Ordinal) || k.StartsWith(low + "\\", StringComparison.Ordinal)) { unsafeShare = true; break; }
                }
                var systemRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "";
                if (systemRoot.Length > 0 && string.Equals(path.TrimEnd('\\'), systemRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) unsafeShare = true;
                if (unsafeShare) continue;
                list.Add((name, path));
            }
        }
        catch (Exception e) { Log.Write($"ransomware shield: the shared folders could not be listed ({e.GetType().Name})"); }
        finally
        {
            if (buffer != IntPtr.Zero) NetApiBufferFree(buffer);
        }
        return list;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShareInfo2
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? Name;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Remark;
        public uint Permissions;
        public uint MaxUses;
        public uint CurrentUses;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Path;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Password;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetShareEnum(string? serverName, int level, out IntPtr buffer, int preferredMaximumLength, out int entriesRead, out int totalEntries, ref int resumeHandle);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    static extern int NetApiBufferFree(IntPtr buffer);
}
