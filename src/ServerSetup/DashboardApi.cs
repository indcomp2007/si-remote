using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace SIRemote;

/// <summary>
/// Server Setup's own reader of the usage monitor on this server (127.0.0.1 only). It signs in exactly like the admin window:
/// a one-time link made with this server's local key (<see cref="LocalLogin.DashboardUrl"/>) is traded for the session cookie,
/// which is kept for the next calls (and fetched again when the monitor was restarted, because it keeps sessions in memory only).
/// Used for the Remote Desktop status on the "already set up" screen (board A2) and by the Finish screen's "Block public RDP port".
/// Nothing from here is shown to people except the monitor's own plain-English sentences.
/// </summary>
internal sealed class DashboardApi : IDisposable
{
    /// <summary>The part of GET /api/security that Server Setup shows. State is open | allowlist | closed | pending, or "" when unknown.</summary>
    internal sealed record SecurityInfo(string State, int RdpPort, IReadOnlyList<string> AllowFrom, DateTime? PendingUntil, int Failed24h,
        bool EmergencyOn, DateTime? EmergencyUntil, string EmergencyAddress);

    /// <summary>"SI Remote's own use" from GET /api/live: percent of one core and MB, all SI Remote programs together.</summary>
    internal sealed record OwnUse(double Cpu, double MemMb);

    /// <summary>The answer to a change: Ok, or a sentence that says why not.</summary>
    internal sealed record Outcome(bool Ok, string Message);

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    readonly int port;
    readonly string origin;
    readonly Uri root;
    readonly CookieContainer jar = new();
    readonly HttpClient http;
    bool signedIn;

    public DashboardApi(int port)
    {
        this.port = port;
        origin = $"http://127.0.0.1:{port}";
        root = new Uri(origin + "/");
        // No proxy: the monitor answers only requests that come straight from this computer.
        // No automatic redirect: the sign-in answers 302 with the cookie; the page it points to is not needed here.
        var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = true, CookieContainer = jar };
        http = new HttpClient(handler) { BaseAddress = root, Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"SIRemote-ServerSetup/{AppInfo.Version}");
        // 2.5: the monitor answers its own address only to the SI Remote Server program (MonitorService.FromServerApp); this header says so.
        http.DefaultRequestHeaders.TryAddWithoutValidation(Monitor.MonitorService.AppHeader, Monitor.MonitorService.AppHeaderValue);
    }

    public void Dispose() => http.Dispose();

    /// <summary>GET /api/security. Throws when the monitor cannot be reached or does not answer 200.</summary>
    public async Task<SecurityInfo> SecurityAsync(CancellationToken ct)
    {
        var (code, body) = await SendAsync(HttpMethod.Get, "api/security", null, ct);
        if (code != HttpStatusCode.OK) throw new InvalidOperationException($"The usage monitor answered {(int)code}.");
        using var doc = JsonDocument.Parse(body);
        var top = doc.RootElement;
        var portInfo = Get(top, "port");
        var state = Str(Get(portInfo, "state"));
        if (state is not ("open" or "allowlist" or "closed" or "pending")) state = "";
        var allow = new List<string>();
        var list = Get(portInfo, "allowFrom");
        if (list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (allow.Count < 50 && item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 and <= 64 } text) allow.Add(text);
            }
        }
        var emergency = Get(Get(top, "safety"), "emergency");
        var address = Str(Get(emergency, "address"));
        if (address.Length > 64) address = address[..64];
        return new SecurityInfo(state, Int(Get(portInfo, "rdpPort"), 0), allow, Time(Get(portInfo, "pendingUntil")), Int(Get(top, "failed24h"), -1),
            Flag(Get(emergency, "on")), Time(Get(emergency, "until")), address);
    }

    /// <summary>"own" of GET /api/live, or null while the monitor has not measured it yet.</summary>
    public async Task<OwnUse?> OwnUseAsync(CancellationToken ct)
    {
        var (code, body) = await SendAsync(HttpMethod.Get, "api/live", null, ct);
        if (code != HttpStatusCode.OK) return null;
        using var doc = JsonDocument.Parse(body);
        var own = Get(doc.RootElement, "own");
        if (own.ValueKind != JsonValueKind.Object) return null;
        var cpu = Num(Get(own, "totalCpu"), -1);
        var mem = Num(Get(own, "totalMemMb"), -1);
        return cpu < 0 || mem < 0 ? null : new OwnUse(cpu, mem);
    }

    /// <summary>POST /api/security with one action, e.g. new { action = "keep" }. Throws only when the monitor cannot be reached.</summary>
    public async Task<Outcome> SecurityChangeAsync(object change, CancellationToken ct)
    {
        var (code, body) = await SendAsync(HttpMethod.Post, "api/security", JsonSerializer.Serialize(change, Json), ct);
        var ok = false;
        var error = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            ok = Flag(Get(doc.RootElement, "ok"));
            error = Str(Get(doc.RootElement, "error"));
        }
        catch (JsonException)
        {
            var plain = body.Trim();
            if (plain.Length is > 0 and < 200 && !plain.Contains('<')) error = plain;
        }
        if ((int)code is >= 200 and < 300 && ok) return new Outcome(true, "");
        if (error.Length > 300) error = error[..300];
        return new Outcome(false, error.Length > 0 ? error : $"The usage monitor did not make the change ({(int)code}).");
    }

    async Task<(HttpStatusCode Code, string Body)> SendAsync(HttpMethod method, string path, string? json, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (!signedIn) await SignInAsync(ct);
            using var msg = new HttpRequestMessage(method, path);
            if (json is not null)
            {
                // The monitor takes changes only from its own page: the same origin, and the SI Remote header.
                msg.Content = new StringContent(json, Encoding.UTF8, "application/json");
                msg.Headers.TryAddWithoutValidation("Origin", origin);
                msg.Headers.TryAddWithoutValidation("X-SIRemote", "1");
            }
            using var r = await http.SendAsync(msg, ct);
            var body = await r.Content.ReadAsStringAsync(ct);
            if (r.StatusCode == HttpStatusCode.Forbidden && attempt == 0)
            {
                signedIn = false; // the monitor was restarted and forgot the session: sign in once more
                continue;
            }
            return (r.StatusCode, body);
        }
        throw new InvalidOperationException("The usage monitor did not accept the sign-in.");
    }

    /// <summary>Trades a fresh one-time link (valid 60 seconds, works once) for the session cookie of the monitor.</summary>
    async Task SignInAsync(CancellationToken ct)
    {
        using var r = await http.GetAsync(LocalLogin.DashboardUrl(port), ct);
        if (jar.GetCookies(root)[LocalLogin.CookieName] is null && r.Headers.TryGetValues("Set-Cookie", out var lines))
        {
            // The cookie store normally keeps it by itself; this is the fall-back if it did not take the header.
            foreach (var line in lines)
            {
                var first = line.Split(';')[0].Trim();
                var eq = first.IndexOf('=');
                if (eq <= 0 || first[..eq] != LocalLogin.CookieName) continue;
                var value = first[(eq + 1)..];
                if (value.Length is 0 or > 100) continue;
                try { jar.Add(root, new Cookie(LocalLogin.CookieName, value, "/")); }
                catch (CookieException) { /* not a usable value */ }
            }
        }
        if (r.StatusCode != HttpStatusCode.Redirect || jar.GetCookies(root)[LocalLogin.CookieName] is null)
            throw new InvalidOperationException("The usage monitor did not accept the sign-in.");
        signedIn = true;
    }

    // ───────── reading JSON without trusting its shape ─────────

    static JsonElement Get(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    static string Str(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";

    static int Int(JsonElement e, int fallback) => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var i) ? i : fallback;

    static double Num(JsonElement e, double fallback) => e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var d) ? d : fallback;

    static bool Flag(JsonElement e) => e.ValueKind == JsonValueKind.True;

    /// <summary>A monitor time ("2026-10-24T09:13:00.123+05:30") as this server's local time; null when missing.</summary>
    static DateTime? Time(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.String) return null;
        return DateTimeOffset.TryParse(e.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t) ? t.LocalDateTime : null;
    }
}
