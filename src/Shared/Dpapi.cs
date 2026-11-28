using System.Runtime.InteropServices;
using System.Text;

namespace SIRemote;

/// <summary>
/// Windows data protection (DPAPI) through crypt32, so no extra package is needed.
/// <c>machine: false</c> = only the same Windows account on this PC can read it back (used for a person's saved sign-in).
/// <c>machine: true</c> = any account on this PC could unprotect it, so the file or registry key that holds it must have a restrictive ACL (used for the server's backup and domain secrets).
/// Every method returns null instead of throwing.
/// </summary>
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref DataBlob dataIn, string? description, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr handle);

    const int UiForbidden = 0x1;
    const int LocalMachineScope = 0x4;

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SI Remote 1.9");

    /// <summary>Encrypts <paramref name="data"/>. Null when Windows refuses.</summary>
    public static byte[]? Protect(byte[] data, bool machine)
    {
        IntPtr input = IntPtr.Zero, entropy = IntPtr.Zero, output = IntPtr.Zero;
        try
        {
            input = Marshal.AllocHGlobal(Math.Max(1, data.Length));
            if (data.Length > 0) Marshal.Copy(data, 0, input, data.Length);
            entropy = Marshal.AllocHGlobal(Entropy.Length);
            Marshal.Copy(Entropy, 0, entropy, Entropy.Length);
            var inBlob = new DataBlob { cbData = data.Length, pbData = input };
            var entropyBlob = new DataBlob { cbData = Entropy.Length, pbData = entropy };
            var flags = UiForbidden | (machine ? LocalMachineScope : 0);
            if (!CryptProtectData(ref inBlob, null, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, flags, out var outBlob)) return null;
            output = outBlob.pbData;
            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        catch { return null; }
        finally
        {
            if (input != IntPtr.Zero) Marshal.FreeHGlobal(input);
            if (entropy != IntPtr.Zero) Marshal.FreeHGlobal(entropy);
            if (output != IntPtr.Zero) LocalFree(output);
        }
    }

    /// <summary>Decrypts what <see cref="Protect"/> made (the scope is recorded inside). Null when it cannot be read back.</summary>
    public static byte[]? Unprotect(byte[] data)
    {
        IntPtr input = IntPtr.Zero, entropy = IntPtr.Zero, output = IntPtr.Zero;
        try
        {
            if (data.Length == 0) return null;
            input = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, input, data.Length);
            entropy = Marshal.AllocHGlobal(Entropy.Length);
            Marshal.Copy(Entropy, 0, entropy, Entropy.Length);
            var inBlob = new DataBlob { cbData = data.Length, pbData = input };
            var entropyBlob = new DataBlob { cbData = Entropy.Length, pbData = entropy };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var outBlob)) return null;
            output = outBlob.pbData;
            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        catch { return null; }
        finally
        {
            if (input != IntPtr.Zero) Marshal.FreeHGlobal(input);
            if (entropy != IntPtr.Zero) Marshal.FreeHGlobal(entropy);
            if (output != IntPtr.Zero) LocalFree(output);
        }
    }

    /// <summary>Protects a text and returns it as base64, or null.</summary>
    public static string? ProtectText(string text, bool machine)
    {
        var protectedBytes = Protect(Encoding.UTF8.GetBytes(text), machine);
        return protectedBytes is null ? null : Convert.ToBase64String(protectedBytes);
    }

    /// <summary>Reads back a text made by <see cref="ProtectText"/>, or null.</summary>
    public static string? UnprotectText(string base64)
    {
        try
        {
            var plain = Unprotect(Convert.FromBase64String(base64));
            return plain is null ? null : Encoding.UTF8.GetString(plain);
        }
        catch { return null; }
    }
}
