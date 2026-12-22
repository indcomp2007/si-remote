using System.Collections.Specialized;
using System.Text.Json;

namespace SIRemote.Monitor;

/// <summary>One group of dashboard API routes (network, accounts, security …). Return true, with <paramref name="reply"/> set, when the route belongs to this module.</summary>
internal interface IApiModule
{
    bool Handle(string method, string path, NameValueCollection query, string body, Caller who, out MonitorReply reply);
}

/// <summary>Something that works in the background while the monitor runs (scanning, watching). Start must return quickly and must stop when <c>stop</c> is cancelled.</summary>
internal interface IBackground
{
    void Start(CancellationToken stop);
}

/// <summary>One thing the admins should hear about. The heartbeat carries it to the SI Remote service, which sends the e-mail.</summary>
internal sealed record Alert(string Id, string Kind, string Text, long At, List<string>? Lines = null);   // 2.9: Lines = the details of the daily e-mail

/// <summary>
/// Collects alerts until the next report. Kinds: port-open, direct-signin, failed-signins, link-down (each has a switch in Security → "E-mail the admins when"),
/// emergency-open and emergency-end (sent when the admin asked for it in the emergency dialog).
/// </summary>
internal sealed class AlertQueue
{
    readonly object gate = new();
    readonly List<Alert> items = new();
    readonly Dictionary<string, DateTime> lastRaised = new();
    readonly Func<MailKinds> switches;

    public AlertQueue(Func<MailKinds> switches) { this.switches = switches; }

    public bool Pending { get { lock (gate) return items.Count > 0; } }
    static readonly HashSet<string> DigestKinds = new(StringComparer.Ordinal) { "brute", "failed-signins", "exposed", "direct-attack" };

    /// <summary>Queues an alert unless its e-mail switch is off or the same alert was raised within <paramref name="holdOff"/> (one hour by default).</summary>
    public void Raise(string kind, string text, TimeSpan? holdOff = null, List<string>? lines = null)
    {
        try
        {
            var m = switches();
            var on = kind switch
            {
                "port-open" => m.M1,
                "direct-signin" => m.M2,
                "failed-signins" => m.M3,
                "link-down" => m.M4,
                _ => true,       // emergency-open, emergency-end
            };
            if (!on) return;
        }
        catch { /* a broken switch must never lose an alert */ }
        // 2.9: wrong passwords, blocked addresses and failed sign-ins are no longer e-mailed one by one: they go into one e-mail a day (BruteGuard.DigestTick)
        if (DigestKinds.Contains(kind)) { try { BruteGuard.DigestAdd(kind, text); } catch { /* never lose the caller */ } return; }
        lock (gate)
        {
            var key = kind + "|" + text;
            var now = DateTime.UtcNow;
            if (lastRaised.TryGetValue(key, out var at) && now - at < (holdOff ?? TimeSpan.FromHours(1))) return;
            lastRaised[key] = now;
            foreach (var old in lastRaised.Where(p => now - p.Value > TimeSpan.FromHours(6)).Select(p => p.Key).ToList()) lastRaised.Remove(old);
            var id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
            items.Add(new Alert(id, kind, text.Length > 900 ? text[..900] : text,   /* 4.10: was 300 */ DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                lines?.Select(l => l.Length > 240 ? l[..240] : l).Take(60).ToList()));
            if (items.Count > 40) items.RemoveAt(0);
        }
    }

    /// <summary>Takes up to <paramref name="max"/> alerts out of the queue. Give them back with <see cref="Return"/> when the report failed.</summary>
    public List<Alert> Drain(int max = 5)
    {
        lock (gate)
        {
            var take = items.Take(max).ToList();
            items.RemoveRange(0, take.Count);
            return take;
        }
    }

    public void Return(List<Alert> alerts)
    {
        lock (gate) { items.InsertRange(0, alerts); if (items.Count > 40) items.RemoveRange(40, items.Count - 40); }
    }
}

/// <summary>What every API module and background worker of the monitor shares.</summary>
internal sealed class MonitorContext
{
    public MonitorContext(ServerConfig config, Store store, Enforcer enforcer, Agent agent, Func<Snapshot?> latest)
    {
        Config = config; Store = store; Enforcer = enforcer; Agent = agent; Latest = latest;
        Alerts = new AlertQueue(() => enforcer.Snapshot().Security.Mail);
    }

    public ServerConfig Config { get; }
    public Store Store { get; }
    public Enforcer Enforcer { get; }
    public Agent Agent { get; }
    /// <summary>The most recent 30-second sample (null until the first one).</summary>
    public Func<Snapshot?> Latest { get; }
    public AlertQueue Alerts { get; }

    /// <summary>Written by SecurityApi, read by the heartbeat and /api/live: open | allowlist | closed | pending.</summary>
    public volatile string PortState = "open";
    /// <summary>Written by SecurityApi: up | down.</summary>
    public volatile string LinkState = "up";
    /// <summary>Written by AccountsApi's own-use sampler: the object shown as "own" in /api/live and the heartbeat. Null until measured.</summary>
    public volatile object? Own;
    /// <summary>2.6 (FILES+PRINT): set by a module whose change the service should hear about at once (the sharing defaults); the sampler reports and clears it.</summary>
    public volatile bool ReportSoon;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static MonitorReply JsonReply(object o, int status = 200) =>
        new(status, MonitorReply.JsonType, JsonSerializer.Serialize(o, Json));

    /// <summary>{ "error": "…" } with a plain-English sentence for office staff.</summary>
    public static MonitorReply Error(string message, int status = 400) => JsonReply(new { error = message }, status);

    /// <summary>Reads a JSON request body. Null when it is empty, too large or not valid.</summary>
    public static T? Read<T>(string body) where T : class
    {
        try { return body.Length is > 0 and <= 64_000 ? JsonSerializer.Deserialize<T>(body, Json) : null; }
        catch { return null; }
    }
}
