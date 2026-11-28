using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>One registry value as it was before SI Remote wrote it, so that switching off puts it back exactly.</summary>
internal sealed class ExeBlockValue
{
    public string Name { get; set; } = "";
    public bool Existed { get; set; }
    /// <summary>"dword", "multi" or "other" (a kind SI Remote does not write itself: then it is never overwritten).</summary>
    public string Kind { get; set; } = "";
    public int Dword { get; set; }
    public List<string> Multi { get; set; } = new();
}

/// <summary>What SI Remote wrote for the program block, in <c>harden\exeblock.json</c>. Removing the block deletes exactly these keys and restores exactly these values.</summary>
internal sealed class ExeBlockRecord
{
    public bool On { get; set; }
    public bool Scripts { get; set; }
    public string At { get; set; } = "";
    /// <summary>The folders the administrator allows on top of the built-in ones (kept while the block is off, so the page can show them).</summary>
    public List<string> Exceptions { get; set; } = new();
    /// <summary>Keys (below HKLM) of the rules SI Remote created.</summary>
    public List<string> RuleKeys { get; set; } = new();
    /// <summary>Keys (below HKLM) that did not exist and were created to hold the rules; deleted again when empty, deepest first.</summary>
    public List<string> CreatedKeys { get; set; } = new();
    public List<ExeBlockValue> Previous { get; set; } = new();
}

/// <summary>
/// Programs in user folders (CONTRACT-2.1.md A3): Software Restriction Policies in the registry that stop people who are not administrators
/// from starting programs out of their Downloads, Desktop, temporary and roaming application folders.
/// Policy scope 1 = everybody except administrators (so the main administrator and the SI Remote services are never affected); the default level stays
/// "Unrestricted", and only path rules for those folders are "Disallowed". Rules SI Remote did not create are never touched; when the server already has
/// a Software Restriction Policy of its own with another default level, nothing is written. Never switched on automatically.
/// </summary>
internal static class ExeBlock
{
    const string Base = @"SOFTWARE\Policies\Microsoft\Windows\Safer";
    const string Ident = Base + @"\CodeIdentifiers";
    const int Unrestricted = 0x40000;      // 262144
    const int MaxExceptions = 30;
    const string RecordName = "exeblock.json";
    static readonly object Gate = new();
    static readonly object CacheGate = new();
    static bool cachedOn;
    static DateTime cachedAt = DateTime.MinValue;

    /// <summary>Folders where starting a program is stopped.</summary>
    public static readonly string[] Patterns =
    {
        @"%USERPROFILE%\Downloads\*",
        @"%USERPROFILE%\Desktop\*",
        @"%TEMP%\*",
        @"%LOCALAPPDATA%\Temp\*",
        @"%USERPROFILE%\AppData\Roaming\*",
    };

    /// <summary>Always allowed, whatever the administrator lists.</summary>
    public static readonly string[] AlwaysAllowed =
    {
        @"%ProgramFiles%\SIRemote*",
        @"%ProgramFiles%\SI Remote*",
        @"%ProgramData%\SIRemote\*",
    };

    // The default list of file types Windows checks, without shortcuts (LNK) and internet shortcuts (URL): those only point to programs, and a shortcut on the Desktop must keep working.
    static readonly string[] BaseTypes =
    {
        "ADE", "ADP", "BAS", "BAT", "CHM", "CMD", "COM", "CPL", "CRT", "EXE", "HLP", "HTA", "INF", "INS", "ISP", "MDB", "MDE", "MSC",
        "MSI", "MSP", "MST", "OCX", "PCD", "PIF", "REG", "SCR", "SHS", "VB", "WSC",
    };
    static readonly string[] ScriptTypes = { "PS1", "VBS", "JS", "JSE", "WSF" };
    static readonly string[] ValueNames = { "DefaultLevel", "PolicyScope", "TransparentEnabled", "AuthenticodeEnabled", "ExecutableTypes" };
    static readonly Regex BadChars = new(@"[\x00-\x1F<>|?""]", RegexOptions.Compiled);

    // ───────── stored record ─────────

    static ExeBlockRecord Load()
    {
        ExeBlockRecord? r = null;
        try { r = HardenStore.ReadJson<ExeBlockRecord>(RecordName); }
        catch (Exception) { r = null; }
        r ??= new ExeBlockRecord();
        r.Exceptions ??= new List<string>();
        r.RuleKeys ??= new List<string>();
        r.CreatedKeys ??= new List<string>();
        r.Previous ??= new List<ExeBlockValue>();
        return r;
    }

    static void Save(ExeBlockRecord r)
    {
        HardenStore.WriteJson(RecordName, r);
        lock (CacheGate) cachedAt = DateTime.MinValue;
    }

    /// <summary>True while the block is switched on (cached for 10 seconds; the part of /api/live).</summary>
    public static bool IsOn()
    {
        lock (CacheGate)
        {
            if (DateTime.UtcNow - cachedAt < TimeSpan.FromSeconds(10)) return cachedOn;
        }
        var on = false;
        try { on = Load().On; }
        catch (Exception) { on = false; }
        lock (CacheGate)
        {
            cachedOn = on;
            cachedAt = DateTime.UtcNow;
        }
        return on;
    }

    /// <summary>The "exeBlock" object of GET /api/harden.</summary>
    public static JsonObject Describe()
    {
        ExeBlockRecord r;
        lock (Gate) r = Load();
        var applied = false;
        try
        {
            if (r.On && r.RuleKeys.Count > 0)
            {
                using var k = Registry.LocalMachine.OpenSubKey(r.RuleKeys[0]);
                applied = k is not null;
            }
        }
        catch (Exception) { applied = false; }
        var patterns = new JsonArray();
        foreach (var p in Patterns) patterns.Add(p);
        var exceptions = new JsonArray();
        foreach (var e in r.Exceptions) exceptions.Add(e);
        var always = new JsonArray();
        foreach (var a in AlwaysAllowed) always.Add(a);
        return new JsonObject
        {
            ["on"] = r.On,
            ["applied"] = applied,
            ["patterns"] = patterns,
            ["exceptions"] = exceptions,
            ["alwaysAllowed"] = always,
            ["scripts"] = r.Scripts,
            ["note"] = "Takes effect the next time each person signs in. Administrators are never affected. Programs a person installed just for themselves (for example a browser or Teams in their own folder) may stop working until you add their folder as an exception.",
        };
    }

    /// <summary>A cleaned exception, or null when it is not a folder pattern SI Remote can write. "C:\Tools" becomes "C:\Tools\*".</summary>
    public static string? CleanException(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length < 3 || t.Length > 240 || BadChars.IsMatch(t)) return null;
        if (!t.Contains('\\')) return null;
        if (t.StartsWith(@"\\", StringComparison.Ordinal)) return null;   // network paths are not part of this
        if (!t.EndsWith("*", StringComparison.Ordinal))
        {
            if (!t.EndsWith("\\", StringComparison.Ordinal)) t += "\\";
            t += "*";
        }
        return t;
    }

    // ───────── switching ─────────

    /// <summary>Switches the block on (with the exceptions and the script types) or off. Returns a plain sentence when it cannot, else null.</summary>
    public static string? Apply(bool on, List<string>? exceptions, bool? scripts, string who)
    {
        lock (Gate)
        {
            var rec = Load();
            if (!on)
            {
                var problems = Revert(rec);
                rec.On = false;
                rec.RuleKeys.Clear();
                rec.CreatedKeys.Clear();
                rec.Previous.Clear();
                Save(rec);
                if (problems.Count > 0) return "The block was switched off, but " + problems[0] + " Details are in the log.";
                Log.Write($"programs in user folders: switched off by {who}");
                return null;
            }

            var keepExceptions = exceptions is null ? rec.Exceptions : new List<string>();
            if (exceptions is not null)
            {
                if (exceptions.Count > MaxExceptions) return $"You can allow up to {MaxExceptions} folders.";
                foreach (var raw in exceptions)
                {
                    var c = CleanException(raw);
                    if (c is null) return "\"" + Offenders.Clean(raw, 60) + "\" is not a folder on this server. Write it like C:\\Tools or %LOCALAPPDATA%\\Programs.";
                    if (!keepExceptions.Contains(c, StringComparer.OrdinalIgnoreCase)) keepExceptions.Add(c);
                }
            }
            var useScripts = scripts ?? rec.Scripts;

            // Start again from a clean state: take back what an earlier switch-on wrote, then write it fresh.
            var reverted = false;
            if (rec.On || rec.RuleKeys.Count > 0 || rec.CreatedKeys.Count > 0)
            {
                Revert(rec);
                rec.On = false;
                rec.RuleKeys.Clear();
                rec.CreatedKeys.Clear();
                rec.Previous.Clear();
                reverted = true;
            }

            string? refusal;
            try { refusal = ForeignPolicy(); }
            catch (Exception e)
            {
                if (reverted) Save(rec);   // the old rules are gone: the record must say so
                return "SI Remote could not read the Windows policies on this server (" + e.GetType().Name + ").";
            }
            if (refusal is not null)
            {
                if (reverted) Save(rec);
                return refusal;
            }

            rec.On = true;
            rec.Scripts = useScripts;
            rec.Exceptions = keepExceptions;
            rec.At = DateTimeOffset.Now.ToString("o");
            try
            {
                RememberAndCreate(rec);
                Save(rec);   // saved before anything is written, so a failure half way can still be taken back

                using (var k = Registry.LocalMachine.CreateSubKey(Ident, true))
                {
                    if (k is null) throw new InvalidOperationException("The policy key could not be opened.");
                    k.SetValue("DefaultLevel", Unrestricted, RegistryValueKind.DWord);
                    k.SetValue("PolicyScope", 1, RegistryValueKind.DWord);
                    k.SetValue("TransparentEnabled", 1, RegistryValueKind.DWord);
                    k.SetValue("AuthenticodeEnabled", 0, RegistryValueKind.DWord);
                    var types = new List<string>(BaseTypes);
                    if (useScripts) types.AddRange(ScriptTypes);
                    k.SetValue("ExecutableTypes", types.ToArray(), RegistryValueKind.MultiString);
                }
                foreach (var p in Patterns) AddRule(rec, "0", p, "SI Remote: no programs from user folders");
                foreach (var a in AlwaysAllowed) AddRule(rec, Unrestricted.ToString(), a, "SI Remote: always allowed");
                foreach (var x in rec.Exceptions) AddRule(rec, Unrestricted.ToString(), x, "SI Remote: allowed by the administrator");
                Save(rec);
                Log.Write($"programs in user folders: switched on by {who} ({rec.RuleKeys.Count} rules)");
                return null;
            }
            catch (Exception e)
            {
                Log.Write($"programs in user folders: could not be written ({e.GetType().Name}: {e.Message})");
                try
                {
                    Revert(rec);
                    rec.On = false;
                    rec.RuleKeys.Clear();
                    rec.CreatedKeys.Clear();
                    rec.Previous.Clear();
                    Save(rec);
                }
                catch (Exception) { /* the log has it */ }
                return "Windows would not accept the policy. Nothing was changed.";
            }
        }
    }

    /// <summary>Another Software Restriction Policy with its own default level is never overwritten.</summary>
    static string? ForeignPolicy()
    {
        using var k = Registry.LocalMachine.OpenSubKey(Ident);
        if (k is null) return null;
        var v = k.GetValue("DefaultLevel");
        if (v is null) return null;
        if (v is int level && level == Unrestricted) return null;
        return "This server already has Software Restriction Policies of its own. SI Remote does not change them.";
    }

    /// <summary>Records which keys exist and what the values were, then creates the containers that are missing.</summary>
    static void RememberAndCreate(ExeBlockRecord rec)
    {
        rec.Previous.Clear();
        using (var k = Registry.LocalMachine.OpenSubKey(Ident))
        {
            foreach (var name in ValueNames)
            {
                var v = new ExeBlockValue { Name = name };
                if (k is not null && k.GetValue(name) is { } value)
                {
                    v.Existed = true;
                    if (value is int i) { v.Kind = "dword"; v.Dword = i; }
                    else if (value is string[] arr) { v.Kind = "multi"; v.Multi = new List<string>(arr); }
                    else v.Kind = "other";
                }
                rec.Previous.Add(v);
            }
        }
        foreach (var key in new[]
                 {
                     Base, Ident, Ident + @"\0", Ident + @"\0\Paths", Ident + @"\" + Unrestricted, Ident + @"\" + Unrestricted + @"\Paths",
                 })
        {
            using var exists = Registry.LocalMachine.OpenSubKey(key);
            if (exists is null)
            {
                using var made = Registry.LocalMachine.CreateSubKey(key, true);
                rec.CreatedKeys.Add(key);
            }
        }
    }

    static void AddRule(ExeBlockRecord rec, string level, string pattern, string description)
    {
        var key = Ident + @"\" + level + @"\Paths\{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}";
        using var k = Registry.LocalMachine.CreateSubKey(key, true);
        if (k is null) throw new InvalidOperationException("A rule could not be written.");
        rec.RuleKeys.Add(key);
        k.SetValue("ItemData", pattern, RegistryValueKind.String);
        k.SetValue("SaferFlags", 0, RegistryValueKind.DWord);
        k.SetValue("Description", description, RegistryValueKind.String);
    }

    /// <summary>Deletes the rules SI Remote wrote, puts the values back, deletes the containers it made when they are empty. Returns what could not be done.</summary>
    static List<string> Revert(ExeBlockRecord rec)
    {
        var problems = new List<string>();
        foreach (var key in rec.RuleKeys)
        {
            try { Registry.LocalMachine.DeleteSubKeyTree(key, false); }
            catch (Exception e) { problems.Add("a rule could not be removed."); Log.Write($"programs in user folders: rule not removed ({e.GetType().Name})"); }
        }
        if (rec.Previous.Count > 0)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(Ident, true);
                if (k is not null)
                {
                    foreach (var v in rec.Previous)
                    {
                        try
                        {
                            if (!v.Existed) k.DeleteValue(v.Name, false);
                            else if (v.Kind == "dword") k.SetValue(v.Name, v.Dword, RegistryValueKind.DWord);
                            else if (v.Kind == "multi") k.SetValue(v.Name, v.Multi.ToArray(), RegistryValueKind.MultiString);
                        }
                        catch (Exception e) { problems.Add("a setting could not be put back."); Log.Write($"programs in user folders: value not restored ({e.GetType().Name})"); }
                    }
                }
            }
            catch (Exception e) { problems.Add("the settings could not be put back."); Log.Write($"programs in user folders: restore failed ({e.GetType().Name})"); }
        }
        for (var i = rec.CreatedKeys.Count - 1; i >= 0; i--)
        {
            try
            {
                var key = rec.CreatedKeys[i];
                using (var k = Registry.LocalMachine.OpenSubKey(key))
                {
                    if (k is null) continue;
                    if (k.SubKeyCount > 0 || k.ValueCount > 0) continue;
                }
                Registry.LocalMachine.DeleteSubKey(key, false);
            }
            catch (Exception) { /* a key that cannot be deleted stays; it is empty */ }
        }
        return problems;
    }

    /// <summary>Uninstall: takes the block off and forgets it. Never throws.</summary>
    public static void RemoveAll()
    {
        try
        {
            lock (Gate)
            {
                var rec = Load();
                if (rec.On || rec.RuleKeys.Count > 0 || rec.CreatedKeys.Count > 0)
                {
                    Revert(rec);
                    Log.Write("clean-up: the program block was taken off");
                }
                rec.On = false;
                rec.RuleKeys.Clear();
                rec.CreatedKeys.Clear();
                rec.Previous.Clear();
                Save(rec);
            }
        }
        catch (Exception e) { Log.Write($"clean-up: the program block could not be taken off ({e.GetType().Name}: {e.Message})"); }
    }
}
