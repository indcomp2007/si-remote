using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace SIRemote;

/// <summary>What this PC reports about itself. Every part is a salted hash; no raw serial number is kept or sent.</summary>
internal sealed class HwInfo
{
    public string Id = "";
    public string Uuid = "";
    public string Board = "";
    public string Disk = "";
    public string Mac = "";
    public string Mguid = "";
    public string Os = "";
    public string Installed = "";
    public string Model = "";
    public string Name = "";

    public string ShortId => HardwareMatch.ShortId(Id);

    /// <summary>The object sent as "hw" at enrolment and check-in.</summary>
    public Dictionary<string, object?> ToJson()
    {
        var parts = new Dictionary<string, object?>
        {
            ["uuid"] = Uuid,
            ["board"] = Board,
            ["disk"] = Disk,
            ["mac"] = Mac,
            ["mguid"] = Mguid,
        };
        return new Dictionary<string, object?>
        {
            ["v"] = 1,
            ["id"] = Id,
            ["parts"] = parts,
            ["os"] = Os,
            ["installed"] = Installed,
            ["model"] = Model,
            ["name"] = Name,
        };
    }
}

/// <summary>Collects the hardware identity of this PC (once; the result is kept in memory). Never throws; a missing part is empty.</summary>
internal static class HardwareId
{
    static readonly object Gate = new();
    static HwInfo? cached;

    public static HwInfo Collect()
    {
        lock (Gate)
        {
            if (cached != null) return cached;
            var info = new HwInfo();
            try { Fill(info); } catch { /* identity is optional */ }
            // an empty identity (a part not readable yet, early after start-up) is not kept, so the next check-in reads it again
            if (info.Id.Length > 0) cached = info;
            return info;
        }
    }

    static void Fill(HwInfo info)
    {
        string uuid = "", board = "", disk = "", mguid = "", mac = "";
        try { ReadSmbios(out uuid, out board); } catch { }
        try { disk = ReadDiskSerial(); } catch { }
        try { mguid = ReadRegString(@"SOFTWARE\Microsoft\Cryptography", "MachineGuid"); } catch { }
        try { mac = LowestPhysicalMac(); } catch { }

        info.Uuid = Part("uuid", uuid);
        info.Board = Part("board", board);
        info.Disk = Part("disk", disk);
        info.Mac = Part("mac", mac);
        info.Mguid = Part("mguid", mguid);

        var trio = new List<string>();
        if (info.Uuid.Length > 0) trio.Add(info.Uuid);
        if (info.Board.Length > 0) trio.Add(info.Board);
        if (info.Disk.Length > 0) trio.Add(info.Disk);
        if (trio.Count > 0)
        {
            trio.Sort(StringComparer.Ordinal);
            info.Id = Hex(string.Join("|", trio)).Substring(0, 16);
        }

        try { info.Os = OsText(); } catch { }
        try { info.Installed = InstallDate(); } catch { }
        try { info.Model = ModelText(); } catch { }
        try { info.Name = Cut(Environment.MachineName, 63); } catch { }
    }

    // ---- hashing -------------------------------------------------------------------------------------------------

    static string Hex(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    /// <summary>hex(SHA-256("sir-hw1|" + part + "|" + value)) cut to 24 characters; empty when the value is empty or obviously fake.</summary>
    static string Part(string part, string value)
    {
        var v = (value ?? "").Trim();
        if (part != "mguid") v = v.ToUpperInvariant();
        else v = v.ToLowerInvariant();
        if (v.Length == 0 || IsFake(v)) return "";
        return Hex("sir-hw1|" + part + "|" + v).Substring(0, 24);
    }

    static bool IsFake(string v)
    {
        var s = v.Trim().ToLowerInvariant();
        if (s.Length == 0) return true;
        switch (s)
        {
            case "default string":
            case "to be filled by o.e.m.":
            case "to be filled by oem":
            case "none":
            case "n/a":
            case "na":
            case "unknown":
            case "not specified":
            case "not applicable":
            case "system serial number":
            case "base board serial number":
            case "serial number":
            case "chassis serial number":
            case "123456789":
            case "0123456789":
            case "00000000":
                return true;
        }
        // all zeros or all F (with or without dashes)
        var stripped = s.Replace("-", "").Replace(" ", "").Replace(":", "");
        if (stripped.Length == 0) return true;
        var allZero = true;
        var allF = true;
        foreach (var c in stripped)
        {
            if (c != '0') allZero = false;
            if (c != 'f') allF = false;
        }
        return allZero || allF;
    }

    static string Cut(string text, int max) => text.Length <= max ? text : text.Substring(0, max);

    // ---- SMBIOS --------------------------------------------------------------------------------------------------

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint GetSystemFirmwareTable(uint firmwareTableProviderSignature, uint firmwareTableID, byte[]? pFirmwareTableBuffer, uint bufferSize);

    static void ReadSmbios(out string uuid, out string board)
    {
        uuid = "";
        board = "";
        const uint Rsmb = 0x52534D42;   // 'RSMB'
        var size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
        if (size < 8 || size > 4 * 1024 * 1024) return;
        var buf = new byte[size];
        var got = GetSystemFirmwareTable(Rsmb, 0, buf, size);
        if (got < 8 || got > size) return;
        // RawSMBIOSData: Used20CallingMethod, SMBIOSMajorVersion, SMBIOSMinorVersion, DmiRevision (1 byte each), Length (4 bytes), then the table
        var length = (int)BitConverter.ToUInt32(buf, 4);
        var end = Math.Min(8 + length, (int)got);
        var pos = 8;
        while (pos + 4 <= end)
        {
            int type = buf[pos];
            int len = buf[pos + 1];
            if (len < 4 || pos + len > end) break;
            var strings = pos + len;
            // the string set ends with two zero bytes
            var next = strings;
            while (next + 1 < end && !(buf[next] == 0 && buf[next + 1] == 0)) next++;
            next += 2;
            if (type == 1 && len >= 0x18)
            {
                var sb = new StringBuilder();
                var allZero = true;
                var allF = true;
                for (var i = 0; i < 16; i++)
                {
                    var b = buf[pos + 8 + i];
                    if (b != 0) allZero = false;
                    if (b != 0xFF) allF = false;
                    sb.Append(b.ToString("X2"));
                }
                if (!allZero && !allF) uuid = sb.ToString();
            }
            else if (type == 2 && len >= 8)
            {
                int serialIndex = buf[pos + 7];
                board = SmbiosString(buf, strings, end, serialIndex);
            }
            else if (type == 127) break;
            if (next <= pos) break;
            pos = next;
        }
    }

    static string SmbiosString(byte[] buf, int start, int end, int index)
    {
        if (index <= 0) return "";
        var pos = start;
        for (var n = 1; pos < end; n++)
        {
            var e = pos;
            while (e < end && buf[e] != 0) e++;
            if (n == index) return Encoding.ASCII.GetString(buf, pos, e - pos).Trim();
            if (e >= end || e == pos) break;
            pos = e + 1;
        }
        return "";
    }

    // ---- first physical disk -------------------------------------------------------------------------------------

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(IntPtr device, uint ioControlCode, byte[] inBuffer, uint inBufferSize, byte[] outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);

    static string ReadDiskSerial()
    {
        const uint ShareReadWrite = 3;
        const uint OpenExisting = 3;
        const uint IoctlStorageQueryProperty = 0x002D1400;
        var handle = CreateFileW(@"\\.\PhysicalDrive0", 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return "";
        try
        {
            // STORAGE_PROPERTY_QUERY: PropertyId (StorageDeviceProperty = 0), QueryType (PropertyStandardQuery = 0), 1 byte of extra parameters
            var query = new byte[12];
            var output = new byte[1024];
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, query, (uint)query.Length, output, (uint)output.Length, out var returned, IntPtr.Zero)) return "";
            if (returned < 32) return "";
            var serialOffset = (int)BitConverter.ToUInt32(output, 24);   // STORAGE_DEVICE_DESCRIPTOR.SerialNumberOffset
            if (serialOffset <= 0 || serialOffset >= (int)returned || serialOffset >= output.Length) return "";
            var end = serialOffset;
            while (end < (int)returned && end < output.Length && output[end] != 0) end++;
            return Encoding.ASCII.GetString(output, serialOffset, end - serialOffset).Trim();
        }
        finally { CloseHandle(handle); }
    }

    // ---- network adapter -----------------------------------------------------------------------------------------

    static string LowestPhysicalMac()
    {
        string best = "";
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet
                    && nic.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet
                    && nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;
                var text = (nic.Description + " " + nic.Name).ToLowerInvariant();
                if (text.Contains("virtual") || text.Contains("vmware") || text.Contains("hyper-v") || text.Contains("vethernet")
                    || text.Contains("vpn") || text.Contains("tap-") || text.Contains("tap ") || text.Contains("tunnel") || text.Contains("wireguard")
                    || text.Contains("bluetooth") || text.Contains("loopback") || text.Contains("pseudo") || text.Contains("zerotier")
                    || text.Contains("tailscale") || text.Contains("virtualbox") || text.Contains("miniport") || text.Contains("wan ")
                    || text.Contains("sophos") || text.Contains("fortinet") || text.Contains("openvpn") || text.Contains("anyconnect")) continue;
                var bytes = nic.GetPhysicalAddress().GetAddressBytes();
                if (bytes.Length != 6) continue;
                var allZero = true;
                foreach (var b in bytes) if (b != 0) allZero = false;
                if (allZero) continue;
                var hex = BitConverter.ToString(bytes).Replace("-", "");
                if (best.Length == 0 || string.CompareOrdinal(hex, best) < 0) best = hex;
            }
            catch { }
        }
        return best;
    }

    // ---- operating system, model, install date ------------------------------------------------------------------

    static string ReadRegString(string subKey, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(subKey);
        var v = key?.GetValue(name);
        return v == null ? "" : Convert.ToString(v) ?? "";
    }

    static string OsText()
    {
        const string path = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var product = ReadRegString(path, "ProductName").Trim();
        var display = ReadRegString(path, "DisplayVersion").Trim();
        var build = ReadRegString(path, "CurrentBuild").Trim();
        if (product.Length == 0) return "";
        // Windows 11 still says "Windows 10" in ProductName; builds from 22000 on are Windows 11
        if (int.TryParse(build, out var number) && number >= 22000 && product.StartsWith("Windows 10", StringComparison.Ordinal))
            product = "Windows 11" + product.Substring("Windows 10".Length);
        var text = product;
        if (display.Length > 0) text += " " + display;
        if (build.Length > 0) text += " (" + build + ")";
        return Cut(text, 80);
    }

    static string InstallDate()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var v = key?.GetValue("InstallDate");
        if (v == null) return "";
        long seconds;
        try { seconds = Convert.ToInt64(v); } catch { return ""; }
        if (seconds <= 0 || seconds > 4102444800L) return "";
        return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime.ToString("yyyy-MM-dd");
    }

    static string ModelText()
    {
        const string path = @"HARDWARE\DESCRIPTION\System\BIOS";
        var maker = ReadRegString(path, "SystemManufacturer").Trim();
        var product = ReadRegString(path, "SystemProductName").Trim();
        if (IsFake(maker)) maker = "";
        if (IsFake(product)) product = "";
        var text = (maker + " " + product).Trim();
        return Cut(text, 80);
    }
}
