using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SIRemote.Monitor;

/// <summary>What kind of computer this is: <see cref="Mode"/> = "local" (workgroup), "member" (joined to a domain) or "controller"; <see cref="Domain"/> = workgroup or domain name.</summary>
internal sealed record DomainLoginInfo(string Mode, string Domain);

/// <summary>A problem with the domain login or the domain controller, with a sentence that is fit to show.</summary>
internal sealed class DomainLoginException : Exception
{
    public DomainLoginException(string message) : base(message) { }
}

/// <summary>
/// Mode detection (local / member / controller), the optional domain login for a domain member, and the impersonation used with it.
/// The login is kept in <c>&lt;DataDir&gt;\winusers.json</c> protected with DPAPI (machine scope); the data folder is open to SYSTEM and administrators only.
/// The password is never logged, never returned and never part of an exception text.
/// Impersonation uses LOGON32_LOGON_NEW_CREDENTIALS (9): the login is used for calls over the network (the domain controller), not for this computer.
/// </summary>
internal static class DomainLogin
{
    const int NetSetupWorkgroupName = 2, NetSetupDomainName = 3;
    const int LOGON32_LOGON_NEW_CREDENTIALS = 9, LOGON32_PROVIDER_WINNT50 = 3;
    const int NERR_Success = 0;
    const uint DS_WRITABLE_REQUIRED = 0x00001000;
    static readonly object Gate = new();
    static DomainLoginInfo? detected;
    static DateTime detectedAt;

    static string FilePath => Path.Combine(ServerConfig.DataDir, "winusers.json");

    // ───────── mode ─────────

    /// <summary>Local, member or controller, and the workgroup / domain name. Read again every 5 minutes.</summary>
    public static DomainLoginInfo Detect()
    {
        lock (Gate)
        {
            if (detected is not null && DateTime.UtcNow - detectedAt < TimeSpan.FromMinutes(5)) return detected;
        }
        var status = 0;
        var name = "";
        var buf = IntPtr.Zero;
        try
        {
            var rc = NetGetJoinInformation(null, out buf, out status);
            if (rc == NERR_Success && buf != IntPtr.Zero) name = Marshal.PtrToStringUni(buf) ?? "";
            else status = 0;
        }
        catch (Exception e) { Log.Write($"domain check failed: {e.Message}"); }
        finally
        {
            if (buf != IntPtr.Zero)
            {
                try { NetApiBufferFree(buf); }
                catch (Exception) { /* nothing more to do */ }
            }
        }

        var controller = false;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
            controller = string.Equals(k?.GetValue("ProductType") as string, "LanmanNT", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) { Log.Write($"domain controller check failed: {e.Message}"); }

        string mode;
        if (controller) mode = "controller";
        else if (status == NetSetupDomainName) mode = "member";
        else mode = "local";
        if (name.Length == 0 && status != NetSetupDomainName && status != NetSetupWorkgroupName) name = "WORKGROUP";
        var info = new DomainLoginInfo(mode, name);
        lock (Gate)
        {
            detected = info;
            detectedAt = DateTime.UtcNow;
        }
        return info;
    }

    // ───────── the stored login ─────────

    /// <summary>True when a login is stored; <paramref name="account"/> is how it was typed ("DOMAIN\user" or user@domain), never the password.</summary>
    public static bool IsConfigured(out string account)
    {
        account = "";
        var node = ReadFile();
        if (node is null) return false;
        var a = Text(node, "account");
        var s = Text(node, "secret");
        if (a.Length == 0 || s.Length == 0) return false;
        account = a;
        return true;
    }

    /// <summary>Checks the login against the domain controller and stores it. Null = saved, else a sentence.</summary>
    public static string? Save(string account, string password)
    {
        try
        {
            var problem = Verify(account, password);
            if (problem is not null) return problem;
            var secret = Dpapi.ProtectText(password, true);
            if (secret is null) return "The login could not be stored safely on this server.";
            var node = new JsonObject();
            node["account"] = account;
            node["secret"] = secret;
            Directory.CreateDirectory(ServerConfig.DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, node.ToJsonString());
            File.Move(tmp, FilePath, true);
            return null;
        }
        catch (Exception e)
        {
            Log.Write($"the domain login could not be saved: {e.Message}");
            return "The login could not be saved. Try again.";
        }
    }

    /// <summary>Forgets the stored login.</summary>
    public static void Clear()
    {
        try { if (File.Exists(FilePath)) File.Delete(FilePath); }
        catch (Exception e) { Log.Write($"the domain login could not be removed: {e.Message}"); }
    }

    static JsonObject? ReadFile()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            return JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject;
        }
        catch (Exception) { return null; }
    }

    static string Text(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) && s is not null ? s : "";

    // ───────── using the login ─────────

    /// <summary>Runs <paramref name="action"/> with the stored login for calls to the domain controller. Throws <see cref="DomainLoginException"/> when there is no usable login.</summary>
    public static T RunAs<T>(Func<T> action)
    {
        if (!IsConfigured(out var account)) throw new DomainLoginException("Give SI Remote a domain login first.");
        var node = ReadFile();
        var password = node is null ? null : Dpapi.UnprotectText(Text(node, "secret"));
        if (string.IsNullOrEmpty(password)) throw new DomainLoginException("The stored domain login can no longer be read. Enter it again.");
        Split(account, out var domain, out var user);
        if (!LogonUserW(user, domain, password, LOGON32_LOGON_NEW_CREDENTIALS, LOGON32_PROVIDER_WINNT50, out var token) || token == IntPtr.Zero)
            throw new DomainLoginException("Windows did not accept the stored domain login. Enter it again.");
        using var handle = new SafeAccessTokenHandle(token);
        return WindowsIdentity.RunImpersonated<T>(handle, action);
    }

    /// <summary>The name of the domain controller to talk to ("\\NAME"). Throws <see cref="DomainLoginException"/> when none answers.</summary>
    public static string DomainControllerOf(string domain)
    {
        const string unreachable = "The domain controller could not be reached. Check the network and try again.";
        // DsGetDcName finds any writable domain controller; NetGetDCName only knows the primary one, which may be switched off.
        var found = FirstWritableController(domain);
        if (found.Length > 0) return found;
        var buf = IntPtr.Zero;
        try
        {
            var rc = NetGetDCName(null, domain, out buf);
            if (rc != NERR_Success || buf == IntPtr.Zero) throw new DomainLoginException(unreachable);
            var name = Marshal.PtrToStringUni(buf) ?? "";
            if (name.Length == 0) throw new DomainLoginException(unreachable);
            return name;
        }
        finally
        {
            if (buf != IntPtr.Zero)
            {
                try { NetApiBufferFree(buf); }
                catch (Exception) { /* nothing more to do */ }
            }
        }
    }

    /// <summary>"\\NAME" of a writable domain controller, or "" when none answers.</summary>
    static string FirstWritableController(string? domain)
    {
        var buf = IntPtr.Zero;
        try
        {
            var rc = DsGetDcNameW(null, string.IsNullOrEmpty(domain) ? null : domain, IntPtr.Zero, null, DS_WRITABLE_REQUIRED, out buf);
            if (rc != NERR_Success || buf == IntPtr.Zero) return "";
            var p = Marshal.ReadIntPtr(buf, 0);          // DOMAIN_CONTROLLER_INFO starts with DomainControllerName
            return p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(p) ?? "";
        }
        catch (Exception) { return ""; }
        finally
        {
            if (buf != IntPtr.Zero)
            {
                try { NetApiBufferFree(buf); }
                catch (Exception) { /* nothing more to do */ }
            }
        }
    }

    /// <summary>
    /// A "new credentials" logon succeeds even for a wrong password, so the login is tried for real: with it, the domain controller is asked about
    /// the account itself. Null = works, else a sentence.
    /// </summary>
    static string? Verify(string account, string password)
    {
        var info = Detect();
        Split(account, out var domain, out var user);
        if (!LogonUserW(user, domain, password, LOGON32_LOGON_NEW_CREDENTIALS, LOGON32_PROVIDER_WINNT50, out var token) || token == IntPtr.Zero)
            return "Windows did not accept that user name and password.";
        using var handle = new SafeAccessTokenHandle(token);
        var shortName = user;
        var at = shortName.IndexOf('@');
        if (at > 0) shortName = shortName.Substring(0, at);
        string dc;
        try { dc = DomainControllerOf(domain ?? info.Domain); }
        catch (DomainLoginException e) { return e.Message; }
        var answer = WindowsIdentity.RunImpersonated<int>(handle, () =>
        {
            var buf = IntPtr.Zero;
            try { return NetUserGetInfo(dc, shortName, 0, out buf); }
            finally
            {
                if (buf != IntPtr.Zero) NetApiBufferFree(buf);
            }
        });
        if (answer == NERR_Success) return null;
        if (answer == 5 || answer == 1326 || answer == 1331 || answer == 1385 || answer == 1909 || answer == 1311)
            return "Windows did not accept that user name and password.";
        if (answer == 2221) return "The domain does not know that user name.";
        return LocalAccounts.Explain(answer);
    }

    /// <summary>"DOMAIN\user" → (DOMAIN, user); "user@domain" → (null, the whole text); a bare name → the domain of this server.</summary>
    static void Split(string account, out string? domain, out string user)
    {
        var slash = account.IndexOf('\\');
        if (slash > 0)
        {
            domain = account.Substring(0, slash);
            user = account.Substring(slash + 1);
        }
        else if (account.IndexOf('@') > 0)
        {
            domain = null;
            user = account;
        }
        else
        {
            domain = Detect().Domain;
            user = account;
        }
    }

    /// <summary>A sentence when the text cannot be a domain account name (DOMAIN\user or user@domain), else null.</summary>
    public static string? CheckAccount(string? account)
    {
        var a = (account ?? "").Trim();
        const string bad = "Type the domain login as DOMAIN\\user or user@domain.";
        if (a.Length == 0 || a.Length > 128) return bad;
        foreach (var c in a)
        {
            if (c < ' ' || c == '/' || c == ':' || c == '"' || c == '<' || c == '>' || c == '|' || c == '*' || c == '?') return bad;
        }
        var slash = a.IndexOf('\\');
        var at = a.IndexOf('@');
        if (slash >= 0 && (at >= 0 || slash == 0 || slash != a.LastIndexOf('\\') || slash == a.Length - 1)) return bad;
        if (slash < 0 && (at <= 0 || at != a.LastIndexOf('@') || at == a.Length - 1)) return bad;
        return null;
    }

    // ───────── Windows ─────────

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool LogonUserW(string lpszUsername, string? lpszDomain, string lpszPassword, int dwLogonType, int dwLogonProvider, out IntPtr phToken);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetGetJoinInformation(string? server, out IntPtr nameBuffer, out int bufferType);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetGetDCName(string? servername, string? domainname, out IntPtr bufptr);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int DsGetDcNameW(string? computerName, string? domainName, IntPtr domainGuid, string? siteName, uint flags, out IntPtr domainControllerInfo);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetUserGetInfo(string? servername, string username, int level, out IntPtr bufptr);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    static extern int NetApiBufferFree(IntPtr buffer);
}
