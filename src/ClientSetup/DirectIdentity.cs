using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;

namespace SIRemote;

/// <summary>
/// This PC's own certificate for the direct link. The key pair is made on this PC, never leaves it, and is kept in
/// %ProgramData%\SIRemote\direct (pc.key = private key protected with Windows data protection for this machine, pc.crt = the
/// public certificate). The folder is readable by SYSTEM and administrators only. Only the fingerprint of the certificate is sent
/// to the SI Remote service.
/// </summary>
internal static class DirectIdentity
{
    static readonly object Gate = new();

    public static string Dir => Path.Combine(ClientConfig.DataDir, "direct");
    static string KeyFile => Path.Combine(Dir, "pc.key");
    static string CertFile => Path.Combine(Dir, "pc.crt");

    /// <summary>Lower-case hex SHA-256 of a certificate in DER form (64 characters).</summary>
    public static string Fingerprint(byte[] der) => Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant();

    /// <summary>Compares two fingerprints without stopping at the first difference.</summary>
    public static bool FingerprintEquals(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a.Length != b.Length) return false;
        var x = Encoding.ASCII.GetBytes(a.ToLowerInvariant());
        var y = Encoding.ASCII.GetBytes(b.ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(x, y);
    }

    /// <summary>
    /// Makes this PC's certificate and key when they are missing (or cannot be read back, for example after the disk was copied to
    /// another PC) and returns its fingerprint. Throws when the files cannot be written.
    /// </summary>
    public static string EnsureCertificate()
    {
        lock (Gate)
        {
            var existing = ReadParts();
            if (existing is { } p)
            {
                p.Pkcs8.AsSpan().Clear();
                return Fingerprint(p.Der);
            }
            return Create();
        }
    }

    /// <summary>The fingerprint of the stored certificate, or null when there is none that can be used.</summary>
    public static string? CurrentFingerprint()
    {
        lock (Gate)
        {
            var existing = ReadParts();
            if (existing is not { } p) return null;
            p.Pkcs8.AsSpan().Clear();
            return Fingerprint(p.Der);
        }
    }

    /// <summary>
    /// The certificate with its private key, in a form the Windows secure channel can use for a client certificate: the key pair is
    /// written to a password-less PFX in memory and loaded again, so it lives in a key container of its own. Null when missing.
    /// The caller disposes it.
    /// </summary>
    public static X509Certificate2? LoadCertificate()
    {
        lock (Gate)
        {
            var parts = ReadParts();
            if (parts is not { } p) return null;
            try
            {
                using var ec = ECDsa.Create();
                ec.ImportPkcs8PrivateKey(p.Pkcs8, out _);
                using var plain = new X509Certificate2(p.Der);
                using var withKey = plain.CopyWithPrivateKey(ec);
                var pfx = withKey.Export(X509ContentType.Pfx);
                return new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.Exportable);
            }
            catch (Exception e)
            {
                Log.Write($"direct: this PC's certificate could not be loaded ({e.GetType().Name})");
                return null;
            }
            finally
            {
                p.Pkcs8.AsSpan().Clear();
            }
        }
    }

    /// <summary>Deletes the certificate and key (uninstall).</summary>
    public static void RemoveAll()
    {
        lock (Gate)
        {
            try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); }
            catch (Exception e) { Log.Write($"direct: could not remove the certificate folder ({e.GetType().Name})"); }
        }
    }

    // ───────────── internals ─────────────

    /// <summary>The stored DER certificate and PKCS#8 key when both exist, can be read and belong together; otherwise null.</summary>
    static (byte[] Der, byte[] Pkcs8)? ReadParts()
    {
        byte[]? pkcs8 = null;
        try
        {
            if (!File.Exists(KeyFile) || !File.Exists(CertFile)) return null;
            var keyText = Dpapi.UnprotectText(File.ReadAllText(KeyFile).Trim());
            if (string.IsNullOrEmpty(keyText)) return null;
            pkcs8 = Convert.FromBase64String(keyText);
            var der = Convert.FromBase64String(File.ReadAllText(CertFile).Trim());
            using var ec = ECDsa.Create();
            ec.ImportPkcs8PrivateKey(pkcs8, out _);
            using var cert = new X509Certificate2(der);
            using var pub = cert.GetECDsaPublicKey();
            if (pub is null || !ec.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(pub.ExportSubjectPublicKeyInfo())) return null;
            var result = (der, pkcs8);
            pkcs8 = null;
            return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a file that is busy or not readable right now is not a reason to make a new identity (the server would refuse this PC)
            throw;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (pkcs8 is not null) pkcs8.AsSpan().Clear();
        }
    }

    static string Create()
    {
        Directory.CreateDirectory(Dir);
        Harden(Dir);
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var subject = "CN=" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var request = new CertificateRequest(subject, ec, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.2") }, false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
        var der = cert.RawData;
        var pkcs8 = ec.ExportPkcs8PrivateKey();
        try
        {
            var protectedKey = Dpapi.ProtectText(Convert.ToBase64String(pkcs8), true)
                ?? throw new InvalidOperationException("Windows would not protect this PC's key.");
            WriteAtomic(KeyFile, protectedKey);
            WriteAtomic(CertFile, Convert.ToBase64String(der));
        }
        finally
        {
            pkcs8.AsSpan().Clear();
        }
        Log.Write("direct: this PC's certificate was made");
        return Fingerprint(der);
    }

    static void WriteAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text, Encoding.ASCII);
        File.Move(temp, path, true);
    }

    /// <summary>Only SYSTEM and administrators may use the folder; nothing is inherited from the parent folder.</summary>
    static void Harden(string dir)
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(dir).SetAccessControl(sec);
    }
}
