using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SIRemote.Monitor;

/// <summary>Whether this server is in a domain, which one (NetBIOS name), and whether it is a domain controller. Read again every 5 minutes.</summary>
internal static class DomainInfo
{
    /// <summary>The "domain" object of /api/live and /api/accounts.</summary>
    internal sealed record Facts(bool Joined, string Name, bool Controller);

    const int NetSetupDomainName = 3;   // NETSETUP_JOIN_STATUS
    static readonly object Gate = new();
    static Facts? facts;
    static DateTime readAt;

    /// <summary>This server's NetBIOS name, e.g. OFFICE-SRV.</summary>
    public static string MachineName => Environment.MachineName;

    public static Facts Get()
    {
        lock (Gate)
        {
            if (facts is not null && DateTime.UtcNow - readAt < TimeSpan.FromMinutes(5)) return facts;
        }
        var f = Read();
        lock (Gate)
        {
            facts = f;
            readAt = DateTime.UtcNow;
        }
        return f;
    }

    /// <summary>{ joined, name, controller } for the JSON answers.</summary>
    public static object Json()
    {
        var f = Get();
        return new { joined = f.Joined, name = f.Name, controller = f.Controller };
    }

    static Facts Read()
    {
        var joined = false;
        var name = "";
        var buf = IntPtr.Zero;
        try
        {
            var rc = NetGetJoinInformation(null, out buf, out var status);
            if (rc == 0)
            {
                joined = status == NetSetupDomainName;
                if (joined && buf != IntPtr.Zero) name = Marshal.PtrToStringUni(buf) ?? "";
            }
            else Log.Write($"domain check: Windows answered {rc}");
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
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
            controller = string.Equals(k?.GetValue("ProductType") as string, "LanmanNT", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) { Log.Write($"domain controller check failed: {e.Message}"); }
        return new Facts(joined, name, controller);
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetGetJoinInformation(string? server, out IntPtr nameBuffer, out int bufferType);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    static extern int NetApiBufferFree(IntPtr buffer);
}
