using System.Text.Json;
using System.Text.Json.Serialization;

namespace SIRemote.Monitor;

// The 1.6 additions to the rules (policy.json). They are plain data: AccountsApi checks them, WorkspaceHost enforces them,
// the web pages and the phone app edit them through /api/account and /api/settings. See docs/CONTRACT-1.6-api.md §3.

/// <summary>One program that can be offered as a tile in the SI Remote workspace.</summary>
public sealed class WorkspaceApp
{
    public string Id { get; set; } = "";       // [a-z0-9_-]{1,24}
    public string Name { get; set; } = "";     // shown on the tile, up to 40 characters
    public string Path { get; set; } = "";     // full path of the .exe
    public string Args { get; set; } = "";     // optional command line, up to 200 characters
    public string Ini { get; set; } = "";      // 1–2 letters shown when the program's own icon cannot be read
}

/// <summary>Settings shared by every workspace user on this server.</summary>
public sealed class WorkspaceSettings
{
    public string Company { get; set; } = "";       // heading of the workspace; empty = the server's name
    public bool ShowNotice { get; set; } = true;     // the line "Your use of this server is recorded."
    public List<WorkspaceApp> Catalog { get; set; } = new();
}

/// <summary>A folder that a workspace user sees as a drive.</summary>
public sealed class FolderShare
{
    public string Name { get; set; } = "";       // label on the tile and the drive
    public string Path { get; set; } = "";       // existing folder on this server
    public string Letter { get; set; } = "Z";    // D–Z, unique for the person and not a real drive
    public string Access { get; set; } = "rw";   // rw | ro

    /// <summary>2.2: disk quota in MB for a read-and-write folder; 0 = none. Checked by AccountChecks (1..10000000, only for "rw"), enforced by QuotaGuard.</summary>
    [JsonPropertyName("quotaMb")]
    [JsonConverter(typeof(LenientInt))]
    public int QuotaMb { get; set; }
}

/// <summary>
/// Reads a whole number from JSON that a page may send as a number, a decimal (1536.0), a numeric string or null/empty (= 0). Anything
/// else reads as 0 instead of failing the whole save. Writes a plain number.
/// </summary>
internal sealed class LenientInt : JsonConverter<int>
{
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number:
                if (reader.TryGetInt32(out var n)) return n;
                var d = reader.GetDouble();
                return d is > int.MaxValue or < int.MinValue ? int.MaxValue : (int)Math.Round(d);
            case JsonTokenType.String:
                var text = (reader.GetString() ?? "").Trim();
                if (int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var i)) return i;
                if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f))
                    return f is > int.MaxValue or < int.MinValue ? int.MaxValue : (int)Math.Round(f);
                return 0;
            case JsonTokenType.StartObject:
            case JsonTokenType.StartArray:
                reader.Skip();
                return 0;
            default:
                return 0;      // null, true, false
        }
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

/// <summary>Days and hours in which a person may be signed in. The server's clock decides.</summary>
public sealed class WorkHours
{
    public bool On { get; set; }
    public bool[] Days { get; set; } = { true, true, true, true, true, true, false }; // Monday … Sunday
    public string From { get; set; } = "09:00";
    public string To { get; set; } = "19:00";
    public int WarnMinutes { get; set; } = 10;                                          // 5, 10 or 15
}

/// <summary>Which PCs a person may sign in from. Compared with the client name Remote Desktop reports.</summary>
public sealed class PcList
{
    public string Mode { get; set; } = "any";    // any | only
    [JsonPropertyName("list")]
    public List<string> Names { get; set; } = new();
    /// <summary>2.1: PCs by hardware identity (16 hex) with a display name. Names above stay supported for older rules.</summary>
    [JsonPropertyName("ids")]
    public List<PcRef> Ids { get; set; } = new();
}

/// <summary>2.1: one allowed PC, identified by its hardware id.</summary>
public sealed class PcRef
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";         // 16 hex characters
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";       // shown to administrators, up to 63 characters
}

/// <summary>Which events send an e-mail to the admins (the five check boxes in Security).</summary>
public sealed class MailKinds
{
    public bool M1 { get; set; } = true;   // Remote Desktop is open to the internet          → alert "port-open"
    public bool M2 { get; set; }           // someone signs in without SI Remote              → alert "direct-signin" (4.6: off by default)
    public bool M3 { get; set; } = true;   // 20 or more sign-ins fail within 10 minutes      → alert "failed-signins"
    public bool M4 { get; set; } = true;   // the SI Remote link is down for 5 minutes        → alert "link-down"
    public bool M5 { get; set; } = true;   // a PC key is about to expire (14 days before)    → sent by the Worker ("key-expiry")
    public List<string> To { get; set; } = new();   // 4.6: this server's e-mails go only to these addresses (up to 5); empty = the admins as before
    public static List<string> CleanTo(IEnumerable<string>? list) =>
        (list ?? Array.Empty<string>()).Select(x => (x ?? "").Trim().ToLowerInvariant())
            .Where(x => x.Length <= 254 && System.Text.RegularExpressions.Regex.IsMatch(x, @"^[^\s@<>""',;]{1,64}@[a-z0-9.-]{1,190}\.[a-z]{2,}$"))
            .Distinct().Take(5).ToList();

    public bool M2Off46 { get; set; }      // 4.6: set once the "without SI Remote" e-mail was switched off at the update
}

/// <summary>Switches of the Security tab.</summary>
public sealed class SecurityPolicy
{
    public bool TestBeforeClosing { get; set; } = true;
    public bool LinkWatchdog { get; set; } = true;
    public bool AutoBlock { get; set; }                  // 4.9: off — the 24-hour blocks are replaced by the permanent ones of the Wrong passwords rules (BruteGuard)
    public bool AutoBlockOff49 { get; set; }             // 4.9: set once AutoBlock was switched off at the update
    public bool ShowNetwork { get; set; }                // 1.9: the Network page (off unless the main administrator switches it on)
    public MailKinds Mail { get; set; } = new();
    public List<string> Blocked { get; set; } = new();   // addresses blocked by hand (until unblocked)
}

/// <summary>1.9: how many people may be signed in at one time. Enforced by SeatGuard.</summary>
public sealed class SeatPolicy
{
    public int Max { get; set; }                         // 0 = no limit, up to 1000
    public bool ExemptAdmins { get; set; } = true;       // administrators are not counted and never signed out
}
