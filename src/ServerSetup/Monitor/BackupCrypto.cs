using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SIRemote.Monitor;

// ─────────────────────────────────────────────────────────────────────────────────────────────────────────
// The .sirbak container (SI Remote 1.9). An encrypted backup is the ordinary .zip file, encrypted like this.
// RestoreApp reads it with BackupCrypto.Decrypt; nothing else is needed to restore (no monitor, no server).
//
//   offset  size  content
//   0       8     magic "SIRBAK1" followed by one zero byte (0x53 49 52 42 41 4B 31 00)
//   8       4     PBKDF2 iteration count, unsigned little-endian (250 000 when written)
//   12      4     chunk size in bytes, unsigned little-endian (1 048 576 when written)
//   16      16    salt, random
//   32      8     nonce prefix, random
//   40      …     the chunks, one after the other until the end of the file
//
// The key is PBKDF2 with HMAC-SHA256 over the UTF-8 bytes of the passphrase, the salt and the iteration count, 32 bytes long (AES-256).
// The plain data is cut into chunks of "chunk size" bytes; only the last chunk may be shorter (it can be empty, for an empty file;
// a file whose length is an exact multiple of the chunk size ends with a full chunk). Every chunk is stored as
//   ciphertext (same length as the plain chunk) followed by the 16-byte AES-GCM tag.
// Chunk number i (0, 1, 2 …) uses the 12-byte nonce  prefix (8 bytes) + i as 4 bytes big-endian  and the associated data
//   header (the 40 bytes above) + one byte that is 1 for the last chunk and 0 for every other one.
// So a wrong passphrase, a changed byte, a removed or reordered chunk or a file cut short are all found by the tag check.
// Everything is streamed: at most four buffers of one chunk are in memory, whatever the size of the file.
// ─────────────────────────────────────────────────────────────────────────────────────────────────────────

/// <summary>Streaming AES-256-GCM container used for encrypted backups (format described in the comment above).</summary>
internal static class BackupCrypto
{
    public const string Extension = ".sirbak";

    const int HeaderSize = 40;
    const int SaltSize = 16;
    const int PrefixSize = 8;
    const int NonceSize = 12;
    const int TagSize = 16;
    const int ChunkSize = 1 << 20;
    const int Iterations = 250_000;
    const int KeySize = 32;
    const int MinIterations = 10_000;
    const int MaxIterations = 5_000_000;
    const int MaxChunkSize = 16 << 20;
    const int MinChunkSize = 4096;

    static readonly byte[] Magic = { 0x53, 0x49, 0x52, 0x42, 0x41, 0x4B, 0x31, 0x00 };

    /// <summary>True when the file starts with the container's magic bytes.</summary>
    public static bool IsContainer(string file)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[Magic.Length];
            return ReadFull(fs, head) == head.Length && MagicOk(head);
        }
        catch { return false; }
    }

    /// <summary>Encrypts <paramref name="inFile"/> into <paramref name="outFile"/>. <paramref name="progress"/> receives the plain bytes done so far.</summary>
    public static void Encrypt(string inFile, string outFile, string passphrase, Action<long>? progress, CancellationToken ct)
    {
        using var input = new FileStream(inFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan);
        using var output = new FileStream(outFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.SequentialScan);
        Encrypt(input, output, passphrase, progress, ct);
        output.Flush();
    }

    /// <summary>Decrypts a container. Throws <see cref="BackupException"/> when the passphrase is wrong or the file is damaged.</summary>
    public static void Decrypt(string inFile, string outFile, string passphrase, Action<long>? progress, CancellationToken ct)
    {
        using var input = new FileStream(inFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan);
        using var output = new FileStream(outFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.SequentialScan);
        Decrypt(input, output, passphrase, progress, ct);
        output.Flush();
    }

    public static void Encrypt(Stream input, Stream output, string passphrase, Action<long>? progress, CancellationToken ct)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var prefix = RandomNumberGenerator.GetBytes(PrefixSize);
        var header = new byte[HeaderSize];
        Buffer.BlockCopy(Magic, 0, header, 0, Magic.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), (uint)Iterations);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), (uint)ChunkSize);
        Buffer.BlockCopy(salt, 0, header, 16, SaltSize);
        Buffer.BlockCopy(prefix, 0, header, 32, PrefixSize);

        var key = DeriveKey(passphrase, salt, Iterations);
        try
        {
            output.Write(header, 0, header.Length);
            using var aes = new AesGcm(key, TagSize);
            var cur = new byte[ChunkSize];
            var next = new byte[ChunkSize];
            var cipher = new byte[ChunkSize];
            var tag = new byte[TagSize];
            var nonce = new byte[NonceSize];
            Buffer.BlockCopy(prefix, 0, nonce, 0, PrefixSize);
            var aad = new byte[HeaderSize + 1];
            Buffer.BlockCopy(header, 0, aad, 0, HeaderSize);

            var curLen = ReadFull(input, cur);
            long index = 0;
            long done = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var nextLen = curLen == ChunkSize ? ReadFull(input, next) : 0;
                var last = nextLen == 0;
                if (index > uint.MaxValue) throw new BackupException("The file is too large to encrypt.");
                BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(PrefixSize, 4), (uint)index);
                aad[HeaderSize] = last ? (byte)1 : (byte)0;
                aes.Encrypt(nonce.AsSpan(), cur.AsSpan(0, curLen), cipher.AsSpan(0, curLen), tag.AsSpan(), aad.AsSpan());
                output.Write(cipher, 0, curLen);
                output.Write(tag, 0, TagSize);
                done += curLen;
                if (progress != null) progress(done);
                if (last) break;
                var swap = cur; cur = next; next = swap;
                curLen = nextLen;
                index++;
            }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static void Decrypt(Stream input, Stream output, string passphrase, Action<long>? progress, CancellationToken ct)
    {
        var header = new byte[HeaderSize];
        if (ReadFull(input, header) != HeaderSize || !MagicOk(header))
            throw new BackupException("This is not an SI Remote encrypted backup.");
        var iterations = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
        var chunk = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
        if (iterations < MinIterations || iterations > MaxIterations || chunk < MinChunkSize || chunk > MaxChunkSize)
            throw new BackupException("This backup file is damaged.");
        var chunkSize = (int)chunk;
        var salt = new byte[SaltSize];
        Buffer.BlockCopy(header, 16, salt, 0, SaltSize);

        var key = DeriveKey(passphrase, salt, (int)iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            var full = chunkSize + TagSize;
            var cur = new byte[full];
            var next = new byte[full];
            var plain = new byte[chunkSize];
            var nonce = new byte[NonceSize];
            Buffer.BlockCopy(header, 32, nonce, 0, PrefixSize);
            var aad = new byte[HeaderSize + 1];
            Buffer.BlockCopy(header, 0, aad, 0, HeaderSize);

            var curLen = ReadFull(input, cur);
            if (curLen < TagSize) throw new BackupException("The backup file is damaged or incomplete.");
            long index = 0;
            long done = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var nextLen = curLen == full ? ReadFull(input, next) : 0;
                var last = nextLen == 0;
                if (!last && nextLen < TagSize) throw new BackupException("The backup file is damaged or incomplete.");
                if (index > uint.MaxValue) throw new BackupException("The backup file is damaged.");
                BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(PrefixSize, 4), (uint)index);
                aad[HeaderSize] = last ? (byte)1 : (byte)0;
                var plainLen = curLen - TagSize;
                try
                {
                    aes.Decrypt(nonce.AsSpan(), cur.AsSpan(0, plainLen), cur.AsSpan(plainLen, TagSize), plain.AsSpan(0, plainLen), aad.AsSpan());
                }
                catch (CryptographicException)
                {
                    throw new BackupException(index == 0
                        ? "The password is wrong, or the backup file is damaged."
                        : "The backup file is damaged or incomplete.");
                }
                output.Write(plain, 0, plainLen);
                done += plainLen;
                if (progress != null) progress(done);
                if (last) break;
                var swap = cur; cur = next; next = swap;
                curLen = nextLen;
                index++;
            }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    static byte[] DeriveKey(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, KeySize);

    static bool MagicOk(byte[] header)
    {
        for (var i = 0; i < Magic.Length; i++)
            if (header[i] != Magic[i]) return false;
        return true;
    }

    /// <summary>Reads until the buffer is full or the stream ends; returns the number of bytes read.</summary>
    static int ReadFull(Stream s, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = s.Read(buffer, total, buffer.Length - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }
}
