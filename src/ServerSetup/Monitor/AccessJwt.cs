using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SIRemote.Monitor;

/// <summary>
/// Verifies the company sign-in token that is added to every request reaching the dashboard through its private address.
/// The dashboard listens on 127.0.0.1 only, but other people logged on to this server could still reach it locally,
/// so every such request must carry a valid, signed token for this dashboard.
/// </summary>
internal sealed class AccessJwt
{
    readonly string issuer, aud;
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
    Dictionary<string, RSAParameters> keys = new();
    DateTime keysAt = DateTime.MinValue;
    readonly SemaphoreSlim refresh = new(1, 1);

    public AccessJwt(string team, string audience)
    {
        issuer = $"https://{team}.cloudflareaccess.com";
        aud = audience;
    }

    /// <summary>Returns the signed-in email, or null when the token is missing or invalid.</summary>
    public async Task<string?> VerifyAsync(string? jwt)
    {
        if (string.IsNullOrEmpty(jwt)) return null;
        var parts = jwt.Split('.');
        if (parts.Length != 3) return null;
        try
        {
            using var header = JsonDocument.Parse(B64(parts[0]));
            using var payload = JsonDocument.Parse(B64(parts[1]));
            var p = payload.RootElement;
            if (header.RootElement.GetProperty("alg").GetString() != "RS256") return null;
            if (p.GetProperty("iss").GetString() != issuer) return null;
            var audOk = p.GetProperty("aud") switch
            {
                { ValueKind: JsonValueKind.Array } a => a.EnumerateArray().Any(x => x.GetString() == aud),
                var s => s.GetString() == aud,
            };
            if (!audOk) return null;
            if (DateTimeOffset.FromUnixTimeSeconds(p.GetProperty("exp").GetInt64()) < DateTimeOffset.UtcNow) return null;

            var kid = header.RootElement.GetProperty("kid").GetString() ?? "";
            if (!keys.ContainsKey(kid) || (DateTime.UtcNow - keysAt).TotalHours > 6) await LoadKeysAsync();
            if (!keys.TryGetValue(kid, out var rsaParams)) return null;
            using var rsa = RSA.Create();
            rsa.ImportParameters(rsaParams);
            var ok = rsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), B64(parts[2]),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            if (!ok) return null;
            return p.TryGetProperty("email", out var e) ? e.GetString() ?? "admin" : "service token";
        }
        catch (Exception e)
        {
            Log.Write($"access token rejected: {e.Message}");
            return null;
        }
    }

    async Task LoadKeysAsync()
    {
        await refresh.WaitAsync();
        try
        {
            if ((DateTime.UtcNow - keysAt).TotalSeconds < 30) return; // another request just refreshed
            using var doc = JsonDocument.Parse(await http.GetStringAsync($"{issuer}/cdn-cgi/access/certs"));
            var fresh = new Dictionary<string, RSAParameters>();
            foreach (var k in doc.RootElement.GetProperty("keys").EnumerateArray())
            {
                if (k.GetProperty("kty").GetString() != "RSA") continue;
                fresh[k.GetProperty("kid").GetString() ?? ""] = new RSAParameters
                {
                    Modulus = B64(k.GetProperty("n").GetString()!),
                    Exponent = B64(k.GetProperty("e").GetString()!),
                };
            }
            keys = fresh;
            keysAt = DateTime.UtcNow;
        }
        finally { refresh.Release(); }
    }

    static byte[] B64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        s += (s.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
        return Convert.FromBase64String(s);
    }
}
