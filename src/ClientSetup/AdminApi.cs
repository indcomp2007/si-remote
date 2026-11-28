using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SIRemote;

// The Admin option of the client talks to the SI Remote service with a device token: the admin types a one-time pairing
// code made on another paired PC or phone (Devices), the service answers with a long random token that belongs to this PC
// only, and every later request carries it. The token can be revoked at any time (Devices in the admin window).
// The admin window itself is the service's web page (PortalForm), opened with a one-time ticket made with this token.

/// <summary>Who the Admin option on this PC is signed in as.</summary>
internal sealed record AdminLogin(string Token, string Email, string Role, string DeviceId, string[] SuperAdmins);

/// <summary>Keeps the device token encrypted for the current Windows user (DPAPI), so no other user or program can read it.</summary>
internal static class AdminStore
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SIRemote.Admin.Device.1");

    public static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", AppFlavor.DataTag + ".dat");

    public static AdminLogin? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
            var login = JsonSerializer.Deserialize<AdminLogin>(plain);
            return login is not null && !string.IsNullOrEmpty(login.Token) ? login : null;
        }
        catch (Exception e)
        {
            Log.Write($"the saved admin sign-in could not be read: {e.Message}");
            return null;
        }
    }

    public static void Save(AdminLogin login)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var plain = JsonSerializer.SerializeToUtf8Bytes(login);
        File.WriteAllBytes(FilePath, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
    }

    public static void Clear()
    {
        try { File.Delete(FilePath); }
        catch (Exception e) { Log.Write($"could not delete the saved admin sign-in: {e.Message}"); }
    }
}

/// <summary>The service refused or could not answer. <see cref="Status"/> is 0 when it could not be reached.</summary>
internal sealed class AdminApiException : Exception
{
    public int Status { get; }

    public AdminApiException(int status, string message) : base(message)
    {
        Status = status;
    }
}

/// <summary>Tolerant readers for the service's JSON: a missing or odd field gives an empty value, never an exception.</summary>
internal static class Jx
{
    public static string Str(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
            return v.GetString() ?? "";
        return "";
    }

    public static long? Long(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n))
            return n;
        return null;
    }

    public static double? Num(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d))
            return d;
        return null;
    }

    public static int Int(JsonElement e, string name) => (int)(Long(e, name) ?? 0);

    public static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static JsonElement Obj(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)) return v;
        return default;
    }

    public static IEnumerable<JsonElement> List(JsonElement e) =>
        e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : Enumerable.Empty<JsonElement>();
}

/// <summary>Calls to the SI Remote service made with this PC's device token.</summary>
internal sealed class AdminApi
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { BaseAddress = new Uri(Secrets.ProvisionBase), Timeout = TimeSpan.FromSeconds(40) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"SIRemote-Windows/{AppInfo.Version}");
        return c;
    }

    public AdminLogin Login { get; }

    public AdminApi(AdminLogin login)
    {
        Login = login;
    }

    /// <summary>Letters and digits only, upper case: what the service compares.</summary>
    public static string CleanCode(string text) =>
        new string(text.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    /// <summary>Trades a pairing code for this PC's own sign-in.</summary>
    public static async Task<AdminLogin> PairAsync(string code, string deviceName)
    {
        var res = await SendAsync(HttpMethod.Post, "/api/a/pair", null, new { code, name = deviceName, platform = AppFlavor.Platform });
        var supers = Jx.List(Jx.Obj(res, "superAdmins")).Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "").Where(x => x.Length > 0).ToArray();
        var login = new AdminLogin(Jx.Str(res, "token"), Jx.Str(res, "email"), Jx.Str(res, "role"), Jx.Str(res, "deviceId"), supers);
        if (login.Token.Length == 0) throw new AdminApiException(0, "The service did not return a sign-in. Try again with a new code.");
        return login;
    }

    public Task<JsonElement> GetAsync(string path) => SendAsync(HttpMethod.Get, "/api/a" + path, Login.Token, null);

    public Task<JsonElement> PostAsync(string path, object? body = null) =>
        SendAsync(HttpMethod.Post, "/api/a" + path, Login.Token, body ?? new { });

    public Task<JsonElement> DeleteAsync(string path) => SendAsync(HttpMethod.Delete, "/api/a" + path, Login.Token, null);

    static async Task<JsonElement> SendAsync(HttpMethod method, string path, string? token, object? body)
    {
        using var req = new HttpRequestMessage(method, path);
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        HttpResponseMessage resp;
        try
        {
            resp = await Http.SendAsync(req);
        }
        catch (TaskCanceledException)
        {
            throw new AdminApiException(0, "The SI Remote service did not answer in time. Check the internet connection and try again.");
        }
        catch (HttpRequestException e)
        {
            // The system's text can name the service's address; that is never shown.
            throw new AdminApiException(0, $"Could not reach the SI Remote service. Check the internet connection. ({Redact.Text(e.Message)})");
        }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync();
            JsonElement root = default;
            try
            {
                using var doc = JsonDocument.Parse(text);
                root = doc.RootElement.Clone();
            }
            catch (JsonException) { /* not JSON: an error page from somewhere in between */ }
            if (!resp.IsSuccessStatusCode)
            {
                var message = Jx.Str(root, "error");
                if (message.Length == 0) message = $"The service answered with status {(int)resp.StatusCode}.";
                Log.Write($"{method} {path} -> {(int)resp.StatusCode}: {message}"); // never the token or the request body
                throw new AdminApiException((int)resp.StatusCode, message);
            }
            return root;
        }
    }

    // ───────────── the admin window and signing out ─────────────
    // Servers, PCs, keys, admins and devices are managed in the admin window (the web page); it calls the service itself.

    /// <summary>
    /// A one-time link (valid for a minute, works once) that signs the admin window in as this PC's admin and then shows
    /// <paramref name="next"/> ("/a/" or "/a/#/…"). Only ever opened inside the admin window, never shown.
    /// </summary>
    public async Task<string> TicketAsync(string next)
    {
        var res = await PostAsync("/ticket", new { next });
        var url = Jx.Str(res, "url");
        var expected = Secrets.ProvisionBase.TrimEnd('/') + "/a/login?t=";
        if (!url.StartsWith(expected, StringComparison.Ordinal))
            throw new AdminApiException(0, "The service returned an unexpected link, so it was not opened.");
        return url;
    }

    /// <summary>Signs this PC out for good: the service forgets its token.</summary>
    public async Task LogoutAsync() => await PostAsync("/logout");
}
