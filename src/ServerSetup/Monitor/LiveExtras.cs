using System.Text.Json;
using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>
/// The 1.6 additions to GET /api/live (CONTRACT-1.6-api.md §2.1): peakCpuToday, own, domain, port, and for each person in snapshot.users
/// how they connected (via, address) and whether they get the SI Remote workspace. Each part is added on its own; nothing here ever throws.
/// </summary>
internal static class LiveExtras
{
    static readonly object Gate = new();
    static DateTime peakDay;
    static DateTime peakAt;
    static double peakValue;
    static string? lastProblem;

    public static void Add(MonitorContext ctx, JsonObject live)
    {
        try { live["peakCpuToday"] = PeakToday(ctx); }
        catch (Exception e) { Problem($"peak CPU of today: {e.Message}"); }

        try { live["own"] = ctx.Own is { } own ? JsonSerializer.SerializeToNode(own, own.GetType(), MonitorContext.Json) : null; }
        catch (Exception e) { Problem($"own use: {e.Message}"); }

        try { live["domain"] = JsonSerializer.SerializeToNode(DomainInfo.Json(), MonitorContext.Json); }
        catch (Exception e) { Problem($"domain: {e.Message}"); }

        try { live["port"] = new JsonObject { ["state"] = ctx.PortState }; }
        catch (Exception e) { Problem($"port state: {e.Message}"); }

        try
        {
            var policy = ctx.Enforcer.Snapshot();
            live["network"] = policy.Security.ShowNetwork;
            var max = policy.Seats.Max;
            var used = max > 0 ? SeatGuard.Used : 0;
            live["seats"] = new JsonObject { ["max"] = max, ["used"] = used, ["full"] = max > 0 && used >= max };
            live["features"] = new JsonObject { ["winusers"] = true, ["backup"] = true };
        }
        catch (Exception e) { Problem($"network, seats and features: {e.Message}"); }

        try { live["harden"] = HardenApi.LiveInfo(); }
        catch (Exception e) { Problem($"security features: {e.Message}"); }

        try { live["quota"] = QuotaGuard.LiveInfo(); }
        catch (Exception e) { Problem($"folder quota: {e.Message}"); }

        try { live["link"] = DirectApi.LiveInfo(); }
        catch (Exception e) { Problem($"direct link: {e.Message}"); }

        try { live["brute"] = BruteGuard.LiveInfo(); }   // 2.3: { paused, blocked } PCs after wrong passwords
        catch (Exception e) { Problem($"wrong passwords: {e.Message}"); }

        try { live["update"] = UpdateAgent.LiveInfo(); }   // 2.4: { pending, at, window } while an update is downloaded and not yet installed
        catch (Exception e) { Problem($"pending update: {e.Message}"); }

        try { AddPeople(ctx, live); }
        catch (Exception e) { Problem($"how people connected: {e.Message}"); }
    }

    static void AddPeople(MonitorContext ctx, JsonObject live)
    {
        if (live["snapshot"] is not JsonObject snapshot || snapshot["users"] is not JsonArray users) return;
        var p = ctx.Enforcer.Snapshot();

        // Only people whose rule says "workspace" need the administrator check; it is cached, and waited for briefly at most.
        var check = new List<(string Domain, string User)>();
        foreach (var node in users)
        {
            if (node is not JsonObject u) continue;
            var name = Text(u, "user");
            if (name.Length > 0 && p.RuleFor(name)?.Mode == "workspace") check.Add((Text(u, "domain"), name));
        }
        if (check.Count > 0) Identity.WarmAdmins(check, 60, TimeSpan.FromMilliseconds(300));

        PcIdentity.Poke();
        List<Native.WtsSession> sessions;
        try { sessions = Native.Sessions(); }
        catch { sessions = new List<Native.WtsSession>(); }

        foreach (var node in users)
        {
            if (node is not JsonObject u) continue;
            try
            {
                var name = Text(u, "user");
                var domain = Text(u, "domain");
                var sessionId = u["sessionId"] is JsonValue v && v.TryGetValue<int>(out var id) ? id : -1;
                var (via, address) = SessionOrigin.Of(ctx.Store, sessionId, name);
                u["via"] = via;
                u["address"] = address;
                u["pc"] = PcOf(sessions, sessionId, name);
                u["workspace"] = name.Length > 0 && p.RuleFor(name)?.Mode == "workspace" && Identity.AdminIfKnown(domain, name) == false;
            }
            catch (Exception e) { Problem($"one person in the live view: {e.Message}"); }
        }
    }

    /// <summary>2.1: { id, name } of the PC this session came from through the direct link, or null when that is not known.</summary>
    static JsonNode? PcOf(List<Native.WtsSession> sessions, int sessionId, string user)
    {
        try
        {
            Native.WtsSession? found = null;
            foreach (var s in sessions)
                if (s.Id == sessionId) found = s;
            if (found == null) return null;
            var row = PcIdentity.ForSession(user, found.LogonTime);
            if (row == null) return null;
            return new JsonObject { ["id"] = row.Id, ["name"] = row.Name };
        }
        catch { return null; }
    }

    /// <summary>The highest server CPU of today (5-minute peaks from the store, and the latest sample). The store part is read at most once a minute.</summary>
    static double PeakToday(MonitorContext ctx)
    {
        var today = DateTime.Today;
        double value;
        bool fresh;
        lock (Gate)
        {
            fresh = peakDay == today && DateTime.UtcNow - peakAt < TimeSpan.FromMinutes(1);
            value = peakValue;
        }
        if (!fresh)
        {
            value = 0;
            if (JsonSerializer.SerializeToNode(ctx.Store.ServerSeries(1), MonitorContext.Json) is JsonArray points)
            {
                foreach (var point in points)
                {
                    if (point is not JsonObject o) continue;
                    if (o["t"] is not JsonValue tv || !tv.TryGetValue<DateTime>(out var t) || t.Date != today) continue;
                    if (o["cpuMax"] is JsonValue cv && cv.TryGetValue<double>(out var c)) value = Math.Max(value, c);
                }
            }
            lock (Gate)
            {
                peakDay = today;
                peakAt = DateTime.UtcNow;
                peakValue = value;
            }
        }
        if (ctx.Latest() is { } s && s.Time.Date == today) value = Math.Max(value, s.Server.Cpu);
        return Math.Round(value, 1);
    }

    static string Text(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    static void Problem(string message)
    {
        if (message == lastProblem) return;
        lastProblem = message;
        Log.Write("live view: " + message);
    }
}
