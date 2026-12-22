using System.IO.Compression;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace SIRemote.Monitor;

/// <summary>One dashboard request an admin made from the web portal or the phone app, waiting to be answered by this server.</summary>
internal sealed record RelayRequest(string Id, string Method, string Path, string? Query, string? Body, string? Who, string? Role);

/// <summary>The SI Remote service's answer to a poll: when to ask again (seconds) and any waiting requests.</summary>
/// <summary>2.7: Report = the service asks for a report soon (a super-admin pressed "Update now"; the heartbeat answer carries it).</summary>
internal sealed record PollResult(int Next, List<RelayRequest>? Reqs, bool Report = false, long AttRev = 0, string? AttEpoch = null);   // 4.13: the newest change of the shared attacker list

/// <summary>The SI Remote service's answer about the direct link. Devices is null when the answer did not carry the list.</summary>
internal sealed record DirectAnswer(string Mode, int Port, string Host, List<string>? Devices, long Revision, List<DeviceInfoRow>? Info = null);

/// <summary>
/// Reports this server's health to the SI Remote service every few minutes and learns who may use its dashboard:
/// the Solution Infotech super-admins plus the admins a super-admin assigned to this server.
/// It also fetches dashboard requests that admins make from the web portal or the phone app, and returns the answers.
/// </summary>
internal sealed class Agent
{
    readonly ServerConfig cfg;
    readonly string? secret = ServerConfig.LoadAgentSecret();
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
    readonly string cachePath = Path.Combine(ServerConfig.DataDir, "admins.json");
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    volatile string[] admins = Array.Empty<string>();
    bool pollFailing;
    public DateTime LastReport { get; private set; }
    /// <summary>2.3: the blocked addresses of the other servers of the account, from the last accepted report ("shared"); null when the service did not send the list.</summary>
    public List<BadIps.SharedBlock>? Shared { get; private set; }
    /// <summary>4.10: the account's common list of addresses allowed abroad ("foreignAllow" of the last accepted report, the servers' own addresses included); null when the service did not send it (older than 4.10).</summary>
    public List<string>? ForeignAllowList { get; private set; }
    /// <summary>2.4: the newer ServerSetup the service offers (update.server of the last accepted report), or null when it offers none. UpdateAgent fetches and installs it.</summary>
    public ServerUpdateOffer? Update { get; private set; }
    /// <summary>2.4: the server update window "HH:MM-HH:MM" (local time) from the last accepted report; the default until the service sends one.</summary>
    public string UpdateWindow { get; private set; } = ServerUpdateOffer.DefaultWindow;
    /// <summary>2.6 RAPP: the revision of the published-apps list the service holds (appsRev of the last accepted report); -1 when it did not say.</summary>
    public long AppsRev { get; private set; } = -1;
    volatile bool installNow;

    /// <summary>2.7: true once after a heartbeat answer carried update.installNow ("Update now" in Console → Program versions); UpdateAgent takes it.</summary>
    public bool TakeInstallNow()
    {
        if (!installNow) return false;
        installNow = false;
        return true;
    }

    public Agent(ServerConfig cfg)
    {
        this.cfg = cfg;
        try { admins = JsonSerializer.Deserialize<string[]>(File.ReadAllText(cachePath)) ?? Array.Empty<string>(); } catch { }
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"SIRemote-Monitor/{AppInfo.Version}");
        if (secret is null || cfg.Subdomain.Length == 0) Log.Write("no agent secret: dashboard is limited to super-admins and nothing is reported");
    }

    public bool CanTalk => secret is not null && cfg.Subdomain.Length > 0;

    /// <summary>Everyone who gets this server's e-mails: the Solution Infotech super-admins and the admins assigned to this server.</summary>
    public IReadOnlyList<string> MailTo() =>
        AppInfo.SuperAdmins.Concat(admins).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public string? RoleOf(string email)
    {
        if (AppInfo.SuperAdmins.Contains(email, StringComparer.OrdinalIgnoreCase)) return "super";
        return admins.Contains(email, StringComparer.OrdinalIgnoreCase) ? "admin" : null;
    }

    HttpRequestMessage Signed(string path)
    {
        var msg = new HttpRequestMessage(HttpMethod.Post, $"{cfg.ProvisionBase.TrimEnd('/')}{path}");
        msg.Headers.Add("X-Agent-Server", cfg.Subdomain);
        msg.Headers.Add("X-Agent-Key", secret ?? "");
        return msg;
    }

    /// <summary>Sends the report. True when the SI Remote service accepted it.</summary>
    public async Task<bool> ReportAsync(object stats)
    {
        if (secret is null || cfg.Subdomain.Length == 0) return false;
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, $"{cfg.ProvisionBase.TrimEnd('/')}/api/agent/heartbeat")
            {
                Content = JsonContent.Create(stats),
            };
            msg.Headers.Add("X-Agent-Server", cfg.Subdomain);
            msg.Headers.Add("X-Agent-Key", secret);
            using var r = await http.SendAsync(msg);
            if (!r.IsSuccessStatusCode) { Log.Write($"report refused ({(int)r.StatusCode})"); return false; }
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            var list = doc.RootElement.GetProperty("admins").EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray();
            if (!list.SequenceEqual(admins))
            {
                admins = list;
                File.WriteAllText(cachePath, JsonSerializer.Serialize(list));
                Log.Write($"dashboard admins: {(list.Length == 0 ? "none" : string.Join(", ", list))}");
            }
            // 2.3: shared:[{addr,until,reason,from}] — the union of the other servers' automatic blocks (an older service sends nothing: then nothing changes)
            // 2.4: an item may carry permanent:true (no end; until is then null)
            List<BadIps.SharedBlock>? shared = null;
            if (doc.RootElement.TryGetProperty("shared", out var sh) && sh.ValueKind == JsonValueKind.Array)
            {
                shared = new List<BadIps.SharedBlock>();
                foreach (var item in sh.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var permanent = item.TryGetProperty("permanent", out var pv) && pv.ValueKind == JsonValueKind.True;
                    shared.Add(new BadIps.SharedBlock(InfoText(item, "addr", 45), InfoText(item, "until", 40), InfoText(item, "reason", 120), InfoText(item, "from", 60), permanent));
                    if (shared.Count >= 200) break;
                }
            }
            Shared = shared;
            // 4.10: foreignAllow:["1.2.3.4","5.6.0.0/16",…] — the account's common list (an older service sends nothing: then nothing changes)
            List<string>? foreign = null;
            if (doc.RootElement.TryGetProperty("foreignAllow", out var fa) && fa.ValueKind == JsonValueKind.Array)
            {
                foreign = new List<string>();
                foreach (var item in fa.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 and <= 18 } t) foreign.Add(t);
                    if (foreign.Count >= 1000) break;
                }
            }
            ForeignAllowList = foreign;
            // 2.4: update:{ server:{ version, size, sha256 }, window } — absent when nothing newer is current (an older service sends nothing)
            Update = ServerUpdateOffer.Parse(doc.RootElement);
            UpdateWindow = ServerUpdateOffer.WindowOf(doc.RootElement) ?? UpdateWindow;
            if (Update is not null && ServerUpdateOffer.InstallNowOf(doc.RootElement)) { installNow = true; Log.Write($"the service asks to install {Update.Version} now"); }   // 2.7
            SharedBlocks.Apply(doc.RootElement);   // 4.13: attackers blocked on the other servers of the account (own list and firewall rule)
            MeshHelp.Apply(doc.RootElement);   // 4.7: installs the Remote help agent in the background when the answer offers it
            AppsRev = doc.RootElement.TryGetProperty("appsRev", out var ar) && ar.ValueKind == JsonValueKind.Number && ar.TryGetInt64(out var arv) ? arv : -1;   // 2.6 RAPP
            LastReport = DateTime.Now;
            return true;
        }
        catch (Exception e) { Log.Write($"report failed: {e.Message}"); return false; }
    }

    /// <summary>
    /// 4.13: sends this server's new attacker blocks (and unblocks "on all servers") at once and applies the delta of the account-wide list from the answer.
    /// Null = the service has no such route (older than 4.13) or cannot be reached; true/false = accepted or refused.
    /// </summary>
    public async Task<bool?> AttackersAsync(object payload, CancellationToken ct)
    {
        if (!CanTalk) return null;
        try
        {
            using var msg = Signed("/api/agent/attackers");
            msg.Content = JsonContent.Create(payload);
            using var r = await http.SendAsync(msg, ct);
            if ((int)r.StatusCode == 404) return null;
            if (!r.IsSuccessStatusCode) { Log.Write($"shared blocks refused ({(int)r.StatusCode})"); return false; }
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            SharedBlocks.Apply(doc.RootElement);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { Log.Write($"shared blocks failed: {e.Message}"); return null; }
    }

    /// <summary>Asks the SI Remote service whether an admin is waiting for dashboard data. Null when it cannot be reached.</summary>
    public async Task<PollResult?> PollAsync(CancellationToken ct)
    {
        if (!CanTalk) return null;
        try
        {
            using var msg = Signed("/api/agent/poll");
            msg.Content = JsonContent.Create(new { version = AppInfo.Version });
            using var r = await http.SendAsync(msg, ct);
            if (!r.IsSuccessStatusCode)
            {
                if (!pollFailing) Log.Write($"remote requests refused ({(int)r.StatusCode})");
                pollFailing = true;
                return null;
            }
            var res = await r.Content.ReadFromJsonAsync<PollResult>(Web, ct);
            if (pollFailing) Log.Write("remote requests are working again");
            pollFailing = false;
            return res;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            if (!pollFailing) Log.Write($"remote requests failed: {e.Message}");
            pollFailing = true;
            return null;
        }
    }

    bool directFailing;

    /// <summary>
    /// 2.0: tells the SI Remote service how the direct link is doing and learns the mode, the port, the address and the PCs that may connect.
    /// Null when the service cannot be reached or refuses (nothing must change then).
    /// </summary>
    public async Task<DirectAnswer?> DirectAsync(Dictionary<string, object?> body, CancellationToken ct)
    {
        if (!CanTalk) return null;
        try
        {
            using var msg = Signed("/api/agent/direct");
            msg.Content = JsonContent.Create(body);
            using var r = await http.SendAsync(msg, ct);
            if (!r.IsSuccessStatusCode)
            {
                if (!directFailing) Log.Write($"direct link report refused ({(int)r.StatusCode})");
                directFailing = true;
                return null;
            }
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var mode = root.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
            var port = root.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pv) ? pv : 0;
            var host = root.TryGetProperty("host", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() ?? "" : "";
            long revision = root.TryGetProperty("revision", out var rv) && rv.ValueKind == JsonValueKind.Number && rv.TryGetInt64(out var rl) ? rl : -1;
            List<string>? devices = null;
            if (root.TryGetProperty("devices", out var d) && d.ValueKind == JsonValueKind.Array)
            {
                devices = new List<string>();
                foreach (var item in d.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text) devices.Add(text);
            }
            // 2.1: what each PC is (older services do not send this; then the list stays as it was)
            List<DeviceInfoRow>? info = null;
            if (root.TryGetProperty("deviceInfo", out var di) && di.ValueKind == JsonValueKind.Array)
            {
                info = new List<DeviceInfoRow>();
                foreach (var item in di.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var fp = InfoText(item, "fp", 64).ToLowerInvariant();
                    if (!DirectStore.IsFingerprint(fp)) continue;
                    var hwId = InfoText(item, "id", 16).ToLowerInvariant();
                    if (hwId.Length != 16 || !hwId.All(Uri.IsHexDigit)) hwId = "";
                    var rdp = !(item.TryGetProperty("rdp", out var rv2) && rv2.ValueKind == JsonValueKind.False);   // 2.8: managed only when the service says false
                    info.Add(new DeviceInfoRow { Fp = fp, Id = hwId, Name = InfoText(item, "name", 80), Os = InfoText(item, "os", 80), Model = InfoText(item, "model", 80), Rdp = rdp });
                    if (info.Count >= 1000) break;
                }
            }
            if (directFailing) Log.Write("direct link reports are working again");
            directFailing = false;
            return new DirectAnswer(mode, port, host, devices, revision, info);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            if (!directFailing) Log.Write($"direct link report failed: {SafeText.Clean(e.Message)}");
            directFailing = true;
            return null;
        }
    }

    static string InfoText(JsonElement item, string name, int max)
    {
        if (!item.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return "";
        var text = (v.GetString() ?? "").Trim();
        var sb = new StringBuilder();
        foreach (var c in text)
            if (!char.IsControl(c)) sb.Append(c);
        text = sb.ToString();
        return text.Length <= max ? text : text.Substring(0, max);
    }

    /// <summary>Hands the answer to one relayed request back to the SI Remote service.</summary>
    public async Task SendResultAsync(string id, MonitorReply reply)
    {
        if (!CanTalk) return;
        var (body, enc) = Pack(reply.Body);
        if (body.Length > 1_300_000)
        {
            reply = new MonitorReply(413, MonitorReply.TextType, "Too much data for the remote view. Choose fewer days.");
            (body, enc) = Pack(reply.Body);
        }
        try
        {
            using var msg = Signed("/api/agent/relay-result");
            msg.Content = JsonContent.Create(new { id, status = reply.Status, type = reply.Type, enc, body, cd = reply.Disposition });
            using var r = await http.SendAsync(msg);
            if (!r.IsSuccessStatusCode) Log.Write($"answer {id} refused ({(int)r.StatusCode})");
        }
        catch (Exception e) { Log.Write($"answer {id} failed: {e.Message}"); }
    }

    /// <summary>Text → base64, compressed first when it is large (the dashboard's history tables compress very well).</summary>
    static (string Body, string? Enc) Pack(string text)
    {
        var raw = Encoding.UTF8.GetBytes(text);
        if (raw.Length < 1024) return (Convert.ToBase64String(raw), null);
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, true)) gz.Write(raw, 0, raw.Length);
        return (Convert.ToBase64String(ms.ToArray()), "gzip");
    }
}
