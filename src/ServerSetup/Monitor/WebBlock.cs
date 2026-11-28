using System.Text.Json.Nodes;

namespace SIRemote.Monitor;

/// <summary>The website filter of this server, stored in <c>harden\webfilter.json</c>.</summary>
internal sealed class WebBlockRecord
{
    public bool On { get; set; }
    public bool Adult { get; set; } = true;                 // block the built-in adult list
    public List<string> Blocked { get; set; } = new();      // the administrator's own domains
    public List<string> Allowed { get; set; } = new();      // domains never blocked (even if in the adult list)
    public string At { get; set; } = "";
    public string By { get; set; } = "";
}

/// <summary>
/// 2.9: the website content filter of the <b>server itself</b> (the sessions people run on it). It blocks sites through the Windows hosts file
/// (<see cref="WebFilter"/>): the built-in adult list and the administrator's own domains, minus the allowed ones. Switched on and off from the
/// Security tab, like the program block. The PCs have their own filter, carried in the device rules (<see cref="DeviceWebFilter"/>), so a
/// server and its PCs are filtered the same way when the administrator sets both.
/// </summary>
internal static class WebBlock
{
    const string RecordName = "webfilter.json";
    const int MaxDomains = 5000;
    static readonly object Gate = new();

    static WebBlockRecord Load()
    {
        WebBlockRecord? r = null;
        try { r = HardenStore.ReadJson<WebBlockRecord>(RecordName); } catch { r = null; }
        r ??= new WebBlockRecord();
        r.Blocked ??= new List<string>();
        r.Allowed ??= new List<string>();
        return r;
    }

    static void Save(WebBlockRecord r) => HardenStore.WriteJson(RecordName, r);

    public static bool IsOn() { try { return Load().On; } catch { return false; } }

    /// <summary>Re-applies the filter from the stored settings (at start-up and after a change). Never throws.</summary>
    public static void Reapply()
    {
        try
        {
            lock (Gate)
            {
                var r = Load();
                WebFilter.Apply(r.On ? WebFilter.Resolve(r.Adult, r.Blocked, r.Allowed) : Array.Empty<string>());
            }
        }
        catch (Exception e) { Log.Write($"website filter: could not be re-applied ({e.GetType().Name})"); }
    }

    /// <summary>The "webBlock" object of GET /api/harden.</summary>
    public static JsonObject Describe()
    {
        WebBlockRecord r; int applied;
        lock (Gate) { r = Load(); applied = WebFilter.Count(); }
        var blocked = new JsonArray(); foreach (var d in r.Blocked) blocked.Add(d);
        var allowed = new JsonArray(); foreach (var d in r.Allowed) allowed.Add(d);
        return new JsonObject
        {
            ["on"] = r.On,
            ["adult"] = r.Adult,
            ["adultCount"] = WebFilter.AdultList().Count,
            ["blocked"] = blocked,
            ["allowed"] = allowed,
            ["appliedCount"] = applied,
            ["at"] = r.At,
            ["note"] = "Blocks the sites for everyone who uses this server, in every browser. It takes a few seconds; a page already open may need to be reloaded. The built-in list covers well-known adult sites; add your own below.",
        };
    }

    /// <summary>
    /// POST /api/webblock {on, adult, blocked:[...], allowed:[...]}: saves and applies. Fields left out keep their value. Returns a plain sentence
    /// when something is wrong (a bad domain), else null.
    /// </summary>
    public static string? Apply(bool? on, bool? adult, List<string>? blocked, List<string>? allowed, string who)
    {
        lock (Gate)
        {
            var r = Load();
            if (blocked is not null)
            {
                if (blocked.Count > MaxDomains) return $"You can block up to {MaxDomains} sites of your own.";
                var clean = new List<string>();
                foreach (var raw in blocked)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var c = WebFilter.CleanDomain(raw);
                    if (c is null) return "\"" + Offenders.Clean(raw, 60) + "\" is not a website address like youtube.com.";
                    if (!clean.Contains(c, StringComparer.OrdinalIgnoreCase)) clean.Add(c);
                }
                r.Blocked = clean;
            }
            if (allowed is not null)
            {
                var clean = new List<string>();
                foreach (var raw in allowed)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var c = WebFilter.CleanDomain(raw);
                    if (c is null) return "\"" + Offenders.Clean(raw, 60) + "\" is not a website address like example.com.";
                    if (!clean.Contains(c, StringComparer.OrdinalIgnoreCase)) clean.Add(c);
                }
                r.Allowed = clean;
            }
            if (adult is not null) r.Adult = adult.Value;
            if (on is not null) r.On = on.Value;
            r.At = DateTimeOffset.Now.ToString("o");
            r.By = who;
            var domains = r.On ? WebFilter.Resolve(r.Adult, r.Blocked, r.Allowed) : new List<string>();
            try { WebFilter.Apply(domains); }
            catch (Exception e)
            {
                Log.Write($"website filter: could not be written ({e.GetType().Name})");
                return "The website filter could not be written to this server (" + e.GetType().Name + ").";
            }
            Save(r);
            Log.Write($"website filter: {(r.On ? "on" : "off")} by {who} (adult {(r.Adult ? "on" : "off")}, {r.Blocked.Count} own, {r.Allowed.Count} allowed → {domains.Count} blocked)");
            return null;
        }
    }

    /// <summary>Uninstall: removes the filter from the hosts file and forgets it. Never throws.</summary>
    public static void RemoveAll()
    {
        try { lock (Gate) { WebFilter.Clear(); var r = Load(); r.On = false; Save(r); } Log.Write("clean-up: the website filter was removed"); }
        catch (Exception e) { Log.Write($"clean-up: the website filter could not be removed ({e.GetType().Name})"); }
    }
}
