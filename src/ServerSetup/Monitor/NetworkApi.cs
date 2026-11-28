using System.Collections.Specialized;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SIRemote.Monitor;

/// <summary>
/// Serves the Network page: a list of every device on the office network, even PCs without SI Remote. It runs a quiet
/// scan 20 seconds after start, then every 5 minutes and on demand, keeps the list in <c>&lt;DataDir&gt;\network.json</c>
/// and answers GET /api/network, GET /api/network.csv and POST /api/network. See docs/CONTRACT-1.6-api.md §2.2.
/// </summary>
internal sealed class NetworkApi : IApiModule, IBackground
{
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(15);
    static readonly TimeSpan NewWindow = TimeSpan.FromHours(24);
    static readonly TimeSpan KeepFor = TimeSpan.FromDays(365);

    readonly MonitorContext ctx;
    readonly NetworkScanner scanner = new();
    readonly string storePath;
    readonly object gate = new();        // guards the in-memory list and the file
    readonly object scanSync = new();    // guards the "one scan at a time" task

    NetStore store;
    volatile bool scanning;
    Task current = Task.CompletedTask;
    CancellationTokenSource? scanCts;    // cancels the running scan when the page is switched off (guarded by scanSync)
    bool? lastOn;                         // what the switch was at the last check (only the background loop uses it)
    DateTime lastScanStart = DateTime.MinValue;
    CancellationToken stopToken = CancellationToken.None;

    public NetworkApi(MonitorContext ctx)
    {
        this.ctx = ctx;
        storePath = Path.Combine(ServerConfig.DataDir, "network.json");
        NetStore? loaded = null;
        try { if (File.Exists(storePath)) loaded = JsonSerializer.Deserialize<NetStore>(File.ReadAllText(storePath), Web); }
        catch (Exception e) { Log.Write($"could not read network.json: {e.Message}"); }
        store = loaded ?? new NetStore();
        store.Devices ??= new List<NetDevice>();
        // Make sure times read back from the file are local-kind, so the API always serialises them with an offset.
        foreach (var d in store.Devices)
        {
            d.FirstSeen = DateTime.SpecifyKind(d.FirstSeen, DateTimeKind.Local);
            d.LastSeen = DateTime.SpecifyKind(d.LastSeen, DateTimeKind.Local);
        }
        if (store.ScannedAt is { } sa) store.ScannedAt = DateTime.SpecifyKind(sa, DateTimeKind.Local);
    }

    // ───────── background scanning ─────────

    public void Start(CancellationToken stop)
    {
        stopToken = stop;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(20), stop); }
            catch (OperationCanceledException) { return; }
            while (!stop.IsCancellationRequested)
            {
                try { CheckSwitch(); } catch { /* a failed scan leaves the old list in place */ }
                try { await Task.Delay(TimeSpan.FromSeconds(5), stop); }
                catch (OperationCanceledException) { break; }
            }
        }, stop);
    }

    /// <summary>1.9: the Network page is off unless the main administrator switched it on (Policy.Security.ShowNetwork).</summary>
    bool Enabled() => ctx.Enforcer.Snapshot().Security.ShowNetwork;

    /// <summary>Runs every 5 seconds. Does nothing while the page is off; when it goes off, cancels the scan and deletes the stored list; when it is on, scans every 5 minutes.</summary>
    void CheckSwitch()
    {
        if (!Enabled())
        {
            if (lastOn != false) SwitchedOff();
            lastOn = false;
            return;
        }
        lastOn = true;
        if (DateTime.Now - lastScanStart < TimeSpan.FromMinutes(5)) return;
        lastScanStart = DateTime.Now;
        _ = StartOrJoinScan();   // not awaited: the loop must keep watching the switch while a scan runs
    }

    /// <summary>Stops a running scan and removes everything stored about the office network.</summary>
    void SwitchedOff()
    {
        lock (scanSync)
        {
            try { scanCts?.Cancel(); } catch (Exception) { }
        }
        lastScanStart = DateTime.MinValue;
        lock (gate)
        {
            store = new NetStore();
            try
            {
                if (File.Exists(storePath)) File.Delete(storePath);
                if (File.Exists(storePath + ".tmp")) File.Delete(storePath + ".tmp");
            }
            catch (Exception e) { Log.Write($"could not delete network.json: {e.Message}"); }
        }
    }

    /// <summary>Returns the current scan if one is running, otherwise starts a new one. Only ever one scan at a time.</summary>
    Task StartOrJoinScan()
    {
        lock (scanSync)
        {
            if (current.IsCompleted)
            {
                try { scanCts?.Dispose(); } catch (Exception) { }
                scanCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                var token = scanCts.Token;
                current = Task.Run(() => ScanOnceAsync(token));
            }
            return current;
        }
    }

    async Task ScanOnceAsync(CancellationToken ct)
    {
        scanning = true;
        try
        {
            var result = await scanner.ScanAsync(ct);
            Merge(result);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Write($"network scan failed: {e.Message}"); }
        finally { scanning = false; }
    }

    /// <summary>Waits (up to 25 s) for the running scan, or starts one and waits for it.</summary>
    void WaitForScan()
    {
        var t = StartOrJoinScan();
        try { t.Wait(TimeSpan.FromSeconds(25)); } catch { }
    }

    void Merge(ScanResult result)
    {
        var now = DateTime.Now;
        lock (gate)
        {
            if (!Enabled()) return;   // switched off while the scan ran: keep nothing
            var first = !store.Baselined;
            foreach (var d in result.Devices)
            {
                var dev = store.Devices.FirstOrDefault(x => x.Id == d.Id);
                if (dev is null)
                {
                    dev = new NetDevice { Id = d.Id, FirstSeen = now, Known = first };
                    store.Devices.Add(dev);
                }
                dev.Mac = d.Mac; dev.Ip = d.Ip; dev.Type = d.Type; dev.Maker = d.Maker; dev.Si = d.Si;
                if (d.Name.Length > 0 && d.Name != "Unknown device")
                {
                    dev.Name = d.Name;
                    dev.Sub = d.Sub;
                    if (!dev.Names.Contains(d.Name))
                    {
                        dev.Names.Add(d.Name);
                        if (dev.Names.Count > 5) dev.Names.RemoveAt(0);
                    }
                }
                else if (dev.Name.Length == 0 || dev.Name == "Unknown device")
                {
                    dev.Name = "Unknown device";
                    dev.Sub = "No name";
                }
                dev.LastSeen = now;
            }
            // The first scan sets the baseline (everything it finds counts as known). A scan that found only this server (the network was
            // not ready yet, or nothing else answers) does not end the baseline, so the next scan counts as the first and the office is not
            // flagged "new" device by device a few minutes later.
            if (result.Devices.Count >= 2) store.Baselined = true;
            if (result.Subnet.Length > 0) store.Subnet = result.Subnet;
            store.ScannedAt = now;
            store.Devices.RemoveAll(x => now - x.LastSeen > KeepFor);
            Persist();
        }
    }

    void Persist()
    {
        if (!Enabled()) return;
        try
        {
            File.WriteAllText(storePath + ".tmp", JsonSerializer.Serialize(store, Web));
            File.Move(storePath + ".tmp", storePath, true);
        }
        catch (Exception e) { Log.Write($"could not write network.json: {e.Message}"); }
    }

    // ───────── HTTP ─────────

    public bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply)
    {
        reply = null!;
        if (path != "/api/network" && path != "/api/network.csv") return false;
        if (!(method == "GET" || (method == "POST" && path == "/api/network"))) return false;
        // 1.9: only the main administrator, and only while the page is switched on. Nothing is read or scanned otherwise.
        if (!who.Main) { reply = MonitorContext.Error("Only the main administrator can see this.", 403); return true; }
        if (!Enabled()) { reply = MonitorContext.Error("The Network page is switched off.", 403); return true; }
        switch (path)
        {
            case "/api/network":
                if (method == "GET") { reply = GetReply(); return true; }
                if (method == "POST") { reply = Post(body); return true; }
                return false;
            case "/api/network.csv":
                if (method == "GET") { reply = CsvReply(); return true; }
                return false;
            default:
                return false;
        }
    }

    MonitorReply Post(string body)
    {
        var p = MonitorContext.Read<NetPost>(body);
        var action = p?.Action ?? "";
        var id = p?.Id;
        switch (action)
        {
            case "scan":
                WaitForScan();
                return GetReply();
            case "known":
                if (string.IsNullOrEmpty(id)) return MonitorContext.Error("No device was chosen.");
                SetKnown(id);
                return GetReply();
            case "forget":
                if (string.IsNullOrEmpty(id)) return MonitorContext.Error("No device was chosen.");
                Forget(id);
                return GetReply();
            default:
                return MonitorContext.Error("That is not something this page can do.");
        }
    }

    MonitorReply GetReply()
    {
        var now = DateTime.Now;
        object payload;
        lock (gate)
        {
            var devices = store.Devices
                .OrderBy(d => Rank(d.Type))
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d => new
                {
                    id = d.Id,
                    name = d.Name,
                    sub = d.Sub,
                    ip = d.Ip,
                    mac = d.Mac,
                    type = d.Type,
                    maker = d.Maker,
                    first = d.FirstSeen,
                    last = d.LastSeen,
                    online = now - d.LastSeen < OnlineWindow,
                    si = d.Si,
                    isNew = !d.Known && now - d.FirstSeen < NewWindow,
                    known = d.Known,
                })
                .ToList();
            payload = new { subnet = store.Subnet, scannedAt = store.ScannedAt, scanning, devices };
        }
        return MonitorContext.JsonReply(payload);
    }

    MonitorReply CsvReply()
    {
        var now = DateTime.Now;
        var sb = new StringBuilder("﻿");   // UTF-8 BOM so Excel reads it as UTF-8
        sb.Append(Csv("Name", "Type", "Address", "MAC", "Maker", "First seen", "Last seen", "Online"));
        lock (gate)
        {
            foreach (var d in store.Devices
                         .OrderBy(d => Rank(d.Type))
                         .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                sb.Append(Csv(d.Name, TypeLabel(d.Type), d.Ip, d.Mac, d.Maker,
                    d.FirstSeen, d.LastSeen, now - d.LastSeen < OnlineWindow ? "Yes" : "No"));
        }
        var label = Safe(ctx.Config.Label);
        return new MonitorReply(200, MonitorReply.CsvType, sb.ToString(),
            $"attachment; filename=\"{label}-network-{DateTime.Today:yyyyMMdd}.csv\"");
    }

    void SetKnown(string id)
    {
        var key = NormId(id);
        lock (gate)
        {
            var dev = store.Devices.FirstOrDefault(x => x.Id == key);
            if (dev is not null) { dev.Known = true; Persist(); }
        }
    }

    void Forget(string id)
    {
        var key = NormId(id);
        lock (gate)
        {
            if (store.Devices.RemoveAll(x => x.Id == key) > 0) Persist();
        }
    }

    // ───────── CSV helpers (same shape as MonitorService.Csv / .Safe, kept private to this module) ─────────

    static string Csv(params object?[] cells) => string.Join(",", cells.Select(c =>
    {
        var v = c switch
        {
            DateTime t => t == default ? "" : t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            _ => Convert.ToString(c, CultureInfo.InvariantCulture) ?? "",
        };
        if (v.Length > 0 && "=+-@".Contains(v[0])) v = "'" + v;   // keep Excel from running formulas
        return v.Contains(',') || v.Contains('"') || v.Contains('\n') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    })) + "\r\n";

    static string Safe(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-';
            sb.Append(ok ? c : '-');
        }
        return sb.ToString();
    }

    static string TypeLabel(string t) => t switch
    {
        "pc" => "PC",
        "server" => "Server",
        "router" => "Router",
        "printer" => "Printer",
        "camera" => "Camera",
        "phone" => "Phone",
        _ => "Unknown",
    };

    static int Rank(string t) => t switch { "server" => 0, "router" => 1, _ => 2 };

    static string NormId(string s)
    {
        var sb = new StringBuilder(12);
        foreach (var ch in s)
        {
            var c = char.ToLowerInvariant(ch);
            if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')) sb.Append(c);
        }
        return sb.ToString();
    }

    sealed record NetPost(string? Action, string? Id);
}

/// <summary>What <c>network.json</c> holds. Serialised with web (camelCase) options; tolerant of a missing or corrupt file.</summary>
internal sealed class NetStore
{
    public bool Baselined { get; set; }
    public string Subnet { get; set; } = "";
    public DateTime? ScannedAt { get; set; }
    public List<NetDevice> Devices { get; set; } = new();
}

/// <summary>One remembered device, keyed by its MAC.</summary>
internal sealed class NetDevice
{
    public string Id { get; set; } = "";       // MAC without separators, lower case
    public string Mac { get; set; } = "";       // display form B0:7B:25:90:4C:E1
    public string Ip { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sub { get; set; } = "";
    public string Type { get; set; } = "unknown";
    public string Maker { get; set; } = "";
    public string Si { get; set; } = "";
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
    public bool Known { get; set; }
    public List<string> Names { get; set; } = new();   // recent names seen for this device
}
