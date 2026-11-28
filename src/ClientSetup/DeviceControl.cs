using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace SIRemote;

// SI Remote 2.6 (DEVICE): device control on the PC.
//
//   * The connector service (SYSTEM) reads the rules and commands each server sends in the check-in answer (DeviceRules / DeviceCommand),
//     aggregates them across servers, and writes one directive file (%ProgramData%\SIRemote\device.json) for the per-user helper. It also
//     collects the hardware/software inventory (which needs SYSTEM), performs shutdown / restart / sign-out, and uploads the screenshots the
//     helper spooled: a direct server over its own loopback port (the SIRS1 branch of the server's DirectListener), a tunnel server to the
//     SI Remote service (POST /api/pc/shot). It reports back the inventory, the theft-lock position and the screenshot count.  (see DeviceState)
//   * The per-user helper (SIRemote.exe --device, started at every sign-in like --usb-watch) reads the directive and shows the permanent
//     banner "This PC is monitored by <client>" while screenshots are on, captures the screen on the interval and spools the JPEG, shows the
//     full-screen theft-lock window (and keeps the PC locked), and shows the countdown / message windows.  (see DeviceHelper)
//
// The banner is mandatory whenever screenshots are on: there is no silent mode. A screenshot is only ever taken while it is shown.

// ───────────────────────── what the check-in answer carries ─────────────────────────

/// <summary>2.6: the device-control rules a PC should apply (the server default merged with this PC's own row; the service sends them only while Local control is on).</summary>
internal sealed record DeviceRules(int Rev, bool ShotsOn, int ShotsEveryMin, bool LockOn, string LockText, string LockPhone, int InvEveryHours)
{
    // 2.9: the website content filter for this PC (hosts file; the SYSTEM service applies it)
    public bool WebOn { get; init; }
    public bool WebAdult { get; init; }
    public List<string> WebBlocked { get; init; } = new();
    public List<string> WebAllowed { get; init; } = new();

    public static DeviceRules? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("rules", out var r) || r.ValueKind != JsonValueKind.Object) return null;
        var rev = (int)Math.Clamp(Jx.Long(r, "rev") ?? 0, 0, int.MaxValue);
        var shots = r.TryGetProperty("screenshots", out var ss) && ss.ValueKind == JsonValueKind.Object ? ss : default;
        var shotsOn = shots.ValueKind == JsonValueKind.Object && shots.TryGetProperty("on", out var so) && so.ValueKind == JsonValueKind.True;
        var every = (int)Math.Clamp(shots.ValueKind == JsonValueKind.Object ? (Jx.Long(shots, "everyMin") ?? 15) : 15, 1, 240);
        var lockOn = false;
        var lockText = "";
        var lockPhone = "";
        if (r.TryGetProperty("lock", out var lk) && lk.ValueKind == JsonValueKind.Object)
        {
            lockOn = lk.TryGetProperty("on", out var lo) && lo.ValueKind == JsonValueKind.True;
            lockText = Jx.Str(lk, "text");
            lockPhone = Jx.Str(lk, "phone");
        }
        var invHours = (int)Math.Clamp(r.TryGetProperty("inventory", out var iv) && iv.ValueKind == JsonValueKind.Object ? (Jx.Long(iv, "everyHours") ?? 24) : 24, 0, 168);
        bool webOn = false, webAdult = false;
        var webBlocked = new List<string>();
        var webAllowed = new List<string>();
        if (r.TryGetProperty("web", out var wf) && wf.ValueKind == JsonValueKind.Object)
        {
            webOn = wf.TryGetProperty("on", out var wo) && wo.ValueKind == JsonValueKind.True;
            webAdult = wf.TryGetProperty("adult", out var wa) && wa.ValueKind == JsonValueKind.True;
            foreach (var key in new[] { "blocked", "allowed" })
                if (wf.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var d in arr.EnumerateArray())
                        if (d.ValueKind == JsonValueKind.String) { var c = WebFilter.CleanDomain(d.GetString()); if (c is not null) (key == "blocked" ? webBlocked : webAllowed).Add(c); }
        }
        return new DeviceRules(rev, shotsOn, every, lockOn, lockText, lockPhone, invHours) { WebOn = webOn, WebAdult = webAdult, WebBlocked = webBlocked, WebAllowed = webAllowed };
    }
}

/// <summary>2.6: one command a PC must run (its id is acknowledged once it has run).</summary>
internal sealed record DeviceCommand(string Id, string Kind, string? At, string? Text, string By)
{
    static readonly HashSet<string> Kinds = new() { "shutdown", "restart", "signout", "lock", "unlock", "screenshot", "inventory", "message", "wipe" };

    public static List<DeviceCommand>? ParseList(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("commands", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<DeviceCommand>();
        foreach (var c in arr.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            var id = Jx.Str(c, "id");
            var kind = Jx.Str(c, "kind");
            if (id.Length == 0 || !Kinds.Contains(kind)) continue;
            var at = c.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
            var text = c.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            list.Add(new DeviceCommand(id, kind, at, text, Jx.Str(c, "by")));
            if (list.Count >= 50) break;
        }
        return list;
    }
}

// ───────────────────────── the directive the helper reads ─────────────────────────

/// <summary>
/// The one file the connector service writes for the per-user helper: what the banner should say, whether screenshots are on and how often,
/// the theft-lock state, a one-shot message / countdown, and the servers to spool screenshots for. Stored at %ProgramData%\SIRemote\device.json,
/// which every user can read; the helper re-reads it when it changes. Nothing secret is in it.
/// </summary>
internal sealed class DeviceDirective
{
    public bool ShotsOn { get; set; }
    public int ShotsEveryMin { get; set; } = 15;
    public string Banner { get; set; } = "";
    public bool LockOn { get; set; }
    public string LockText { get; set; } = "";
    public string LockPhone { get; set; } = "";
    /// <summary>A one-shot pop-up message ("id|text"); "" = none. The helper shows it once per new id.</summary>
    public string Message { get; set; } = "";
    /// <summary>A one-shot countdown: "id|kind|deadlineUnixMs|text"; "" = none. The helper shows the countdown; the service performs the action.</summary>
    public string Countdown { get; set; } = "";
    /// <summary>Changes whenever a "screenshot now" was asked for; the helper captures once per new value.</summary>
    public long ShotNonce { get; set; }
    /// <summary>2.9: a remote-help session waiting for the person's answer or running ("" = none), who asks, whether mouse and keyboard were asked for, its secret.</summary>
    public string AssistId { get; set; } = "";
    public string AssistBy { get; set; } = "";
    public bool AssistControl { get; set; }
    public string AssistSecret { get; set; } = "";

    public static string Path => System.IO.Path.Combine(ClientConfig.DataDir, "device.json");

    public Dictionary<string, object?> ToJson() => new()
    {
        ["shotsOn"] = ShotsOn, ["everyMin"] = ShotsEveryMin, ["banner"] = Banner,
        ["lockOn"] = LockOn, ["lockText"] = LockText, ["lockPhone"] = LockPhone,
        ["message"] = Message, ["countdown"] = Countdown, ["shotNonce"] = ShotNonce,
        ["assistId"] = AssistId, ["assistBy"] = AssistBy, ["assistControl"] = AssistControl, ["assistSecret"] = AssistSecret,
    };

    public static DeviceDirective Load()
    {
        var d = new DeviceDirective();
        try
        {
            if (!File.Exists(Path)) return d;
            using var doc = JsonDocument.Parse(File.ReadAllText(Path));
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return d;
            d.ShotsOn = r.TryGetProperty("shotsOn", out var s) && s.ValueKind == JsonValueKind.True;
            d.ShotsEveryMin = (int)Math.Clamp(Jx.Long(r, "everyMin") ?? 15, 1, 240);
            d.Banner = Jx.Str(r, "banner");
            d.LockOn = r.TryGetProperty("lockOn", out var l) && l.ValueKind == JsonValueKind.True;
            d.LockText = Jx.Str(r, "lockText");
            d.LockPhone = Jx.Str(r, "lockPhone");
            d.Message = Jx.Str(r, "message");
            d.Countdown = Jx.Str(r, "countdown");
            d.ShotNonce = Jx.Long(r, "shotNonce") ?? 0;
            d.AssistId = Jx.Str(r, "assistId");
            d.AssistBy = Jx.Str(r, "assistBy");
            d.AssistControl = r.TryGetProperty("assistControl", out var ac) && ac.ValueKind == JsonValueKind.True;
            d.AssistSecret = Jx.Str(r, "assistSecret");
        }
        catch { /* a missing or damaged directive means "do nothing" */ }
        return d;
    }

    /// <summary>Writes the directive (service only). True when it changed on disk.</summary>
    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(ClientConfig.DataDir);
            var text = JsonSerializer.Serialize(ToJson());
            if (File.Exists(Path) && File.ReadAllText(Path) == text) return false;
            var tmp = Path + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, Path, true);
            return true;
        }
        catch (Exception e) { Log.Write($"device directive not written ({e.GetType().Name})"); return false; }
    }

    /// <summary>Removes the directive, the spool and the helper's report (uninstall).</summary>
    public static void Clear()
    {
        try { File.Delete(Path); } catch { }
        try { if (Directory.Exists(DeviceSpool.UserDir)) Directory.Delete(DeviceSpool.UserDir, true); } catch { }
    }
}

// ───────────────────────── the screenshot spool (helper writes, service uploads) ─────────────────────────

/// <summary>The folder the helper (a standard user) drops captured screenshots into and the service uploads from. It lives under a writable subfolder the installer opens to users.</summary>
internal static class DeviceSpool
{
    /// <summary>The one subfolder of the data directory that standard users may write (the spool and the helper's report). The rest stays administrator-only.</summary>
    public static string UserDir => Path.Combine(ClientConfig.DataDir, "device-user");
    public static string Dir => Path.Combine(UserDir, "shots-out");

    /// <summary>Creates the writable subfolder and lets users write to it (the helper runs as the person). Service/installer only; never throws.</summary>
    public static void EnsureDir()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var di = new DirectoryInfo(UserDir);
            var sec = di.GetAccessControl();
            var flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Modify, flags, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
        }
        catch (Exception e) { Log.Write($"screenshot spool permissions: {e.GetType().Name}"); }
    }

    /// <summary>Drops one JPEG for the service to upload. Best effort; never throws.</summary>
    public static void Drop(byte[] jpeg)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var name = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".jpg";
            var tmp = Path.Combine(Dir, name + ".tmp");
            File.WriteAllBytes(tmp, jpeg);
            File.Move(tmp, Path.Combine(Dir, name), true);
        }
        catch (Exception e) { Log.Write($"screenshot not spooled ({e.GetType().Name})"); }
    }

    /// <summary>The spooled files, oldest first.</summary>
    public static List<string> Pending()
    {
        try { return Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.jpg").OrderBy(f => f).ToList() : new List<string>(); }
        catch { return new List<string>(); }
    }
}

/// <summary>A tiny report the helper writes for the service: where the PC is while locked (public address is added by the service), the Wi-Fi it is on, and whether it is locked now.</summary>
internal static class DeviceReport
{
    public static string Path => System.IO.Path.Combine(DeviceSpool.UserDir, "report.json");

    /// <summary>The helper writes the Wi-Fi SSID it is on (empty when not on Wi-Fi) and whether the lock window is up. Best effort.</summary>
    public static void Write(string wifi, bool locked)
    {
        try
        {
            Directory.CreateDirectory(ClientConfig.DataDir);
            File.WriteAllText(Path, JsonSerializer.Serialize(new Dictionary<string, object?> { ["wifi"] = wifi, ["locked"] = locked, ["at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }));
        }
        catch { /* the service falls back to no Wi-Fi */ }
    }

    public static (string Wifi, bool Locked)? Read()
    {
        try
        {
            if (!File.Exists(Path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(Path));
            var r = doc.RootElement;
            return (Jx.Str(r, "wifi"), r.TryGetProperty("locked", out var l) && l.ValueKind == JsonValueKind.True);
        }
        catch { return null; }
    }
}

// ───────────────────────── the inventory (collected by the service, SYSTEM) ─────────────────────────

/// <summary>Reads what this PC is: model, serial, CPU, RAM, disks, Windows, installed programs, BitLocker and antivirus. Everything is best effort; a part that cannot be read is simply left out.</summary>
internal static class DeviceInventory
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx { public uint Length; public uint MemoryLoad; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual; }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    public static Dictionary<string, object?> Collect()
    {
        var hw = Safe(() => HardwareId.Collect());
        var o = new Dictionary<string, object?>
        {
            ["model"] = hw?.Model ?? "",
            ["os"] = hw?.Os ?? "",
            ["name"] = hw?.Name ?? SafeStr(() => Environment.MachineName),
            ["serial"] = SafeStr(ReadBiosSerial),
            ["cpu"] = SafeStr(() => ReadReg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString").Trim()),
            ["ramGb"] = RamGb(),
            ["lastUser"] = SafeStr(LastUser),   // the service runs as SYSTEM: Environment.UserName would say "SYSTEM"
            ["disks"] = Disks(),
            ["ips"] = Ips(),
            ["printers"] = Printers(),
            ["bitlocker"] = SafeStr(BitLocker),
            ["av"] = SafeStr(Antivirus),
            ["programs"] = Programs(),
            ["chassis"] = SafeStr(Chassis),   // 2.8: "laptop" (has a battery) or "desktop", for the PCs & laptops list
        };
        return o;
    }

    /// <summary>2.8: a PC with a system battery is a laptop (or tablet); one without is a desktop. "" when Windows does not say.</summary>
    static string Chassis()
    {
        var st = System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus;
        if (st == System.Windows.Forms.BatteryChargeStatus.Unknown) return "";
        return st.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) ? "desktop" : "laptop";
    }

    static int RamGb()
    {
        try { var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() }; return GlobalMemoryStatusEx(ref m) ? (int)Math.Round(m.TotalPhys / 1073741824.0) : 0; }
        catch { return 0; }
    }

    static List<Dictionary<string, object?>> Disks()
    {
        var list = new List<Dictionary<string, object?>>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try { if (d.DriveType != DriveType.Fixed || !d.IsReady) continue; list.Add(new Dictionary<string, object?> { ["drive"] = d.Name.TrimEnd('\\'), ["freeGb"] = Math.Round(d.TotalFreeSpace / 1073741824.0, 1), ["totalGb"] = Math.Round(d.TotalSize / 1073741824.0, 1) }); }
                catch { }
            }
        }
        catch { }
        return list;
    }

    static List<string> Ips()
    {
        var list = new List<string>();
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !ua.Address.ToString().StartsWith("169.254")) list.Add(ua.Address.ToString());
            }
        }
        catch { }
        return list.Distinct().Take(8).ToList();
    }

    static List<string> Printers()
    {
        var list = new List<string>();
        try { foreach (string p in System.Drawing.Printing.PrinterSettings.InstalledPrinters) list.Add(p); }
        catch { }
        return list.Take(20).ToList();
    }

    /// <summary>Installed programs from the Uninstall keys (64- and 32-bit), de-duplicated by name.</summary>
    static List<Dictionary<string, object?>> Programs()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<Dictionary<string, object?>>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var k = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (k is null) continue;
                foreach (var name in k.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = k.OpenSubKey(name);
                        if (sub?.GetValue("DisplayName") is not string dn || dn.Length == 0) continue;
                        if (sub.GetValue("SystemComponent") is int sc && sc == 1) continue;
                        if (!seen.Add(dn)) continue;
                        list.Add(new Dictionary<string, object?> { ["name"] = Cut(dn, 120), ["version"] = Cut(Convert.ToString(sub.GetValue("DisplayVersion")) ?? "", 40), ["publisher"] = Cut(Convert.ToString(sub.GetValue("Publisher")) ?? "", 80) });
                    }
                    catch { }
                    if (list.Count >= 400) break;
                }
            }
            catch { }
        }
        return list.OrderBy(p => (string)(p["name"] ?? ""), StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string BitLocker()
    {
        // Registry only (no WMI needed): the OS drive's protection status is not in the registry, so report whether BitLocker is present/on for C: via manage-bde is avoided; use the well-known policy/volume key when available.
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\BitLockerStatus");
            if (k?.GetValue("BootStatus") is int b) return b == 1 ? "on" : "off";
        }
        catch { }
        return "";
    }

    static string Antivirus()
    {
        // SecurityCenter2 is a WMI namespace; read it through the System.Management types when the package is present. Wrapped so a PC without it just reports no antivirus.
        try { return SecurityCenterAv(); }
        catch { return ""; }
    }

    /// <summary>The display name of the registered antivirus from the Windows Security Center (WMI root\SecurityCenter2). "" when none or not readable.</summary>
    static string SecurityCenterAv()
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName FROM AntiVirusProduct");
            foreach (var mo in searcher.Get())
            {
                var name = Convert.ToString(mo["displayName"]) ?? "";
                if (name.Length > 0) return Cut(name, 80);
            }
        }
        catch { }
        return "";
    }

    /// <summary>The account that last signed in at this PC's screen (Windows keeps it for the sign-in screen), "DOMAIN\name" or ".\name".</summary>
    static string LastUser()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI");
            return Cut((Convert.ToString(k?.GetValue("LastLoggedOnUser")) ?? "").Trim(), 120);
        }
        catch { return ""; }
    }

    static string ReadBiosSerial()
    {
        try { return ReadReg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemSerialNumber").Trim(); }
        catch { return ""; }
    }

    static string ReadReg(string path, string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(path);
        return Convert.ToString(k?.GetValue(name)) ?? "";
    }

    static string Cut(string s, int max) => s.Length <= max ? s : s.Substring(0, max);
    static T? Safe<T>(Func<T> f) where T : class { try { return f(); } catch { return null; } }
    static string SafeStr(Func<string> f) { try { return f() ?? ""; } catch { return ""; } }
}

// ───────────────────────── the service side: aggregate rules, run commands, write the directive, report back ─────────────────────────

/// <summary>
/// Holds what the servers told this PC to do (<see cref="Apply"/>), writes the one directive the helper reads (<see cref="WriteDirective"/>),
/// runs the commands that need SYSTEM (inventory, shutdown / restart / sign-out, wipe), uploads the screenshots the helper spooled
/// (<see cref="FlushSpoolAsync"/>), and builds the report and the acknowledgements each server's next check-in carries (<see cref="Outgoing"/>).
/// All state is in the connector service; the helper only ever reads the directive and drops screenshots.
/// </summary>
internal static class DeviceState
{
    static readonly object Gate = new();
    static readonly Dictionary<string, DeviceRules> Rules = new();
    static readonly Dictionary<string, List<string>> AckPending = new();   // command ids run, to acknowledge at the next check-in
    static readonly HashSet<string> Ran = new();                            // command ids already acted on (so a repeat is not run twice)
    static readonly HashSet<string> SentInv = new();                        // servers that already have the current inventory
    static readonly Dictionary<string, AssistOffer> Assists = new();        // 2.9: remote help a server's admin asked for (per server)
    static Dictionary<string, object?>? Inventory;
    static DateTime lastInvUtc = DateTime.MinValue;
    static int shotsSent;
    // a scheduled power action the helper is counting down to
    static string powerKind = "";
    static string powerText = "";
    static DateTime powerAt = DateTime.MaxValue;
    static long powerId;
    // one-shot helper directives
    static string messageOut = "";
    static long shotNonce;
    // a lock/unlock command: null = the rules decide; true/false = the command's state until the rules agree with it
    static bool? lockCommand;
    static string lockCommandText = "";
    // 2.9: the power action has its own timer (it no longer waits for the next check-in), and the pending power action and lock command are kept
    // on disk (device-pending.json, SYSTEM only), so a restart of the service or of the PC does not forget them
    static System.Threading.Timer? powerTimer;
    static bool pendingLoaded;
    static string PendingPath => System.IO.Path.Combine(ClientConfig.DataDir, "device-pending.json");

    sealed class Pending
    {
        public string PowerKind { get; set; } = "";
        public string PowerText { get; set; } = "";
        public long PowerAtMs { get; set; }
        public long PowerId { get; set; }
        public bool? LockCommand { get; set; }
        public string LockText { get; set; } = "";
    }

    /// <summary>Writes what is pending (caller holds Gate). Best effort: a failure only means a restart forgets it.</summary>
    static void SavePending()
    {
        try
        {
            var p = new Pending { PowerKind = powerKind, PowerText = powerText, PowerAtMs = powerKind.Length > 0 ? new DateTimeOffset(DateTime.SpecifyKind(powerAt, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : 0,
                PowerId = powerId, LockCommand = lockCommand, LockText = lockCommandText };
            if (p.PowerKind.Length == 0 && p.LockCommand is null) { try { File.Delete(PendingPath); } catch { } return; }
            File.WriteAllText(PendingPath, JsonSerializer.Serialize(p));
        }
        catch (Exception e) { Log.Write($"device pending state not saved ({e.GetType().Name})"); }
    }

    /// <summary>Reads what was pending before the service (re)started, once (caller holds Gate). A power action more than 10 minutes overdue is dropped.</summary>
    static void LoadPending()
    {
        if (pendingLoaded) return;
        pendingLoaded = true;
        try
        {
            if (!File.Exists(PendingPath)) return;
            var p = JsonSerializer.Deserialize<Pending>(File.ReadAllText(PendingPath));
            if (p is null) return;
            if (p.LockCommand is bool lk) { lockCommand = lk; lockCommandText = p.LockText ?? ""; Log.Write($"theft lock {(lk ? "on" : "off")} kept from before the restart"); }
            if (p.PowerKind is "shutdown" or "restart" or "signout" && p.PowerAtMs > 0)
            {
                var at = DateTimeOffset.FromUnixTimeMilliseconds(p.PowerAtMs).UtcDateTime;
                if (DateTime.UtcNow - at > TimeSpan.FromMinutes(10)) Log.Write($"a {p.PowerKind} from before the restart is too old and is not done");
                else
                {
                    powerKind = p.PowerKind; powerText = p.PowerText ?? ""; powerId = p.PowerId;
                    powerAt = at < DateTime.UtcNow.AddSeconds(15) ? DateTime.UtcNow.AddSeconds(15) : at;   // the person still sees a short countdown
                    Log.Write($"{powerKind} kept from before the restart; it happens at {powerAt.ToLocalTime():HH:mm:ss}");
                    SchedulePower();
                }
            }
            SavePending();
        }
        catch (Exception e) { Log.Write($"device pending state not read ({e.GetType().Name})"); }
    }

    /// <summary>Arms the timer for the pending power action (caller holds Gate).</summary>
    static void SchedulePower()
    {
        powerTimer?.Dispose();
        var due = powerAt - DateTime.UtcNow;
        if (due < TimeSpan.Zero) due = TimeSpan.Zero;
        powerTimer = new System.Threading.Timer(_ => FirePower(), null, due, System.Threading.Timeout.InfiniteTimeSpan);
    }

    /// <summary>The timer ran out: does the power action now (if it is still pending and due) and clears the countdown for the helper.</summary>
    static void FirePower()
    {
        string kind;
        lock (Gate)
        {
            if (powerKind.Length == 0 || DateTime.UtcNow < powerAt.AddSeconds(-1)) return;
            kind = powerKind;
            powerKind = ""; powerAt = DateTime.MaxValue;
            SavePending();
        }
        Log.Write($"{kind}: the countdown ended, doing it now");
        try { Power.Do(kind); } catch (Exception e) { Log.Write($"power {kind}: {e.GetType().Name}: {e.Message}"); }
        try { WriteDirective(); } catch { }
    }

    /// <summary>Applies one server's check-in answer: stores its rules and runs any new commands. Safe to call from the ping loop.</summary>
    public static void Apply(ClientConfig cfg, PingAnswer answer)
    {
        var id = cfg.ServerId;
        lock (Gate)
        {
            LoadPending();
            if (answer.Rules is { } r) Rules[id] = r; else Rules.Remove(id);
            if (answer.Assist is { } assist) Assists[id] = assist; else Assists.Remove(id);   // 2.9: remote help
            if (answer.CareJson is { } careJson) CareSpool.WriteStatus(id, cfg.ShownName, careJson);   // 2.9: the answers to the Care requests
            foreach (var cmd in answer.Commands ?? Array.Empty<DeviceCommand>())
            {
                var key = id + ":" + cmd.Id;
                if (!Ran.Add(key)) { Ack(id, cmd.Id); continue; }   // seen before: just acknowledge again
                try { RunCommand(cfg, cmd); } catch (Exception e) { Log.Write($"[{id}] device command {cmd.Kind}: {e.GetType().Name}"); }
                Ack(id, cmd.Id);
            }
            if (Ran.Count > 4000) Ran.Clear();
        }
    }

    static void Ack(string serverId, string cmdId)
    {
        if (!AckPending.TryGetValue(serverId, out var list)) { list = new List<string>(); AckPending[serverId] = list; }
        if (!list.Contains(cmdId)) list.Add(cmdId);
    }

    /// <summary>Runs one command (already de-duplicated). Helper-facing kinds (lock, screenshot, message) are turned into directive state in <see cref="WriteDirective"/>.</summary>
    static void RunCommand(ClientConfig cfg, DeviceCommand cmd)
    {
        switch (cmd.Kind)
        {
            case "inventory":
                Inventory = DeviceInventory.Collect();
                lastInvUtc = DateTime.UtcNow;
                SentInv.Clear();
                Log.Write($"[{cfg.ServerId}] inventory collected on request");
                break;
            case "screenshot":
                shotNonce = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                break;
            case "message":
                messageOut = cmd.Id + "|" + (cmd.Text ?? "");
                break;
            case "shutdown":
            case "restart":
            case "signout":
                powerKind = cmd.Kind; powerText = cmd.Text ?? ""; powerAt = DateTime.UtcNow.AddSeconds(60); powerId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                Log.Write($"[{cfg.ServerId}] {cmd.Kind} in 60 seconds");
                SchedulePower();
                SavePending();
                break;
            case "lock":
            case "unlock":
                // a one-shot command sets the lock at once; it stays in force until the rules carry the same state (the service then owns it) or the opposite command comes
                lockCommand = cmd.Kind == "lock";
                lockCommandText = cmd.Text ?? "";
                Log.Write($"[{cfg.ServerId}] {(lockCommand == true ? "theft lock on" : "theft lock off")} by command");
                SavePending();
                break;
            case "wipe":
                try { SavedSignIn.ForgetAll(); Log.Write($"[{cfg.ServerId}] saved sign-ins wiped by command"); } catch (Exception e) { Log.Write($"wipe: {e.GetType().Name}"); }
                break;
        }
    }

    /// <summary>Writes the directive for the helper from the current rules. True when it changed. Also performs a due power action.</summary>
    public static bool WriteDirective()
    {
        DeviceDirective d = new();
        lock (Gate)
        {
            LoadPending();
            var on = Rules.Values.Where(r => r.ShotsOn).ToList();
            d.ShotsOn = on.Count > 0;
            d.ShotsEveryMin = on.Count > 0 ? on.Min(r => r.ShotsEveryMin) : 15;
            var lockRule = Rules.Values.FirstOrDefault(r => r.LockOn);
            d.LockOn = lockRule is not null;
            d.LockText = lockRule?.LockText ?? "";
            d.LockPhone = lockRule?.LockPhone ?? "";
            if (lockCommand is { } byCommand)
            {
                if (byCommand == d.LockOn) { lockCommand = null; SavePending(); }   // the rules caught up: they own the state from here
                else
                {
                    d.LockOn = byCommand;
                    if (byCommand && lockCommandText.Length > 0) d.LockText = lockCommandText;
                }
            }
            // the inventory on its interval (the shortest any server asked for; 0 = only on command)
            var invHours = Rules.Values.Where(r => r.InvEveryHours > 0).Select(r => r.InvEveryHours).DefaultIfEmpty(0).Min();
            if (invHours > 0 && (DateTime.UtcNow - lastInvUtc).TotalHours >= invHours)
            {
                lastInvUtc = DateTime.UtcNow;   // set first: a failure is not retried every check-in
                try { Inventory = DeviceInventory.Collect(); SentInv.Clear(); }
                catch (Exception e) { Log.Write($"inventory: {e.GetType().Name}"); }
            }
            d.Banner = BannerName();
            if (Assists.Values.FirstOrDefault() is { } offer)   // 2.9: remote help — the helper asks the person
            {
                d.AssistId = offer.Id; d.AssistBy = offer.By; d.AssistControl = offer.Control; d.AssistSecret = offer.Secret;
            }
            d.Message = messageOut;
            d.ShotNonce = shotNonce;
            if (powerKind.Length > 0) d.Countdown = powerId + "|" + powerKind + "|" + new DateTimeOffset(powerAt).ToUnixTimeMilliseconds() + "|" + powerText;
        }
        // a due power action (normally the timer does it first; this catches a timer that could not run)
        if (powerKind.Length > 0 && DateTime.UtcNow >= powerAt.AddSeconds(5)) { FirePower(); return true; }   // FirePower wrote the directive itself
        return d.Save();
    }

    static string lastWebSig = "\u0001";   // the website filter last written to the hosts file (so it is written only when it changes)

    /// <summary>
    /// 2.9: applies the website content filter to this PC's hosts file (SYSTEM service). The rule can come from several servers: the PC blocks what
    /// any of them blocks (the adult list if any asks for it, the union of their own domains), and a site is allowed only when it is on no server's
    /// blocked list and on the allowed list of every server that filters. Writes the file only when the set of blocked sites changes.
    /// </summary>
    public static void ApplyWebFilter()
    {
        List<DeviceRules> active;
        lock (Gate) active = Rules.Values.Where(r => r.WebOn).ToList();
        List<string> domains;
        if (active.Count == 0) domains = new List<string>();
        else
        {
            var adult = active.Any(r => r.WebAdult);
            var blocked = new List<string>();
            foreach (var r in active) blocked.AddRange(r.WebBlocked);
            // a site is allowed only when every filtering server allows it (and none blocks it outright)
            List<string>? allow = null;
            foreach (var r in active) allow = allow is null ? new List<string>(r.WebAllowed) : allow.Intersect(r.WebAllowed, StringComparer.OrdinalIgnoreCase).ToList();
            domains = WebFilter.Resolve(adult, blocked, (allow ?? new List<string>()).Except(blocked, StringComparer.OrdinalIgnoreCase));
        }
        var sig = string.Join("\n", domains);
        if (sig == lastWebSig) return;
        try { if (WebFilter.Apply(domains)) Log.Write($"website filter: {domains.Count} site(s) blocked on this PC"); lastWebSig = sig; }
        catch (Exception e) { Log.Write($"website filter: could not be written on this PC ({e.GetType().Name})"); }
    }

    /// <summary>The name shown in the banner: the name of a server that wants screenshots (people see who is monitoring). "this organisation" when none is known.</summary>
    static string BannerName()
    {
        foreach (var c in ClientConfig.LoadAll())
            if (Rules.TryGetValue(c.ServerId, out var r) && r.ShotsOn) return c.ShownName;
        return "this organisation";
    }

    /// <summary>2.9: the servers that manage this PC now (device control on): they get its browser history.</summary>
    public static List<string> Managed() { lock (Gate) return Rules.Keys.ToList(); }

    /// <summary>Whether any server currently wants screenshots (so the ping loop knows to upload spooled ones).</summary>
    public static bool AnyShots() { lock (Gate) return Rules.Values.Any(r => r.ShotsOn); }

    /// <summary>The report and the command acknowledgements for a server's next check-in. Clears the acknowledgements once returned.</summary>
    public static (object? Report, IReadOnlyList<string> Ack) Outgoing(string serverId)
    {
        lock (Gate)
        {
            var report = new Dictionary<string, object?>();
            if (Inventory is not null && !SentInv.Contains(serverId)) { report["inventory"] = Inventory; SentInv.Add(serverId); }
            report["shots"] = shotsSent;
            if (DeviceHistory.Batch(serverId) is { } visits) report["history"] = visits;   // 2.9: browser history to every server this PC is set up with
            if (CareSpool.Batch(serverId, ClientConfig.LoadAll().FirstOrDefault()?.ServerId ?? serverId) is { } care) report["care"] = care;   // 2.9: what people asked in the Care window
            var rep = DeviceReport.Read();
            if (rep is { } r && r.Locked) report["lock"] = new Dictionary<string, object?> { ["addr"] = "", ["wifi"] = r.Wifi, ["at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            var ack = AckPending.TryGetValue(serverId, out var list) && list.Count > 0 ? new List<string>(list) : new List<string>();
            if (list is not null) list.Clear();
            return (report.Count > 0 ? report : null, ack);
        }
    }

    /// <summary>Uploads the screenshots the helper spooled: a direct server over its loopback port, a tunnel server to the SI Remote service. Deletes each once it is away.</summary>
    public static async Task FlushSpoolAsync(IReadOnlyList<ClientConfig> servers, CancellationToken ct)
    {
        if (!AnyShots()) return;
        var targets = servers.Where(c => { lock (Gate) return Rules.TryGetValue(c.ServerId, out var r) && r.ShotsOn; }).ToList();
        if (targets.Count == 0) return;
        var pcId = "";
        try { pcId = HardwareId.Collect().Id; } catch { }
        foreach (var file in DeviceSpool.Pending())
        {
            if (ct.IsCancellationRequested) break;
            byte[] bytes;
            try { bytes = await File.ReadAllBytesAsync(file, ct); } catch { continue; }
            var anyOk = false;
            foreach (var c in targets)
            {
                try
                {
                    if (c.IsDirect && !c.IsLocalOnly) { if (await DeviceUpload.DirectAsync(c.LocalPort, pcId, bytes, ct)) anyOk = true; }   // 4.4.1: an organisation entry has no link; its screenshots go through the service
                    else if (ClientConfig.LoadDevice(c.ServerId) is { } dev && await Registration.UploadShotAsync(dev.Id, dev.Secret, pcId, bytes, ct)) anyOk = true;
                }
                catch (Exception e) { Log.Write($"[{c.ServerId}] screenshot upload: {e.GetType().Name}"); }
            }
            if (anyOk) { try { File.Delete(file); } catch { } lock (Gate) shotsSent++; }
            else break;   // the server is unreachable: keep the file and try next round
        }
    }

    /// <summary>At service start / stop or when no server wants device control: clears the directive so the helper stops.</summary>
    public static void Idle() { lock (Gate) { Rules.Clear(); messageOut = ""; } new DeviceDirective().Save(); try { ApplyWebFilter(); } catch { } }   // 2.9: a pending power action or lock command is not dropped here
}

/// <summary>Uploads one screenshot to a direct server over its loopback port: the magic "SIRS1\n", a JSON header line {pc,size}, then the bytes. The connector forwards it to the server's listener.</summary>
internal static class DeviceUpload
{
    public static async Task<bool> DirectAsync(int localPort, string pcId, byte[] jpeg, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            using var client = new TcpClient();
            try { client.NoDelay = true; } catch { }
            await client.ConnectAsync(System.Net.IPAddress.Loopback, localPort, cts.Token);
            using var stream = client.GetStream();
            var header = "SIRS1\n" + JsonSerializer.Serialize(new Dictionary<string, object?> { ["pc"] = pcId, ["size"] = jpeg.Length, ["v"] = 1 }) + "\n";
            var head = Encoding.UTF8.GetBytes(header);
            await stream.WriteAsync(head, cts.Token);
            await stream.WriteAsync(jpeg, cts.Token);
            await stream.FlushAsync(cts.Token);
            // read one short answer line (best effort)
            var buf = new byte[256];
            try { _ = await stream.ReadAsync(buf, cts.Token); } catch { }
            return true;
        }
        catch { return false; }
    }
}

/// <summary>Shuts down, restarts or signs the interactive user out after the helper's countdown. SYSTEM only.</summary>
internal static class Power
{
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSLogoffSession(IntPtr server, int sessionId, bool wait);

    [DllImport("kernel32.dll")]
    static extern uint WTSGetActiveConsoleSessionId();

    public static void Do(string kind)
    {
        if (kind == "signout")
        {
            var sid = (int)WTSGetActiveConsoleSessionId();
            if (sid < 0) { Log.Write("sign-out: nobody is signed in at the PC"); return; }
            var ok = WTSLogoffSession(IntPtr.Zero, sid, false);
            Log.Write(ok ? $"sign-out: session {sid} is being signed out" : $"sign-out of session {sid} failed (error {Marshal.GetLastWin32Error()})");
            return;
        }
        // 2.9: forced (/f): the person had the one-minute countdown; an open "Save changes?" must not stop it
        var arg = kind == "restart" ? "/r /f /t 0" : "/s /f /t 0";
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arg) { UseShellExecute = false, CreateNoWindow = true });
            if (p is not null && p.WaitForExit(15000) && p.ExitCode != 0) Log.Write($"shutdown.exe {arg} ended with code {p.ExitCode}");
            else Log.Write($"{(kind == "restart" ? "restart" : "shut down")}: started");
        }
        catch (Exception e) { Log.Write($"shutdown.exe {arg}: {e.Message}"); }
    }
}

// ───────────────────────── the per-user helper (SIRemote.exe --device) ─────────────────────────

/// <summary>
/// Started at every sign-in like the USB-drive notice. Reads the directive the service writes and does the parts that need the person's own
/// session: shows the permanent banner while screenshots are on, captures the screen on the interval and spools the picture, shows the
/// full-screen theft-lock window (and keeps the PC locked), and shows the countdown and message windows. It never has any secret of its own.
/// </summary>
internal sealed class DeviceHelperWindow : NativeWindow, IDisposable
{
    const int WsPopup = unchecked((int)0x80000000);
    const int WsExToolWindow = 0x00000080;

    [DllImport("user32.dll")]
    static extern bool LockWorkStation();

    readonly System.Windows.Forms.Timer poll = new() { Interval = 3000 };
    readonly System.Windows.Forms.Timer shots = new() { Interval = 60_000 };
    readonly System.Windows.Forms.Timer relock = new() { Interval = 2000 };
    readonly System.Windows.Forms.Timer report = new() { Interval = 30_000 };
    readonly System.Windows.Forms.Timer notice = new() { Interval = 10_000 };   // 2.7: the update notice (notice.json), every 10 seconds
    DeviceBanner? banner;
    UpdateToast? toast;
    string lastNotice = "";
    DeviceLock? lockWin;
    string lastMessage = "";
    string lastCountdown = "";
    long lastShotNonce;
    bool shotsOn;
    AssistHelper? assist;                                                         // 2.9: remote help
    string careSeen = "";                                                         // 2.9: the answers already shown as a toast
    int everyMin = 15;

    public DeviceHelperWindow()
    {
        CreateHandle(new CreateParams { Caption = "SI Remote Device", Style = WsPopup, ExStyle = WsExToolWindow });   // never shown
        poll.Tick += (_, _) => Safe(Apply);
        shots.Tick += (_, _) => Safe(TakeShot);
        relock.Tick += (_, _) => { if (lockWin is not null) { try { LockWorkStation(); } catch { } } };
        report.Tick += (_, _) => Safe(WriteReport);
        notice.Tick += (_, _) => Safe(CheckNotice);
        poll.Start(); report.Start(); notice.Start();
        assist = new AssistHelper(helperControl);
        careSeen = CareKey();
        Safe(Apply); Safe(WriteReport); Safe(CheckNotice);
    }

    static void Safe(Action a) { try { a(); } catch (Exception e) { Log.Write($"device helper: {e.GetType().Name}"); } }

    // 2.9: a hidden control on this thread, so background work (remote help) can come back to the UI thread
    readonly Control helperControl = CreateHelperControl();
    static Control CreateHelperControl() { var c = new Control(); c.CreateControl(); _ = c.Handle; return c; }

    /// <summary>2.9: the answers to this person's care requests, as one key (a new one shows a toast).</summary>
    static string CareKey() => string.Join("|", CareSpool.ReadStatus().Where(x => x.Reply.Length > 0 && (x.User.Length == 0 || string.Equals(x.User, Environment.UserName, StringComparison.OrdinalIgnoreCase))).Select(x => x.Id + x.Updated));

    void CheckCare()
    {
        var key = CareKey();
        if (key == careSeen) return;
        var before = careSeen;
        careSeen = key;
        var fresh = CareSpool.ReadStatus().FirstOrDefault(x => x.Reply.Length > 0 && !before.Contains(x.Id + x.Updated) && (x.User.Length == 0 || string.Equals(x.User, Environment.UserName, StringComparison.OrdinalIgnoreCase)));
        if (fresh is null) return;
        if (toast is not null && !toast.IsDisposed) toast.Close();
        toast = new UpdateToast($"Your request \"{fresh.Subject}\" was answered. Open SI Remote Care to read it.");
        toast.Show();
    }

    void Apply()
    {
        var d = DeviceDirective.Load();
        try { assist?.Update(d); } catch (Exception e) { Log.Write($"remote help: {e.GetType().Name}"); }   // 2.9
        try { CheckCare(); } catch (Exception e) { Log.Write($"care: {e.GetType().Name}"); }               // 2.9
        // the banner: shown whenever screenshots are on (never a silent mode)
        shotsOn = d.ShotsOn;
        everyMin = Math.Clamp(d.ShotsEveryMin, 1, 240);
        if (d.ShotsOn)
        {
            if (banner is null || banner.IsDisposed) { banner = new DeviceBanner(d.Banner); banner.Show(); }
            else banner.SetText(d.Banner);
            var ms = everyMin * 60_000;
            if (shots.Interval != ms) shots.Interval = ms;
            if (!shots.Enabled) { shots.Start(); TakeShot(); }   // take one at once so the gallery is not empty
        }
        else { shots.Stop(); banner?.Close(); banner = null; }
        // the theft lock
        if (d.LockOn)
        {
            if (lockWin is null || lockWin.IsDisposed) { lockWin = new DeviceLock(d.LockText, d.LockPhone); lockWin.Show(); try { LockWorkStation(); } catch { } relock.Start(); }
            else lockWin.SetText(d.LockText, d.LockPhone);
        }
        else { relock.Stop(); lockWin?.Close(); lockWin = null; }
        // a one-shot message
        if (d.Message.Length > 0 && d.Message != lastMessage)
        {
            lastMessage = d.Message;
            var text = d.Message.Contains('|') ? d.Message.Substring(d.Message.IndexOf('|') + 1) : d.Message;
            if (text.Length > 0) new DeviceMessage(text).Show();
        }
        // a one-shot countdown (the service performs the action; this only shows the warning)
        if (d.Countdown.Length > 0 && d.Countdown != lastCountdown)
        {
            lastCountdown = d.Countdown;
            var parts = d.Countdown.Split('|');
            if (parts.Length >= 3 && long.TryParse(parts[2], out var deadline))
                new DeviceCountdown(parts[1], DateTimeOffset.FromUnixTimeMilliseconds(deadline).LocalDateTime, parts.Length >= 4 ? parts[3] : "").Show();
        }
        else if (d.Countdown.Length == 0) lastCountdown = "";
    }

    void TakeShot()
    {
        if (!shotsOn || banner is null || banner.IsDisposed) return;   // only ever with the banner up
        var jpeg = DeviceCapture.AllScreensJpeg();
        if (jpeg.Length > 0) DeviceSpool.Drop(jpeg);
    }

    /// <summary>2.7: shows each new state of the automatic update once, as a toast bottom-right (see <see cref="UpdateNotice"/>).</summary>
    void CheckNotice()
    {
        var n = UpdateNotice.Read();
        if (n is null || n.Key == lastNotice) return;
        lastNotice = n.Key;
        if (UpdateNotice.ToastText(n) is not { } text) return;
        if (toast is not null && !toast.IsDisposed) toast.Close();
        toast = new UpdateToast(text);
        toast.Show();
        Log.Write($"update notice shown: {n.State} {n.Version}");
    }

    void WriteReport() => DeviceReport.Write(DeviceCapture.WifiSsid(), lockWin is not null && !lockWin.IsDisposed);

    public void Dispose()
    {
        poll.Dispose(); shots.Dispose(); relock.Dispose(); report.Dispose(); notice.Dispose();
        banner?.Dispose(); lockWin?.Dispose(); toast?.Dispose(); assist?.Dispose(); helperControl.Dispose();
        DestroyHandle();
    }

    public static void RunLoop()
    {
        using var mutex = new Mutex(true, @"Local\SIRemoteDevice", out var first);
        if (!first || ClientConfig.Load() is null) return;
        try { Log.FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "device.log"); } catch { }
        Application.ThreadException += (_, e) => Log.Write($"device helper: {e.Exception.GetType().Name}: {e.Exception.Message}");
        using var w = new DeviceHelperWindow();
        Application.Run();
    }
}

/// <summary>Captures the screen (all monitors) as one JPEG, and reads the Wi-Fi name. Nothing is kept; the bytes are handed straight to the spool.</summary>
internal static class DeviceCapture
{
    const int MaxWidth = 1600;
    const long Quality = 70L;

    public static byte[] AllScreensJpeg()
    {
        try
        {
            var bounds = Rectangle.Empty;
            foreach (var s in Screen.AllScreens) bounds = bounds.IsEmpty ? s.Bounds : Rectangle.Union(bounds, s.Bounds);
            if (bounds.Width <= 0 || bounds.Height <= 0) return Array.Empty<byte>();
            using var full = new Bitmap(bounds.Width, bounds.Height);
            using (var g = Graphics.FromImage(full)) g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
            Bitmap toSave = full;
            Bitmap? scaled = null;
            if (bounds.Width > MaxWidth)
            {
                var h = Math.Max(1, (int)Math.Round(bounds.Height * (MaxWidth / (double)bounds.Width)));
                scaled = new Bitmap(MaxWidth, h);
                using (var g = Graphics.FromImage(scaled)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; g.DrawImage(full, 0, 0, MaxWidth, h); }
                toSave = scaled;
            }
            using var ms = new MemoryStream();
            var enc = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Quality);   // qualified: System.Text.Encoder is in scope too
            if (enc is not null) toSave.Save(ms, enc, ep); else toSave.Save(ms, ImageFormat.Jpeg);
            scaled?.Dispose();
            return ms.ToArray();
        }
        catch (Exception e) { Log.Write($"screen capture: {e.GetType().Name}"); return Array.Empty<byte>(); }
    }

    public static string WifiSsid()
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), "wlan show interfaces")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi);
            if (p is null) return "";
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(4000);
            foreach (var line in text.Split('\n'))
            {
                var t = line.Trim();
                var i = t.IndexOf(':');
                if (i > 0 && t.Substring(0, i).Trim().Equals("SSID", StringComparison.OrdinalIgnoreCase))
                    return t.Substring(i + 1).Trim();
            }
        }
        catch { }
        return "";
    }
}

/// <summary>The permanent "This PC is monitored by …" strip, bottom-right, on top of everything. It does not take the keyboard focus.</summary>
internal sealed class DeviceBanner : Form
{
    const int WsExTopmost = 0x00000008;
    const int WsExToolWindow = 0x00000080;
    const int WsExNoActivate = 0x08000000;
    const int WmMouseActivate = 0x0021;
    const int MaNoActivate = 3;

    readonly Label label = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = Theme.F(9f, FontStyle.Bold) };

    public DeviceBanner(string who)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0x8A, 0x1C, 0x1C);
        ClientSize = new Size(300, 28);
        Controls.Add(label);
        SetText(who);
        var area = (Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty)).WorkingArea;
        Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
    }

    public void SetText(string who) { label.Text = "This PC is monitored by " + (string.IsNullOrWhiteSpace(who) ? "this organisation" : who); }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= WsExTopmost | WsExToolWindow | WsExNoActivate; return cp; }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate) { m.Result = (IntPtr)MaNoActivate; return; }
        base.WndProc(ref m);
    }
}

/// <summary>The full-screen theft-lock window: the message and a phone number, on top of everything, on every monitor's primary area.</summary>
internal sealed class DeviceLock : Form
{
    const int WsExTopmost = 0x00000008;
    readonly Label msg = new() { AutoSize = false, Dock = DockStyle.Top, Height = 160, TextAlign = ContentAlignment.BottomCenter, ForeColor = Color.White, Font = Theme.F(22f, FontStyle.Bold) };
    readonly Label phone = new() { AutoSize = false, Dock = DockStyle.Top, Height = 60, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = Theme.F(16f) };

    public DeviceLock(string text, string phoneText)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0x10, 0x10, 0x14);
        var area = (Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty)).Bounds;
        Bounds = area;
        Controls.Add(phone); Controls.Add(msg);
        SetText(text, phoneText);
    }

    public void SetText(string text, string phoneText)
    {
        msg.Text = string.IsNullOrWhiteSpace(text) ? "This PC has been locked. Please contact the owner to return it." : text;
        phone.Text = string.IsNullOrWhiteSpace(phoneText) ? "" : "Call " + phoneText;
    }

    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= WsExTopmost; return cp; } }
}

/// <summary>A plain message window the administrator sent. Closes when read.</summary>
internal sealed class DeviceMessage : Form
{
    public DeviceMessage(string text)
    {
        Text = "SI Remote";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false; MinimizeBox = false; TopMost = true;
        ClientSize = new Size(420, 160);
        var body = new Label { AutoSize = false, Dock = DockStyle.Fill, Padding = new Padding(18), Font = Theme.F(11f), Text = text };
        var ok = new Button { Text = "OK", Dock = DockStyle.Bottom, Height = 40 };
        ok.Click += (_, _) => Close();
        Controls.Add(body); Controls.Add(ok);
    }
}

/// <summary>A countdown to a shutdown, restart or sign-out the administrator asked for; the service performs the action at the deadline.</summary>
internal sealed class DeviceCountdown : Form
{
    readonly System.Windows.Forms.Timer tick = new() { Interval = 1000 };
    readonly Label line = new() { AutoSize = false, Dock = DockStyle.Fill, Padding = new Padding(18), TextAlign = ContentAlignment.MiddleCenter, Font = Theme.F(12f) };
    readonly DateTime deadline;
    readonly string verb;
    readonly string note;

    public DeviceCountdown(string kind, DateTime deadlineLocal, string note)
    {
        verb = kind == "restart" ? "restart" : kind == "signout" ? "sign you out" : "shut down";
        this.note = note;
        deadline = deadlineLocal;
        Text = "SI Remote";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false; MinimizeBox = false; TopMost = true;
        ClientSize = new Size(440, 170);
        Controls.Add(line);
        tick.Tick += (_, _) => Paint2();
        Paint2();
        tick.Start();
    }

    void Paint2()
    {
        var left = (int)Math.Max(0, Math.Round((deadline - DateTime.Now).TotalSeconds));
        line.Text = "This PC will " + verb + " in " + left + " second" + (left == 1 ? "" : "s") + ".\r\nSave your work now." + (note.Length > 0 ? "\r\n\r\n" + note : "");
        if (left <= 0) { tick.Stop(); Close(); }
    }

    protected override void Dispose(bool disposing) { if (disposing) tick.Dispose(); base.Dispose(disposing); }
}
