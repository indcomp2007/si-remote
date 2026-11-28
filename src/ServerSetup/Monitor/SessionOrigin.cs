using System.Globalization;
using System.Net;

namespace SIRemote.Monitor;

/// <summary>
/// How a session reached this server. SI Remote's link hands Remote Desktop over on this computer itself, so Windows records an empty,
/// local or loopback address for sessions that came through SI Remote. Any other address is a direct connection to the Remote Desktop port.
/// The address is the one of the session's last Logon or Reconnect event (Store, sign-in history).
/// </summary>
internal static class SessionOrigin
{
    static readonly object Gate = new();
    static Dictionary<string, LoginEvent>? latest;   // "session|user" → that session's last Logon/Reconnect
    static Store? builtFor;
    static DateTime builtAt;

    /// <summary>("link", "") or ("direct", the address the session came from).</summary>
    public static (string Via, string Address) Of(Store store, int sessionId, string user)
    {
        try
        {
            var name = Identity.ShortName(user ?? "");
            if (sessionId < 0 || name.Length == 0) return ("link", "");
            Latest(store).TryGetValue(Key(sessionId, name), out var e);
            var address = (e?.Address ?? "").Trim();
            return IsLocal(address) ? ("link", "") : ("direct", address);
        }
        catch (Exception ex)
        {
            Log.Write($"how a session connected could not be read: {ex.Message}");
            return ("link", "");
        }
    }

    /// <summary>Empty, "-", "LOCAL", "::1", "127.0.0.1" (and any other loopback address) mean this computer, i.e. through SI Remote.</summary>
    static bool IsLocal(string address)
    {
        if (address.Length == 0 || address == "-" || address == "::1" || address == "127.0.0.1" ||
            address.Equals("LOCAL", StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(address, out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return IPAddress.IsLoopback(ip);
    }

    /// <summary>The last Logon/Reconnect of every session in the sign-in history. Built at most every 15 seconds (the history itself is read every minute).</summary>
    static Dictionary<string, LoginEvent> Latest(Store store)
    {
        lock (Gate)
        {
            if (latest is not null && ReferenceEquals(builtFor, store) && DateTime.UtcNow - builtAt < TimeSpan.FromSeconds(15)) return latest;
        }
        var map = new Dictionary<string, LoginEvent>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in store.Logins(31))   // newest first, so the first one seen for a session is its last
        {
            if (e.Session is not int id || (e.Kind != "Logon" && e.Kind != "Reconnect")) continue;
            map.TryAdd(Key(id, e.User), e);
        }
        lock (Gate)
        {
            latest = map;
            builtFor = store;
            builtAt = DateTime.UtcNow;
        }
        return map;
    }

    static string Key(int sessionId, string user) =>
        sessionId.ToString(CultureInfo.InvariantCulture) + "|" + Identity.ShortName(user);
}
