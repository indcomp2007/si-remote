using System.Text.Json;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>
/// "Smooth display" (CONTRACT-2.1.md section C4): a few documented Remote Desktop Services policy values under
/// HKLM\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services that make the remote screen faster to start and smoother.
/// What was there before is remembered in &lt;data folder&gt;\harden\tuning.json and put back exactly when the switch is turned off
/// or SI Remote is removed. A value somebody else has changed since is left alone. Changes reach a person at the next sign-in.
/// Every call is safe from any thread; nothing throws.
/// </summary>
internal static class RdpTuning
{
    public const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";

    /// <summary>One policy value this switch writes (always a DWORD).</summary>
    internal sealed class Item
    {
        public string Name { get; }
        public int Value { get; }
        public string Text { get; }
        public Item(string name, int value, string text) { Name = name; Value = value; Text = text; }
    }

    /// <summary>
    /// bEnumerateHWBeforeSW (policy "Use hardware graphics adapters for all Remote Desktop Services sessions"; 1 = enabled) and
    /// SelectTransport (policy "Select RDP transport protocols"; 1 = use only TCP, because SI Remote carries Remote Desktop over TCP and
    /// the attempt to open a UDP path only delays the start).
    /// </summary>
    public static readonly Item[] Items =
    {
        new Item("bEnumerateHWBeforeSW", 1, "Use the graphics card for every sign-in (when the server has one)."),
        new Item("SelectTransport", 1, "Use only TCP, so the start does not wait for a UDP attempt."),
    };

    /// <summary>What the page may say about timing.</summary>
    public const string Note = "Takes effect at the next sign-in.";

    /// <summary>One value as it was before SI Remote wrote it.</summary>
    internal sealed class Remembered
    {
        public string Name { get; set; } = "";
        public bool Had { get; set; }
        public string Kind { get; set; } = "DWord";   // DWord or String
        public string Old { get; set; } = "";
    }

    /// <summary>The file &lt;data folder&gt;\harden\tuning.json.</summary>
    internal sealed class State
    {
        public bool On { get; set; }
        public List<Remembered> Saved { get; set; } = new List<Remembered>();
    }

    /// <summary>One row of the answer of /api/tuning.</summary>
    internal sealed class Row
    {
        public string Name = "";
        public int Value;
        public int? Was;
        public string Text = "";
    }

    static readonly object Gate = new object();
    static readonly JsonSerializerOptions FileJson = new JsonSerializerOptions { WriteIndented = true };

    static string Dir => Path.Combine(ServerConfig.DataDir, "harden");
    static string FilePath => Path.Combine(Dir, "tuning.json");

    // ───────── the remembered state ─────────

    static State Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new State();
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(FilePath), FileJson);
            if (state is null) return new State();
            state.Saved ??= new List<Remembered>();
            return state;
        }
        catch (Exception e)
        {
            Log.Write($"the smooth display file could not be read ({e.GetType().Name})");
            return new State();
        }
    }

    static bool Save(State state)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, FileJson));
            File.Move(temp, FilePath, true);
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"the smooth display file could not be written ({e.GetType().Name})");
            return false;
        }
    }

    // ───────── reading ─────────

    static int? ReadDword(string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PolicyKey);
            if (key is null) return null;
            var value = key.GetValue(name, null);
            if (value is int i && key.GetValueKind(name) == RegistryValueKind.DWord) return i;
            return null;
        }
        catch { return null; }
    }

    /// <summary>True when the switch is on (as remembered).</summary>
    public static bool IsOn()
    {
        lock (Gate) { return Load().On; }
    }

    /// <summary>True when the switch is on and every value is in the registry as written.</summary>
    public static bool IsApplied()
    {
        lock (Gate)
        {
            var state = Load();
            if (!state.On) return false;
            return AllInPlace(state);
        }
    }

    static bool AllInPlace(State state)
    {
        foreach (var item in Items)
        {
            // a value that could not be taken over (it was not a plain number) is not part of what was written
            if (!state.Saved.Any(s => s.Name == item.Name)) continue;
            if (ReadDword(item.Name) != item.Value) return false;
        }
        return true;
    }

    /// <summary>The rows for the page: what is written (or would be) and what was there before.</summary>
    public static List<Row> Rows()
    {
        lock (Gate)
        {
            var state = Load();
            var rows = new List<Row>();
            foreach (var item in Items)
            {
                var row = new Row { Name = item.Name, Value = item.Value, Text = item.Text };
                if (state.On)
                {
                    var saved = state.Saved.FirstOrDefault(s => s.Name == item.Name);
                    if (saved is not null && saved.Had && saved.Kind == "DWord" && int.TryParse(saved.Old, out var old)) row.Was = old;
                }
                else row.Was = ReadDword(item.Name);
                rows.Add(row);
            }
            return rows;
        }
    }

    // ───────── switching ─────────

    /// <summary>Writes the values (remembering what was there). False with a sentence when it did not work.</summary>
    public static bool Apply(out string error)
    {
        lock (Gate)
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
                var todo = new List<Item>();
                foreach (var item in Items)
                {
                    if (state.Saved.Any(s => s.Name == item.Name)) { todo.Add(item); continue; }
                    var current = key.GetValue(item.Name, null);
                    if (current is null)
                    {
                        state.Saved.Add(new Remembered { Name = item.Name, Had = false, Kind = "DWord", Old = "" });
                        todo.Add(item);
                        continue;
                    }
                    var kind = key.GetValueKind(item.Name);
                    if (kind == RegistryValueKind.DWord && current is int number)
                    {
                        state.Saved.Add(new Remembered { Name = item.Name, Had = true, Kind = "DWord", Old = number.ToString() });
                        todo.Add(item);
                    }
                    else if (kind == RegistryValueKind.String && current is string text)
                    {
                        state.Saved.Add(new Remembered { Name = item.Name, Had = true, Kind = "String", Old = text });
                        todo.Add(item);
                    }
                    else Log.Write($"smooth display: {item.Name} has a kind of value SI Remote does not replace; left as it is");
                }
                state.On = true;
                // remembered first: if Windows stops in the middle, switching off still knows what to put back
                if (!Save(state))
                {
                    error = "SI Remote could not save what it needs to switch this off again, so nothing was changed.";
                    return false;
                }
                foreach (var item in todo) key.SetValue(item.Name, item.Value, RegistryValueKind.DWord);
                Log.Write("smooth display switched on");
                return true;
            }
            catch (Exception e)
            {
                Log.Write($"smooth display could not be switched on ({e.GetType().Name})");
                error = "Windows would not let SI Remote change this setting.";
                return false;
            }
        }
    }

    /// <summary>Puts back what was there before. A value somebody else changed since is left alone.</summary>
    public static bool Restore(out string error)
    {
        lock (Gate)
        {
            error = "";
            try
            {
                var state = Load();
                var allDone = true;
                using var key = Registry.LocalMachine.OpenSubKey(PolicyKey, true);
                foreach (var saved in state.Saved)
                {
                    var item = Items.FirstOrDefault(i => i.Name == saved.Name);
                    if (item is null || key is null) continue;
                    try
                    {
                        var current = key.GetValue(saved.Name, null);
                        if (current is null) continue;                                     // already gone
                        if (!(current is int number && number == item.Value))
                        {
                            Log.Write($"smooth display: {saved.Name} was changed by somebody else; left as it is");
                            continue;
                        }
                        if (!saved.Had) key.DeleteValue(saved.Name, false);
                        else if (saved.Kind == "String") key.SetValue(saved.Name, saved.Old, RegistryValueKind.String);
                        else if (int.TryParse(saved.Old, out var old)) key.SetValue(saved.Name, old, RegistryValueKind.DWord);
                    }
                    catch (Exception e)
                    {
                        allDone = false;
                        Log.Write($"smooth display: {saved.Name} could not be put back ({e.GetType().Name})");
                    }
                }
                if (!allDone)
                {
                    error = "Windows would not let SI Remote put back every setting. Try again.";
                    return false;
                }
                state.On = false;
                state.Saved = new List<Remembered>();
                if (!Save(state))
                {
                    // never leave "on" on disk after the values were put back: the start-up check would write them again
                    try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { /* nothing more to do */ }
                }
                Log.Write("smooth display switched off");
                return true;
            }
            catch (Exception e)
            {
                Log.Write($"smooth display could not be switched off ({e.GetType().Name})");
                error = "Windows would not let SI Remote change this setting.";
                return false;
            }
        }
    }

    /// <summary>At start: when the switch is on but a value has gone (a policy refresh, an administrator), write it again.</summary>
    public static void Reapply()
    {
        try
        {
            lock (Gate)
            {
                var state = Load();
                if (!state.On || AllInPlace(state)) return;
            }
            Apply(out _);
        }
        catch { /* nothing to do */ }
    }

    /// <summary>Uninstall: puts everything back and deletes the file.</summary>
    public static void RemoveAll()
    {
        try
        {
            Restore(out _);
            lock (Gate)
            {
                if (File.Exists(FilePath)) File.Delete(FilePath);
            }
        }
        catch (Exception e) { Log.Write($"smooth display: clean-up stopped ({e.GetType().Name})"); }
    }
}
