using System.Text.Json;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>The two switches of "One session per person" (CONTRACT-2.4-updates.md). Changed on the Security tab by the main administrator.</summary>
internal sealed class SingleSettings
{
    public bool On { get; set; } = true;        // one session per person
    public bool Takeover { get; set; } = true;  // true: a new sign-in takes over (the older session is signed out); false: the new sign-in is refused
}

/// <summary>
/// 2.4.2: one session per person. Three parts, all in this class:
/// 1. The Windows policy <c>HKLM\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services\fSingleSessionPerUser = 1</c> ("Restrict Remote Desktop Services
///    users to a single Remote Desktop Services session"), written while the switch is on so that Windows itself reconnects a second sign-in to the
///    existing session. What was there before is remembered in <c>&lt;DataDir&gt;\harden\single.json</c> next to the settings and put back exactly when the
///    switch is turned off or SI Remote is removed — the same rules as <see cref="RdpTuning"/>: a value somebody else changed since is left alone.
/// 2. The monitor loop (<see cref="Tick"/>, every 2 seconds from Enforcer.Tick): when one person has two or more sessions that are Active or Connected
///    (the policy was bypassed, or is not in place yet), the older ones are signed out (takeover on) or the newer ones (takeover off), with an Activity
///    row that names the PCs. A session whose PC name changes (Windows took it over) gets an Activity row too. Administrators are exempt.
/// 3. <see cref="Busy"/>: with takeover off, the password pre-check (<see cref="AuthCheck"/>) refuses a sign-in while that person is signed in from another PC
///    (code "busy"). Read by the link service as well as the monitor, so the settings live in a file, never only in memory.
/// Every call is safe from any thread; nothing throws.
/// </summary>
internal static class SingleSession
{
    public const string PolicyKey = RdpTuning.PolicyKey;
    public const string ValueName = "fSingleSessionPerUser";
    const int ValueOn = 1;
    const string FileName = "single.json";
    const int WarnSeconds = 10;

    /// <summary>The file harden\single.json: the switches and what the registry had before SI Remote wrote the policy.</summary>
    sealed class State
    {
        public SingleSettings Settings { get; set; } = new SingleSettings();
        public bool Written { get; set; }           // SI Remote wrote the value (so Restore has something to put back)
        public bool Had { get; set; }               // there was a value before
        public string Kind { get; set; } = "DWord"; // DWord or String
        public string Old { get; set; } = "";
    }

    static readonly object Gate = new object();
    static readonly JsonSerializerOptions FileJson = new JsonSerializerOptions { WriteIndented = true };
    static State? cached;
    static DateTime cachedAt = DateTime.MinValue;

    // ───────── the file ─────────

    static State Load()
    {
        lock (Gate)
        {
            // the link service and the monitor both read it: a change by the monitor is seen within 5 seconds
            if (cached is not null && (DateTime.UtcNow - cachedAt).TotalSeconds < 5) return cached;
            cachedAt = DateTime.UtcNow;
            try
            {
                var text = HardenStore.ReadText(FileName);
                var state = string.IsNullOrWhiteSpace(text) ? null : JsonSerializer.Deserialize<State>(text, FileJson);
                state ??= new State();
                state.Settings ??= new SingleSettings();
                cached = state;
            }
            catch (Exception e)
            {
                Log.Write($"one session per person: the file could not be read ({e.GetType().Name})");
                cached = new State();
            }
            return cached;
        }
    }

    static bool Save(State state)
    {
        lock (Gate)
        {
            try
            {
                HardenStore.WriteText(FileName, JsonSerializer.Serialize(state, FileJson));
                cached = state;
                cachedAt = DateTime.UtcNow;
                return true;
            }
            catch (Exception e)
            {
                Log.Write($"one session per person: the file could not be written ({e.GetType().Name})");
                return false;
            }
        }
    }

    public static SingleSettings ReadSettings()
    {
        var s = Load().Settings;
        return new SingleSettings { On = s.On, Takeover = s.Takeover };
    }

    /// <summary>
    /// Stores new switches and writes or puts back the Windows policy accordingly. Returns a sentence that says what went wrong, or null.
    /// The settings are saved even when Windows refuses the registry change (the loop still works; the policy is tried again at the next start).
    /// </summary>
    public static string? SaveSettings(SingleSettings next, string who)
    {
        var state = Load();
        var before = state.Settings;
        var changed = before.On != next.On || before.Takeover != next.Takeover;
        state.Settings = new SingleSettings { On = next.On, Takeover = next.Takeover };
        if (!Save(state)) return "SI Remote could not save this setting. Try again.";
        resetAsked = true;   // the loop forgets what it did under the previous switches (read in Tick, never here)
        if (changed) Log.Write($"one session per person: {(next.On ? "on" : "off")}, {(next.Takeover ? "a new sign-in takes over" : "a new sign-in is refused")} (changed by {who})");
        string error;
        var worked = next.On ? Apply(out error) : Restore(out error);
        return worked ? null : error;
    }

    // ───────── the Windows policy (one DWORD, remembered and put back like RdpTuning) ─────────

    static int? ReadDword()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PolicyKey);
            if (key is null) return null;
            var value = key.GetValue(ValueName, null);
            if (value is int i && key.GetValueKind(ValueName) == RegistryValueKind.DWord) return i;
            return null;
        }
        catch { return null; }
    }

    /// <summary>True when the switch is on and the value is in the registry as written.</summary>
    public static bool IsApplied() => Load().Settings.On && ReadDword() == ValueOn;

    /// <summary>Writes fSingleSessionPerUser = 1, remembering what was there (once). False with a sentence when Windows would not.</summary>
    public static bool Apply(out string error)
    {
        error = "";
        try
        {
            var state = Load();
            using var key = Registry.LocalMachine.CreateSubKey(PolicyKey, true);
            if (key is null)
            {
                error = "Windows would not let SI Remote change this setting.";
                return false;
            }
            if (!state.Written)
            {
                var current = key.GetValue(ValueName, null);
                if (current is null) { state.Had = false; state.Kind = "DWord"; state.Old = ""; }
                else
                {
                    var kind = key.GetValueKind(ValueName);
                    if (kind == RegistryValueKind.DWord && current is int number) { state.Had = true; state.Kind = "DWord"; state.Old = number.ToString(); }
                    else if (kind == RegistryValueKind.String && current is string text) { state.Had = true; state.Kind = "String"; state.Old = text; }
                    else
                    {
                        Log.Write($"one session per person: {ValueName} has a kind of value SI Remote does not replace; left as it is");
                        error = "Windows has an unexpected value here that SI Remote will not replace.";
                        return false;
                    }
                }
                state.Written = true;
                // remembered first: if Windows stops in the middle, switching off still knows what to put back
                if (!Save(state))
                {
                    error = "SI Remote could not save what it needs to switch this off again, so nothing was changed.";
                    return false;
                }
            }
            if (ReadDword() != ValueOn)
            {
                key.SetValue(ValueName, ValueOn, RegistryValueKind.DWord);
                Log.Write("one session per person: the Windows policy was written (takes effect at the next sign-in)");
            }
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"one session per person: the Windows policy could not be written ({e.GetType().Name})");
            error = "Windows would not let SI Remote change this setting.";
            return false;
        }
    }

    /// <summary>Puts back what was there before SI Remote wrote the value. A value somebody else changed since is left alone.</summary>
    public static bool Restore(out string error)
    {
        error = "";
        try
        {
            var state = Load();
            if (!state.Written) return true;
            using var key = Registry.LocalMachine.OpenSubKey(PolicyKey, true);
            if (key is not null)
            {
                var current = key.GetValue(ValueName, null);
                if (current is null) { /* already gone */ }
                else if (!(current is int number && number == ValueOn))
                    Log.Write($"one session per person: {ValueName} was changed by somebody else; left as it is");
                else if (!state.Had) key.DeleteValue(ValueName, false);
                else if (state.Kind == "String") key.SetValue(ValueName, state.Old, RegistryValueKind.String);
                else if (int.TryParse(state.Old, out var old)) key.SetValue(ValueName, old, RegistryValueKind.DWord);
                else key.DeleteValue(ValueName, false);
            }
            state.Written = false;
            state.Had = false;
            state.Kind = "DWord";
            state.Old = "";
            Save(state);
            Log.Write("one session per person: the Windows policy was put back");
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"one session per person: the Windows policy could not be put back ({e.GetType().Name})");
            error = "Windows would not let SI Remote put back this setting. Try again.";
            return false;
        }
    }

    /// <summary>At start (monitor only): when the switch is on (the default) but the value is missing, write it again; when off, make sure nothing of ours is left.</summary>
    public static void Reapply()
    {
        try
        {
            var state = Load();
            if (state.Settings.On) { if (ReadDword() != ValueOn) Apply(out _); }
            else if (state.Written) Restore(out _);
        }
        catch { /* nothing to do */ }
    }

    /// <summary>Uninstall: puts the value back and deletes the file.</summary>
    public static void RemoveAll()
    {
        try
        {
            Restore(out _);
            HardenStore.DeleteFile(FileName);
            lock (Gate) { cached = null; }
        }
        catch (Exception e) { Log.Write($"one session per person: clean-up stopped ({e.GetType().Name})"); }
    }

    // ───────── the monitor loop ─────────

    // Only the enforcement loop touches these (one Tick at a time); SaveSettings only asks for a reset through the flag.
    static volatile bool resetAsked;
    static readonly HashSet<string> handled = new(StringComparer.Ordinal);                 // session keys already signed out (or being signed out)
    static readonly Dictionary<string, DateTime> deadlines = new(StringComparer.Ordinal);   // session key -> when it is signed out (after its notice)
    static readonly Dictionary<string, string> clients = new(StringComparer.Ordinal);       // session key -> the PC name seen last (to notice a take-over)

    sealed class Person
    {
        public string Name = "";
        public readonly List<Native.WtsSession> Sessions = new();
    }

    public static void Tick(Policy p, List<Native.WtsSession> sessions, Enforcer rules)
    {
        var settings = Load().Settings;
        var live = new HashSet<string>(StringComparer.Ordinal);
        if (resetAsked) { resetAsked = false; handled.Clear(); deadlines.Clear(); }
        if (!settings.On)
        {
            handled.Clear(); deadlines.Clear(); clients.Clear();
            return;
        }
        var now = DateTime.Now;
        var people = new Dictionary<string, Person>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sessions)
        {
            if (!Counts(s)) continue;
            var key = KeyOf(s);
            live.Add(key);
            // Windows took the session over for a sign-in from another PC (the policy at work): say so once
            var client = (s.Client ?? "").Trim();
            if (clients.TryGetValue(key, out var seen))
            {
                if (client.Length > 0 && seen.Length > 0 && !string.Equals(seen, client, StringComparison.OrdinalIgnoreCase))
                {
                    rules.Event(s.User, "One session", "Taken over", $"{s.User} signed in from {client}; the session from {seen} was taken over");
                    Log.Write($"one session per person: {s.User} signed in from {client} and took over the session from {seen}");
                }
            }
            if (client.Length > 0) clients[key] = client;

            if (Identity.AdminIfKnown(s.Domain, s.User) != false) continue;   // administrators, and people not known yet, are exempt
            var who = (string.IsNullOrEmpty(s.Domain) ? "" : s.Domain + "\\") + s.User;
            if (!people.TryGetValue(who, out var person)) people[who] = person = new Person { Name = s.User };
            person.Sessions.Add(s);
        }

        foreach (var person in people.Values)
        {
            if (person.Sessions.Count < 2) continue;
            // the newest session wins when a sign-in takes over; the oldest when a new sign-in is refused
            var ordered = person.Sessions.OrderBy(x => x.LogonTime ?? DateTime.MaxValue).ThenBy(x => x.Id).ToList();
            var keep = settings.Takeover ? ordered[ordered.Count - 1] : ordered[0];
            var keepPc = PcName(keep);
            foreach (var s in ordered)
            {
                if (s.Id == keep.Id) continue;
                var key = KeyOf(s);
                if (handled.Contains(key))
                {
                    if (deadlines.TryGetValue(key, out var due) && now >= due) { deadlines.Remove(key); SignOut(s, person.Name, keepPc, settings.Takeover, rules); }
                    continue;
                }
                handled.Add(key);
                if (settings.Takeover && s.State == Native.ConnectState.Active && Warn(s.Id, keepPc))
                {
                    deadlines[key] = now.AddSeconds(WarnSeconds);   // the person sees why before their programs close
                    continue;
                }
                SignOut(s, person.Name, keepPc, settings.Takeover, rules);
            }
        }

        handled.RemoveWhere(k => !live.Contains(k));
        foreach (var k in deadlines.Keys.Where(k => !live.Contains(k)).ToList()) deadlines.Remove(k);
        foreach (var k in clients.Keys.Where(k => !live.Contains(k)).ToList()) clients.Remove(k);
    }

    static void SignOut(Native.WtsSession s, string user, string keepPc, bool takeover, Enforcer rules)
    {
        var thisPc = PcName(s);
        if (!SessionTools.LogOff(s.Id)) return;
        var text = takeover
            ? $"{user} signed in from {keepPc}; the session from {thisPc} was signed out"
            : $"{user} tried to sign in from {thisPc} while signed in from {keepPc}; the new session was signed out";
        rules.Event(user, "One session", "Signed out", text);
        Log.Write("one session per person: " + text);
    }

    static bool Warn(int sessionId, string newPc)
    {
        try
        {
            return Workspace.Notices.Info(sessionId, "Signed in elsewhere",
                $"You signed in from {newPc}. This session will be signed out in {WarnSeconds} seconds. Save your work now.");
        }
        catch (Exception e) { Log.Write($"one session notice failed: {e.Message}"); return false; }
    }

    static bool Counts(Native.WtsSession s)
    {
        if (s.Id < 1) return false;
        if (s.State != Native.ConnectState.Active && s.State != Native.ConnectState.Connected) return false;
        if (string.IsNullOrEmpty(s.User)) return false;
        if (string.Equals(s.Station, "services", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    static string KeyOf(Native.WtsSession s) => $"{s.Id}:{s.LogonTime?.Ticks ?? 0}";

    /// <summary>The PC a session came from: the SI Remote name of the PC when it is known (PcIdentity), else the client name Windows has, else "another PC".</summary>
    static string PcName(Native.WtsSession s)
    {
        try
        {
            PcIdentity.Poke();
            var known = PcIdentity.ForSession(s.User, s.LogonTime);
            if (known is not null && !string.IsNullOrWhiteSpace(known.Name)) return known.Name.Trim();
        }
        catch { /* identity is optional */ }
        var client = (s.Client ?? "").Trim();
        return client.Length > 0 ? client : "another PC";
    }

    // ───────── the pre-check (takeover off) ─────────

    /// <summary>
    /// With "One session per person" on and take-over off: the name of the PC this person is signed in from (Active or Connected) when that is another PC
    /// than <paramref name="pcId"/>; null when the sign-in may go ahead (switch off, take-over on, no session, the same PC again, an administrator).
    /// The same PC signing in again is allowed, so a PC whose connection dropped gets back in. Never throws.
    /// </summary>
    public static string? Busy(string account, string? pcId)
    {
        try
        {
            var settings = Load().Settings;
            if (!settings.On || settings.Takeover) return null;
            var name = Identity.ShortName(account);
            if (name.Length == 0) return null;
            foreach (var s in Native.Sessions())
            {
                if (!Counts(s) || !string.Equals(Identity.ShortName(s.User), name, StringComparison.OrdinalIgnoreCase)) continue;
                var domain = string.IsNullOrEmpty(s.Domain) ? Environment.MachineName : s.Domain;
                if (Identity.IsAdministrator(domain, s.User)) return null;
                DeviceInfoRow? known = null;
                try { PcIdentity.Poke(); known = PcIdentity.ForSession(s.User, s.LogonTime); } catch { known = null; }
                if (known is not null && BruteGuard.IsHardwareId(pcId) && string.Equals(known.Id, pcId, StringComparison.OrdinalIgnoreCase)) return null;
                return PcName(s);
            }
            return null;
        }
        catch (Exception e)
        {
            Log.Write($"one session per person: the busy check failed ({e.GetType().Name})");
            return null;
        }
    }

    public static string BusyText(string pc) => $"This account is already signed in from {pc}. Sign out there first, or ask your administrator.";
}
