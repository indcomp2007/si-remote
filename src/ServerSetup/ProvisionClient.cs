using System.Collections.Generic;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SIRemote;

/// <summary>
/// Error texts for people (message boxes, the setup log shown in the window): never a web address of the SI Remote service,
/// the console or a usage monitor. .NET adds "(host:port)" to connection errors, and some errors quote a whole address.
/// The Remote Desktop address of this server may stay; it is not touched unless it appears inside one of these forms.
/// </summary>
internal static class SafeText
{
    static readonly Regex Url = new(@"\b(?:https?|wss?)://[^\s""'<>()]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex HostPort = new(@"\s?\((?:[A-Za-z0-9-]+\.)+[A-Za-z0-9-]+:\d{1,5}\)|\s?\(\[[0-9A-Fa-f:.]+\]:\d{1,5}\)", RegexOptions.Compiled);
    static readonly Regex MonitorHost = new(@"\b[A-Za-z0-9-]+-mon(?:\.[A-Za-z0-9-]+)+\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var s = Url.Replace(text, "(address hidden)");
        s = HostPort.Replace(s, "");
        s = MonitorHost.Replace(s, "(address hidden)");
        var host = ServiceHost();
        if (host.Length > 0) s = s.Replace(host, "the SI Remote service", StringComparison.OrdinalIgnoreCase);
        return s;
    }

    /// <summary>4.4.1: the message of an exception and of its inner ones (the SSL one only says "see inner exception" otherwise),
    /// with a plain hint for the two causes seen on old Windows Server images: missing root certificates and a TLS 1.2 that cannot talk to the service.</summary>
    public static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null && parts.Count < 4; e = e.InnerException)
        {
            var m = Clean(e.Message).Trim();
            if (m.Length > 0 && !parts.Contains(m)) parts.Add(m);
        }
        var text = string.Join("\n", parts);
        var low = text.ToLowerInvariant();
        if (low.Contains("ssl") || low.Contains("tls") || low.Contains("certificate") || low.Contains("authentication"))
            text += "\n\nThis Windows cannot make a secure connection to the SI Remote service. On an old server image this is nearly always one of two things:\n"
                  + "1. Windows Update has never run, so the trusted root certificates are out of date (run Windows Update, or import the roots: certutil -generateSSTFromWU roots.sst, then open roots.sst and import into Trusted Root Certification Authorities).\n"
                  + "2. TLS 1.2 is switched off in the registry (SCHANNEL\\Protocols\\TLS 1.2\\Client). Turn it on and restart.\n"
                  + "Test in PowerShell: [Net.ServicePointManager]::SecurityProtocol='Tls12'; Invoke-WebRequest https://www.cloudflare.com -UseBasicParsing";
        return text;
    }

    static string ServiceHost()
    {
        try { return Uri.TryCreate(Secrets.ProvisionBase, UriKind.Absolute, out var u) ? u.Host : ""; }
        catch { return ""; }
    }
}

internal sealed record RequestResult(string Id, string PollSecret, string Code, int ExpiresIn);

internal sealed record StatusResult(
    string Status, string? ApprovedBy, string? Hostname, string? Subdomain,
    string? TunnelName, string? TunnelId, string? TunnelToken, string? Error,
    string? MonitorHostname = null, string? AccessTeam = null, string? MonitorAud = null,
    string? AgentSecret = null, string? ProvisionBase = null);

internal sealed record CompleteResult(string Status, string? ClientKey, int Connections, string? TunnelStatus);

/// <summary>Talks to the SI Remote provisioning service. Holds no account credentials of its own.</summary>
internal sealed class ProvisionClient
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly HttpClient http = new() { BaseAddress = new Uri(Secrets.ProvisionBase), Timeout = TimeSpan.FromSeconds(30) };
    string? id, secret;

    public ProvisionClient()
    {
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"SIRemote-ServerSetup/{AppInfo.Version}");
    }

    public async Task<string> WhoAmIAsync()
    {
        try
        {
            var doc = await http.GetFromJsonAsync<JsonElement>("/api/whoami");
            return doc.GetProperty("ip").GetString() ?? "unknown";
        }
        catch (Exception e) { Log.Write($"whoami failed: {SafeText.Clean(e.Message)}"); return "unknown"; }
    }

    public async Task<RequestResult> RequestAsync(string computer, string label, int port, string? name, int monitorPort)
    {
        var r = await http.PostAsJsonAsync("/api/request", new { computer, label, port, name, monitorPort, appVersion = AppInfo.Version, mode = "direct", directPort = DirectStore.SuggestPort() });
        if (r.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("Too many requests from this server in the last hour. Try again later.");
        if (r.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
        {
            string? message = null;
            try { message = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString(); } catch { }
            throw new InvalidOperationException(message ?? "The request was not accepted. Check the details and try again.");
        }
        if (!r.IsSuccessStatusCode)
            throw new InvalidOperationException($"The provisioning service refused the request ({(int)r.StatusCode}).");
        var res = (await r.Content.ReadFromJsonAsync<RequestResult>(Json))!;
        id = res.Id; secret = res.PollSecret;
        return res;
    }

    HttpRequestMessage Msg(HttpMethod m, string path)
    {
        var msg = new HttpRequestMessage(m, path);
        msg.Headers.Add("X-Poll-Secret", secret);
        return msg;
    }

    public async Task<StatusResult> StatusAsync()
    {
        using var r = await http.SendAsync(Msg(HttpMethod.Get, $"/api/status/{id}"));
        if (r.StatusCode == HttpStatusCode.NotFound) return new StatusResult("expired", null, null, null, null, null, null, null);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<StatusResult>(Json))!;
    }

    public async Task ResendAsync()
    {
        using var r = await http.SendAsync(Msg(HttpMethod.Post, $"/api/resend/{id}"));
        if (r.StatusCode == HttpStatusCode.TooManyRequests) throw new InvalidOperationException("The email was already resent 3 times.");
        r.EnsureSuccessStatusCode();
    }

    public async Task<CompleteResult> CompleteAsync()
    {
        using var r = await http.SendAsync(Msg(HttpMethod.Post, $"/api/complete/{id}"));
        if (r.StatusCode == HttpStatusCode.NotFound) throw new InvalidOperationException("The request expired before setup finished.");
        if (r.StatusCode == HttpStatusCode.Conflict) throw new InvalidOperationException("The request is not in the approved state.");
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<CompleteResult>(Json))!;
    }
}
