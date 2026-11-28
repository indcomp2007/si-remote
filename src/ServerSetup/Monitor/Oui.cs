using System.Text;

namespace SIRemote.Monitor;

/// <summary>
/// Turns the first three bytes of a MAC address into a maker name. Deliberately small and conservative:
/// a wrong maker is worse than "Not listed", so only well-known assignments are built in. The admin can
/// extend or correct it with a plain file <c>&lt;DataDir&gt;\oui.csv</c> (lines like <c>B07B25,Dell</c>),
/// which overrides the built-in table. Locally administered (randomised) MACs answer "Private address".
/// </summary>
internal static class Oui
{
    public const string Unknown = "Not listed";
    public const string Private = "Private address";

    // Built-in table. Key = first three bytes, 6 upper-case hex digits, no separators. Value = maker.
    // Only entries we are confident about are listed; everything else is "Not listed".
    static readonly Dictionary<string, string> Builtin = new(StringComparer.Ordinal)
    {
        // Dell
        ["00065B"] = "Dell", ["000874"] = "Dell", ["000BDB"] = "Dell", ["000D56"] = "Dell", ["000F1F"] = "Dell",
        ["001143"] = "Dell", ["00123F"] = "Dell", ["001372"] = "Dell", ["001422"] = "Dell", ["0015C5"] = "Dell",
        ["00188B"] = "Dell", ["0019B9"] = "Dell", ["001AA0"] = "Dell", ["001C23"] = "Dell", ["001D09"] = "Dell",
        ["001E4F"] = "Dell", ["001EC9"] = "Dell", ["002170"] = "Dell", ["00219B"] = "Dell", ["002219"] = "Dell",
        ["0023AE"] = "Dell", ["0024E8"] = "Dell", ["002564"] = "Dell", ["0026B9"] = "Dell", ["00B0D0"] = "Dell",
        ["00C04F"] = "Dell", ["14FEB5"] = "Dell", ["18DBF2"] = "Dell", ["24B6FD"] = "Dell", ["2CEA7F"] = "Dell",
        ["34E6D7"] = "Dell", ["5CF9DD"] = "Dell", ["782BCB"] = "Dell", ["8CEC4B"] = "Dell", ["A41F72"] = "Dell",
        ["B07B25"] = "Dell", ["B8CA3A"] = "Dell", ["F48E38"] = "Dell",

        // HP / HPE
        ["001708"] = "HP", ["0018FE"] = "HP", ["001A4B"] = "HP", ["001B78"] = "HP", ["001CC4"] = "HP",
        ["001E0B"] = "HP", ["001F29"] = "HP", ["002264"] = "HP", ["0025B3"] = "HP", ["00306E"] = "HP",
        ["1458D0"] = "HP", ["2C27D7"] = "HP", ["2C59E5"] = "HP", ["40B034"] = "HP", ["5065F3"] = "HP",
        ["6CC217"] = "HP", ["7446A0"] = "HP", ["80CE62"] = "HP", ["9457A5"] = "HP", ["A0481C"] = "HP",
        ["A45D36"] = "HP", ["C8CBB8"] = "HP", ["D07E28"] = "HP", ["D48564"] = "HP", ["E4115B"] = "HP",
        ["EC9A74"] = "HP",

        // Intel
        ["001B21"] = "Intel", ["001E67"] = "Intel", ["0024D7"] = "Intel", ["00A0C9"] = "Intel", ["00AA00"] = "Intel",
        ["3CA9F4"] = "Intel", ["7C7A91"] = "Intel", ["A0A8CD"] = "Intel",

        // Apple
        ["000A27"] = "Apple", ["000A95"] = "Apple", ["000D93"] = "Apple", ["001451"] = "Apple", ["0016CB"] = "Apple",
        ["0017F2"] = "Apple", ["0019E3"] = "Apple", ["001B63"] = "Apple", ["001E52"] = "Apple", ["001EC2"] = "Apple",
        ["001F5B"] = "Apple", ["001FF3"] = "Apple", ["002241"] = "Apple", ["002312"] = "Apple", ["0023DF"] = "Apple",
        ["002436"] = "Apple", ["00254B"] = "Apple", ["0025BC"] = "Apple", ["002608"] = "Apple", ["00264A"] = "Apple",
        ["0026B0"] = "Apple", ["0026BB"] = "Apple", ["A4D1D2"] = "Apple", ["AC3C0B"] = "Apple", ["F0DBF8"] = "Apple",

        // Cisco
        ["00000C"] = "Cisco", ["000142"] = "Cisco", ["000143"] = "Cisco", ["0001C7"] = "Cisco", ["000427"] = "Cisco",
        ["0007EB"] = "Cisco", ["000A41"] = "Cisco", ["000CCE"] = "Cisco", ["000E38"] = "Cisco", ["000F23"] = "Cisco",
        ["001759"] = "Cisco", ["001BD4"] = "Cisco",

        // VMware (virtual machines)
        ["005056"] = "VMware", ["000C29"] = "VMware", ["000569"] = "VMware", ["001C14"] = "VMware",

        // Microsoft (incl. Hyper-V virtual NICs 00:15:5D)
        ["0003FF"] = "Microsoft", ["00125A"] = "Microsoft", ["0017FA"] = "Microsoft", ["00155D"] = "Microsoft",
        ["281878"] = "Microsoft", ["485073"] = "Microsoft",

        // Raspberry Pi
        ["B827EB"] = "Raspberry Pi", ["DCA632"] = "Raspberry Pi", ["E45F01"] = "Raspberry Pi",
        ["28CDC1"] = "Raspberry Pi", ["D83ADD"] = "Raspberry Pi", ["2CCF67"] = "Raspberry Pi",

        // TP-Link
        ["50C7BF"] = "TP-Link", ["F4EC38"] = "TP-Link", ["EC086B"] = "TP-Link", ["A42BB0"] = "TP-Link",
        ["788CB5"] = "TP-Link", ["98DED0"] = "TP-Link", ["AC84C6"] = "TP-Link", ["C006C3"] = "TP-Link",
        ["C46E1F"] = "TP-Link", ["E8DE27"] = "TP-Link", ["F4F26D"] = "TP-Link", ["14CC20"] = "TP-Link",

        // D-Link
        ["00055D"] = "D-Link", ["000F3D"] = "D-Link", ["001195"] = "D-Link", ["0015E9"] = "D-Link",
        ["001B11"] = "D-Link", ["001CF0"] = "D-Link", ["001E58"] = "D-Link", ["1CBDB9"] = "D-Link",
        ["3C1E04"] = "D-Link", ["5CD998"] = "D-Link", ["78542E"] = "D-Link", ["90944A"] = "D-Link",
        ["B8A386"] = "D-Link", ["CCB255"] = "D-Link", ["F07D68"] = "D-Link",

        // Netgear
        ["000FB5"] = "Netgear", ["00095B"] = "Netgear", ["001B2F"] = "Netgear", ["001E2A"] = "Netgear",
        ["001F33"] = "Netgear", ["00223F"] = "Netgear", ["002498"] = "Netgear", ["008EF2"] = "Netgear",
        ["20E52A"] = "Netgear", ["2C3033"] = "Netgear", ["30469A"] = "Netgear", ["6CB0CE"] = "Netgear",
        ["841B5E"] = "Netgear", ["9C3DCF"] = "Netgear", ["A00460"] = "Netgear", ["C03F0E"] = "Netgear",

        // Ubiquiti
        ["002722"] = "Ubiquiti", ["0418D6"] = "Ubiquiti", ["00156D"] = "Ubiquiti", ["24A43C"] = "Ubiquiti",
        ["44D9E7"] = "Ubiquiti", ["788A20"] = "Ubiquiti", ["DC9FDB"] = "Ubiquiti", ["E063DA"] = "Ubiquiti",
        ["F09FC2"] = "Ubiquiti", ["FCECDA"] = "Ubiquiti", ["68D79A"] = "Ubiquiti", ["802AA8"] = "Ubiquiti",

        // Samsung
        ["0000F0"] = "Samsung", ["0007AB"] = "Samsung", ["0012FB"] = "Samsung", ["0015B9"] = "Samsung",
        ["001632"] = "Samsung", ["0017C9"] = "Samsung", ["0018AF"] = "Samsung", ["001A8A"] = "Samsung",
        ["001C43"] = "Samsung", ["001D25"] = "Samsung", ["001DF6"] = "Samsung", ["001E7D"] = "Samsung",
        ["001FCC"] = "Samsung", ["0021D1"] = "Samsung", ["0021D2"] = "Samsung", ["002339"] = "Samsung",
        ["00237A"] = "Samsung", ["0023D6"] = "Samsung", ["0023D7"] = "Samsung", ["002454"] = "Samsung",

        // Huawei
        ["00259E"] = "Huawei", ["0022A1"] = "Huawei", ["001882"] = "Huawei", ["002568"] = "Huawei",
        ["0C37DC"] = "Huawei", ["105172"] = "Huawei", ["10C61F"] = "Huawei", ["20F3A3"] = "Huawei",
        ["48435A"] = "Huawei", ["4C5499"] = "Huawei", ["5CB395"] = "Huawei", ["781DBA"] = "Huawei",

        // Xiaomi
        ["009EC8"] = "Xiaomi", ["0C1DAF"] = "Xiaomi", ["14F65A"] = "Xiaomi", ["185936"] = "Xiaomi",
        ["286C07"] = "Xiaomi", ["3CBD3E"] = "Xiaomi", ["50EC50"] = "Xiaomi", ["64B473"] = "Xiaomi",
        ["8CBEBE"] = "Xiaomi", ["98FAE3"] = "Xiaomi", ["ACC1EE"] = "Xiaomi", ["F0B429"] = "Xiaomi",

        // Asus
        ["001731"] = "Asus", ["001BFC"] = "Asus", ["001E8C"] = "Asus", ["002354"] = "Asus", ["00248C"] = "Asus",
        ["04D9F5"] = "Asus", ["08606E"] = "Asus", ["107B44"] = "Asus", ["1C872C"] = "Asus", ["2C56DC"] = "Asus",
        ["305A3A"] = "Asus", ["382C4A"] = "Asus", ["40167E"] = "Asus", ["50465D"] = "Asus", ["54A050"] = "Asus",
        ["704D7B"] = "Asus", ["7824AF"] = "Asus", ["88D7F6"] = "Asus", ["9C5C8E"] = "Asus", ["AC220B"] = "Asus",
        ["BCEE7B"] = "Asus",

        // Realtek
        ["00E04C"] = "Realtek",

        // Gigabyte
        ["1C1B0D"] = "Gigabyte", ["50E549"] = "Gigabyte", ["74D435"] = "Gigabyte", ["94DE80"] = "Gigabyte",

        // Epson (printers)
        ["000048"] = "Epson", ["0026AB"] = "Epson", ["A4EE57"] = "Epson", ["D8492F"] = "Epson", ["64EB8C"] = "Epson",

        // Canon (printers)
        ["001E8F"] = "Canon", ["2C9EFC"] = "Canon",

        // Brother (printers)
        ["008077"] = "Brother", ["001BA9"] = "Brother", ["30055C"] = "Brother",

        // Zebra (label printers)
        ["00A0F8"] = "Zebra",

        // Hikvision (cameras)
        ["BCAD28"] = "Hikvision", ["C056E3"] = "Hikvision", ["4419B6"] = "Hikvision", ["54C415"] = "Hikvision",

        // Dahua (cameras)
        ["4C11BF"] = "Dahua",
    };

    static Dictionary<string, string>? overrides;
    static readonly object gate = new();

    /// <summary>
    /// The maker for a MAC given as 12 upper-case hex digits with no separators.
    /// Returns "Private address" for a locally administered MAC, the override/built-in maker otherwise, else "Not listed".
    /// </summary>
    public static string Lookup(string mac12)
    {
        if (string.IsNullOrEmpty(mac12) || mac12.Length < 12) return Unknown;
        if (IsLocallyAdministered(mac12)) return Private;
        var prefix = mac12[..6];
        var ov = Overrides();
        if (ov.TryGetValue(prefix, out var m)) return m;
        return Builtin.TryGetValue(prefix, out var b) ? b : Unknown;
    }

    /// <summary>True when the universally/locally bit of the first byte is set and the address is unicast:
    /// the second hex digit of the first byte is 2, 6, A or E (a randomised / privacy MAC).</summary>
    public static bool IsLocallyAdministered(string mac12)
    {
        if (mac12.Length < 2) return false;
        var c = char.ToUpperInvariant(mac12[1]);
        return c is '2' or '6' or 'A' or 'E';
    }

    /// <summary>Reads <c>&lt;DataDir&gt;\oui.csv</c> once (lines like <c>B07B25,Dell</c>); bad lines are ignored. Missing file ⇒ empty.</summary>
    static Dictionary<string, string> Overrides()
    {
        var current = overrides;
        if (current is not null) return current;
        lock (gate)
        {
            if (overrides is not null) return overrides;
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var path = Path.Combine(ServerConfig.DataDir, "oui.csv");
                if (File.Exists(path))
                {
                    foreach (var raw in File.ReadAllLines(path))
                    {
                        var line = raw.Trim();
                        if (line.Length == 0 || line[0] == '#') continue;
                        var comma = line.IndexOf(',');
                        if (comma <= 0) continue;
                        var key = Normalise(line[..comma]);
                        var val = line[(comma + 1)..].Trim();
                        if (key.Length == 6 && val.Length is > 0 and <= 40) map[key] = val;
                    }
                }
            }
            catch (Exception e) { Log.Write($"could not read oui.csv: {e.Message}"); }
            overrides = map;
            return map;
        }
    }

    /// <summary>Keeps only hex digits of a prefix and upper-cases them: "B0:7B:25" or "b07b25" → "B07B25".</summary>
    static string Normalise(string s)
    {
        var sb = new StringBuilder(6);
        foreach (var ch in s)
        {
            var c = char.ToUpperInvariant(ch);
            if ((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F')) sb.Append(c);
            if (sb.Length == 6) break;
        }
        return sb.ToString();
    }
}
