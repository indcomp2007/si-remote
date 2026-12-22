using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace SIRemote.Monitor;

/// <summary>
/// 4.17 (owner, 17 Dec 2026: "Windows did not accept that user name or password" for bk_user, with no reason anywhere): whether Windows lets the
/// account of a logon token sign in by Remote Desktop — the "Allow log on through Remote Desktop Services" right (normally Administrators and
/// Remote Desktop Users) and not the "Deny" one. The password check uses a network logon, which does not look at this right, so a user who is
/// not a Remote Desktop user passed the check and was then refused by Remote Desktop with no reason. Null when it cannot be told (never refuses
/// by mistake). Never throws.
/// </summary>
internal static class RdpRight
{
    static (DateTime At, HashSet<string> Allow, HashSet<string> Deny)? cache;
    static readonly object Gate = new();

    public static bool? Allowed(IntPtr token)
    {
        try
        {
            var rights = Rights();
            if (rights is null) return null;
            using var wi = new WindowsIdentity(token);
            var sids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (wi.User is not null) sids.Add(wi.User.Value);
            if (wi.Groups is not null) foreach (var g in wi.Groups) sids.Add(g.Value);
            if (sids.Overlaps(rights.Value.Deny)) return false;
            if (rights.Value.Allow.Count == 0) return null;   // nothing listed: cannot tell
            return sids.Overlaps(rights.Value.Allow);
        }
        catch (Exception) { return null; }
    }

    static (HashSet<string> Allow, HashSet<string> Deny)? Rights()
    {
        lock (Gate)
        {
            if (cache is { } c && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(5)) return (c.Allow, c.Deny);
            var allow = Accounts("SeRemoteInteractiveLogonRight");
            var deny = Accounts("SeDenyRemoteInteractiveLogonRight");
            if (allow is null || deny is null) return null;
            cache = (DateTime.UtcNow, allow, deny);
            return (allow, deny);
        }
    }

    // ───────── LSA ─────────
    [StructLayout(LayoutKind.Sequential)] struct LSA_UNICODE_STRING { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)] struct LSA_OBJECT_ATTRIBUTES { public int Length; public IntPtr RootDirectory, ObjectName; public uint Attributes; public IntPtr SecurityDescriptor, SecurityQualityOfService; }
    [DllImport("advapi32.dll")] static extern uint LsaOpenPolicy(IntPtr system, ref LSA_OBJECT_ATTRIBUTES attr, uint access, out IntPtr handle);
    [DllImport("advapi32.dll")] static extern uint LsaEnumerateAccountsWithUserRight(IntPtr handle, ref LSA_UNICODE_STRING right, out IntPtr buffer, out uint count);
    [DllImport("advapi32.dll")] static extern uint LsaFreeMemory(IntPtr buffer);
    [DllImport("advapi32.dll")] static extern uint LsaClose(IntPtr handle);
    const uint POLICY_LOOKUP_NAMES = 0x800, POLICY_VIEW_LOCAL_INFORMATION = 0x1, STATUS_NO_MORE_ENTRIES = 0x8000001A;

    static HashSet<string>? Accounts(string right)
    {
        var attr = new LSA_OBJECT_ATTRIBUTES { Length = Marshal.SizeOf<LSA_OBJECT_ATTRIBUTES>() };
        if (LsaOpenPolicy(IntPtr.Zero, ref attr, POLICY_LOOKUP_NAMES | POLICY_VIEW_LOCAL_INFORMATION, out var h) != 0) return null;
        var str = Marshal.StringToHGlobalUni(right);
        try
        {
            var us = new LSA_UNICODE_STRING { Buffer = str, Length = (ushort)(right.Length * 2), MaximumLength = (ushort)(right.Length * 2 + 2) };
            var rc = LsaEnumerateAccountsWithUserRight(h, ref us, out var buf, out var count);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rc == STATUS_NO_MORE_ENTRIES) return set;   // nobody holds it
            if (rc != 0) return null;
            try
            {
                for (var i = 0; i < count; i++)
                {
                    var p = Marshal.ReadIntPtr(buf, i * IntPtr.Size);   // LSA_ENUMERATION_INFORMATION { PSID Sid }
                    set.Add(new SecurityIdentifier(p).Value);
                }
            }
            finally { LsaFreeMemory(buf); }
            return set;
        }
        finally { Marshal.FreeHGlobal(str); LsaClose(h); }
    }
}

/// <summary>
/// 4.17: the last refused sign-ins the server checked for a PC (who, why, from where), so the admin sees the real reason a person cannot sign in
/// (the Find box, the Windows users page). Written by whichever process answered the check (monitor or link), one line each, kept short. Never throws.
/// </summary>
internal static class Refusals
{
    internal sealed record Row(string At, string User, string Code, string Why, string Addr);
    static readonly object Gate = new();
    static string Path => System.IO.Path.Combine(HardenStore.Dir, "signin-refused.txt");
    const int Keep = 500;

    public static void Note(string user, string code, string why, string addr, string pcState)
    {
        try
        {
            var line = JsonSerializer.Serialize(new Row(HardenStore.Now(), Offenders.Clean(user, 80), code, why, addr ?? ""));
            lock (Gate)
            {
                Directory.CreateDirectory(HardenStore.Dir);
                using (var m = new Mutex(false, @"Global\SIRemoteRefusals"))
                {
                    var got = false;
                    try { got = m.WaitOne(2000); } catch (AbandonedMutexException) { got = true; }
                    try
                    {
                        File.AppendAllText(Path, line + "\n");
                        var fi = new FileInfo(Path);
                        if (fi.Length > 400_000)
                        {
                            var lines = File.ReadAllLines(Path);
                            File.WriteAllLines(Path, lines.Skip(Math.Max(0, lines.Length - Keep)));
                        }
                    }
                    finally { if (got) m.ReleaseMutex(); }
                }
            }
        }
        catch (Exception) { /* only a note for the admin */ }
    }

    /// <summary>The last refusals, newest first, for a user name or an address (contains, case ignored); empty text = all.</summary>
    public static List<Row> Find(string text, int max)
    {
        var list = new List<Row>();
        try
        {
            if (!File.Exists(Path)) return list;
            string[] lines;
            lock (Gate) lines = File.ReadAllLines(Path);
            for (var i = lines.Length - 1; i >= 0 && list.Count < max; i--)
            {
                Row? r;
                try { r = JsonSerializer.Deserialize<Row>(lines[i]); } catch (Exception) { continue; }
                if (r is null) continue;
                if (text.Length == 0 || r.User.Contains(text, StringComparison.OrdinalIgnoreCase) || r.Addr.Contains(text, StringComparison.Ordinal)) list.Add(r);
            }
        }
        catch (Exception) { }
        return list;
    }

    public static string Explain(Row r) => r.Code switch
    {
        "wrong" => "wrong user name or password",
        "locked" => "the Windows account is locked (too many wrong passwords)",
        "disabled" => r.Why == "no-rdp" ? "the password is right, but this user may not sign in by Remote Desktop (not a Remote Desktop user)"
            : r.Why == "held" ? "made outside SI Remote: waiting for approval" : "the Windows account is disabled",
        "mustchange" => "the password must be changed",
        "hours" => "outside the allowed hours",
        "pc" => "this PC is not allowed for this user",
        "busy" => "already signed in from another PC",
        "paused" => "this PC is paused after wrong passwords",
        "blocked" => "this PC is blocked after wrong passwords",
        _ => r.Code,
    };
}
