using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace SIRemote;

/// <summary>
/// How this PC reaches the office server, as the SI Remote service describes it (answer of the check-in and of the registration).
/// Direct: Host, Port and Fp (fingerprint of the server's certificate) are set. Tunnel: Hostname is the private connection's
/// address (may be null when unchanged); TokenId / TokenSecret come only when this PC has no token yet.
/// </summary>
internal sealed record LinkInfo(string Mode, string? Host, int Port, string? Fp, string? Hostname, string? TokenId, string? TokenSecret, string[]? Backup = null)
{
    public bool IsDirect => Mode == "direct";

    /// <summary>64 hexadecimal characters.</summary>
    public static bool IsFp(string? text)
    {
        if (text is null || text.Length != 64) return false;
        foreach (var c in text)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
        return true;
    }

    /// <summary>Reads the "link" object of an answer. Null when it is missing or not usable.</summary>
    public static LinkInfo? Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var mode = Jx.Str(e, "mode");
        if (mode == "direct")
        {
            var host = Jx.Str(e, "host").Trim();
            var port = (int)(Jx.Long(e, "port") ?? 0);
            var fp = Jx.Str(e, "fp").Trim().ToLowerInvariant();
            if (!KeyCrypto.IsValidAddress(host) || port < 1 || port > 65535 || !IsFp(fp)) return null;
            // 4.5: up to 3 backup names, tried when the main address does not answer
            var backup = new List<string>();
            if (e.TryGetProperty("backup", out var bk) && bk.ValueKind == JsonValueKind.Array)
                foreach (var b in bk.EnumerateArray())
                {
                    var name = b.ValueKind == JsonValueKind.String ? (b.GetString() ?? "").Trim() : "";
                    if (name.Length > 0 && KeyCrypto.IsValidAddress(name) && !backup.Contains(name, StringComparer.OrdinalIgnoreCase) && backup.Count < 3) backup.Add(name);
                }
            return new LinkInfo("direct", host, port, fp, null, null, null, backup.ToArray());
        }
        if (mode == "tunnel")
        {
            var hostname = Jx.Str(e, "hostname").Trim();
            var tokenId = Jx.Str(e, "tokenId");
            var tokenSecret = Jx.Str(e, "tokenSecret");
            return new LinkInfo("tunnel", null, 0, null,
                KeyCrypto.IsValidHost(hostname) ? hostname : null,
                tokenId.Length > 0 && tokenSecret.Length > 0 ? tokenId : null,
                tokenId.Length > 0 && tokenSecret.Length > 0 ? tokenSecret : null);
        }
        return null;
    }
}

/// <summary>
/// The direct link inside the SI Remote service: listens on 127.0.0.1 only, and for every local connection (the remote desktop
/// window) opens a TLS connection to the office server, proves this PC with its own certificate, checks that the server's
/// certificate is exactly the pinned one, and passes bytes both ways. Nothing but the TLS handshake is exchanged besides the
/// remote desktop traffic itself.
/// </summary>
internal static class DirectConnector
{
    /// <summary>TLS 1.3 where Windows offers it, TLS 1.2 on older Windows. The server must allow the same two.</summary>
    public const SslProtocols Protocols = SslProtocols.Tls13 | SslProtocols.Tls12;

    const int ConnectSeconds = 5;
    const int HandshakeSeconds = 10;
    const int MaxSessions = 32;
    static int sessions;

    /// <summary>Runs until <paramref name="ct"/> is cancelled. Never throws for connection problems.</summary>
    public static async Task RunAsync(ClientConfig cfg, CancellationToken ct)
    {
        X509Certificate2? cert = null;
        TcpListener? listener = null;
        try
        {
            while (!ct.IsCancellationRequested && cert is null)
            {
                try
                {
                    DirectIdentity.EnsureCertificate();
                    cert = DirectIdentity.LoadCertificate();
                }
                catch (Exception e)
                {
                    Log.Write($"[{cfg.ServerId}] direct: this PC's certificate could not be prepared ({e.GetType().Name})");
                }
                if (cert is null) await Wait(30_000, ct);
            }

            var attempts = 0;
            while (!ct.IsCancellationRequested && listener is null)
            {
                var candidate = new TcpListener(IPAddress.Loopback, cfg.LocalPort);
                candidate.ExclusiveAddressUse = true;
                try
                {
                    candidate.Start(32);
                    listener = candidate;
                }
                catch (Exception)
                {
                    try { candidate.Stop(); } catch { }
                    if (attempts % 15 == 0) Log.Write($"[{cfg.ServerId}] direct: local port {cfg.LocalPort} is busy; trying again");
                    attempts++;
                    await Wait(2000, ct);
                }
            }
            if (listener is null || cert is null) return;
            Log.Write($"[{cfg.ServerId}] direct link ready on 127.0.0.1:{cfg.LocalPort}");

            var identity = cert;
            while (!ct.IsCancellationRequested)
            {
                TcpClient accepted;
                try
                {
                    accepted = await listener.AcceptTcpClientAsync(ct);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException)
                {
                    await Wait(200, ct);
                    continue;
                }
                if (Volatile.Read(ref sessions) >= MaxSessions)
                {
                    accepted.Dispose();
                    continue;
                }
                Interlocked.Increment(ref sessions);
                _ = Task.Run(async () =>
                {
                    try { await HandleAsync(accepted, cfg, identity, ct); }
                    finally { Interlocked.Decrement(ref sessions); }
                });
            }
        }
        finally
        {
            try { listener?.Stop(); } catch { }
            // Sessions still ending use the certificate for a moment longer; the garbage collector releases it.
        }
    }

    static async Task Wait(int milliseconds, CancellationToken ct)
    {
        try { await Task.Delay(milliseconds, ct); }
        catch (OperationCanceledException) { }
    }

    // ----- the password pre-check (2.3) -----

    /// <summary>The first bytes of a pre-check: the server's listener peeks them and answers instead of starting Remote Desktop.</summary>
    const string PreCheckMagic = "SIRA1\n";
    const int PreCheckSeconds = 15;

    /// <summary>
    /// Asks the server whether a sign-in is right before the remote screen is opened (owner's ask 4). The question travels in-band: a
    /// connection to this server's loopback port, which the connector above carries to the server through the same mutual-TLS link with
    /// this PC's certificate and the pinned server certificate that every remote desktop session uses (the window cannot hold the PC's
    /// certificate itself: it is readable by SYSTEM and administrators only). After the handshake the very first bytes are the magic
    /// "SIRA1\n" and one JSON line {"user","password","pc","v":1}; the server answers one JSON line ({"ok":true} or {"ok":false,"code",
    /// "text","retryAfter"}) and closes. Runs on a worker thread. <see cref="AuthCheckResult.NoAnswer"/> when no answer could be read
    /// (a server before 2.3 treats the bytes as Remote Desktop and drops the connection; a server that is off does not answer at all):
    /// that is not a refusal, the caller then connects as before 2.3.
    /// </summary>
    public static async Task<AuthCheckResult> PreCheckAsync(ClientConfig cfg, string user, string password, string pc, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(PreCheckSeconds));
            using var client = new TcpClient();
            try { client.NoDelay = true; } catch { }
            await client.ConnectAsync(IPAddress.Loopback, cfg.LocalPort, cts.Token);
            using var stream = client.GetStream();
            var line = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["user"] = user, ["password"] = password, ["pc"] = pc, ["v"] = 1,
            });
            var bytes = Encoding.UTF8.GetBytes(PreCheckMagic + line + "\n");
            if (bytes.Length > 8192) return AuthCheckResult.NoAnswer;
            await stream.WriteAsync(bytes, cts.Token);
            await stream.FlushAsync(cts.Token);
            var answer = await SignInBridge.ReadLineAsync(stream, 8192, cts.Token);
            var parsed = AuthCheckResult.Parse(answer);
            if (parsed is null)
            {
                Log.Write($"[{cfg.ServerId}] direct: the server gave no sign-in check answer (an older server, or it could not be reached)");
                return AuthCheckResult.NoAnswer;
            }
            Log.Write($"[{cfg.ServerId}] direct: sign-in check answered: {parsed.Code}");   // never the user name or the password
            return parsed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            Log.Write($"[{cfg.ServerId}] direct: the sign-in check did not get through ({e.GetType().Name})");
            return AuthCheckResult.NoAnswer;
        }
    }

    static async Task HandleAsync(TcpClient local, ClientConfig cfg, X509Certificate2 identity, CancellationToken ct)
    {
        TcpClient? remote = null;
        SslStream? tls = null;
        try
        {
            Tune(local.Client);
            try { remote = await ConnectAnyAsync(cfg, ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { remote = null; }
            if (remote is null)
            {
                Log.Write($"[{cfg.ServerId}] direct: the server's address is not reachable");
                return;
            }
            remote.NoDelay = true;

            var identityOk = true;
            var expected = cfg.ServerFp;
            tls = new SslStream(remote.GetStream(), false);
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = "sir",
                ClientCertificates = new X509CertificateCollection { identity },
                LocalCertificateSelectionCallback = (sender, targetHost, localCerts, remoteCert, issuers) => identity,
                EnabledSslProtocols = Protocols,
                ApplicationProtocols = new List<SslApplicationProtocol> { new SslApplicationProtocol("sir/1") },
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (sender, serverCert, chain, errors) =>
                {
                    if (serverCert is null) { identityOk = false; return false; }
                    var same = DirectIdentity.FingerprintEquals(DirectIdentity.Fingerprint(serverCert.GetRawCertData()), expected);
                    if (!same) identityOk = false;
                    return same;
                },
            };
            try
            {
                using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                handshakeCts.CancelAfter(TimeSpan.FromSeconds(HandshakeSeconds));
                await tls.AuthenticateAsClientAsync(options, handshakeCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Log.Write($"[{cfg.ServerId}] direct: the server's address is not reachable");
                return;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                Log.Write(identityOk ? $"[{cfg.ServerId}] direct: the server did not accept this PC" : $"[{cfg.ServerId}] direct: the server's identity changed");
                return;
            }

            using var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var localStream = local.GetStream();
            var up = PumpAsync(localStream, tls, pumpCts.Token);
            var down = PumpAsync(tls, localStream, pumpCts.Token);
            var first = await Task.WhenAny(up, down);
            var fromServer = ReferenceEquals(first, down) ? down.Result : -1L;
            pumpCts.Cancel();
            try { tls.Dispose(); } catch { }
            try { local.Dispose(); } catch { }
            await Task.WhenAll(up, down);
            if (fromServer == 0 && !ct.IsCancellationRequested)
                Log.Write($"[{cfg.ServerId}] direct: the server did not accept this PC");
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            Log.Write($"[{cfg.ServerId}] direct: a connection ended unexpectedly");
        }
        finally
        {
            try { tls?.Dispose(); } catch { }
            try { remote?.Dispose(); } catch { }
            try { local.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Socket options for a screen-sharing stream: no waiting to batch small writes, keep-alive probes (a dead path is noticed in about
    /// two minutes), 256 KB buffers so a fast link is not held back by the default window. A socket option this Windows lacks is skipped.
    /// </summary>
    // ───────── 4.5: main address first, then the backup names ─────────
    const int MainSeconds = 3;                                   // with backups, the main address gets 3 seconds
    static readonly TimeSpan RetryMain = TimeSpan.FromMinutes(5);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> LastGood = new();       // server id → the name that worked last
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> MainFailedAt = new(); // server id → when the main address last failed

    /// <summary>
    /// Opens the TCP connection to the server. Without backup names it is exactly the old single attempt. With backup names: the main
    /// address first (3 seconds), then each backup name, looked up afresh every time (so a changed IP is followed) and every IP of it tried.
    /// The name that worked is tried first for the next 5 minutes; after that the main address is tried first again. The pinned
    /// certificate is checked afterwards on whatever address answered, so a backup name can never lead to another server.
    /// </summary>
    static async Task<TcpClient?> ConnectAnyAsync(ClientConfig cfg, CancellationToken ct)
    {
        var names = new List<string> { cfg.LinkHost };
        foreach (var b in cfg.LinkBackup) if (!names.Contains(b, StringComparer.OrdinalIgnoreCase)) names.Add(b);
        if (names.Count > 1 && LastGood.TryGetValue(cfg.ServerId, out var good) && !string.Equals(good, cfg.LinkHost, StringComparison.OrdinalIgnoreCase)
            && names.Contains(good, StringComparer.OrdinalIgnoreCase) && MainFailedAt.TryGetValue(cfg.ServerId, out var failed) && DateTime.UtcNow - failed < RetryMain)
        {
            names.RemoveAll(n => string.Equals(n, good, StringComparison.OrdinalIgnoreCase));
            names.Insert(0, good);
        }
        foreach (var name in names)
        {
            var isMain = string.Equals(name, cfg.LinkHost, StringComparison.OrdinalIgnoreCase);
            var seconds = names.Count == 1 ? ConnectSeconds : (isMain ? MainSeconds : ConnectSeconds);
            IPAddress[] ips;
            try
            {
                if (IPAddress.TryParse(name, out var literal)) ips = new[] { literal };
                else
                {
                    using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    dnsCts.CancelAfter(TimeSpan.FromSeconds(seconds));
                    ips = await Dns.GetHostAddressesAsync(name, dnsCts.Token);
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { ips = Array.Empty<IPAddress>(); }
            foreach (var ip in ips.Take(6))
            {
                var tc = new TcpClient(ip.AddressFamily);
                try
                {
                    Tune(tc.Client);   // before connecting, so the larger receive window is offered in the handshake
                    using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    connectCts.CancelAfter(TimeSpan.FromSeconds(seconds));
                    await tc.ConnectAsync(ip, cfg.LinkPort, connectCts.Token);
                    if (names.Count > 1)
                    {
                        LastGood[cfg.ServerId] = name;
                        if (isMain) MainFailedAt.TryRemove(cfg.ServerId, out _);
                        else Log.Write($"[{cfg.ServerId}] direct: the main address did not answer; connected through a backup name");
                    }
                    return tc;
                }
                catch (Exception) when (!ct.IsCancellationRequested) { tc.Dispose(); }
                catch { tc.Dispose(); throw; }
            }
            if (isMain && names.Count > 1) MainFailedAt[cfg.ServerId] = DateTime.UtcNow;
        }
        return null;
    }

    static void Tune(Socket socket)
    {
        try { socket.NoDelay = true; } catch { }
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 60);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 15);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 4);
        }
        catch { }
        try
        {
            socket.ReceiveBufferSize = 262144;
            socket.SendBufferSize = 262144;
        }
        catch { }
    }

    /// <summary>Copies bytes until either side ends. Never throws; returns how many bytes were copied.</summary>
    static async Task<long> PumpAsync(Stream from, Stream to, CancellationToken token)
    {
        var buffer = new byte[65536];
        long total = 0;
        try
        {
            while (true)
            {
                var n = await from.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
                if (n <= 0) break;
                await to.WriteAsync(buffer.AsMemory(0, n), token);
                total += n;
            }
        }
        catch (Exception)
        {
            // the other side closed, or we are closing: the session simply ends
        }
        return total;
    }
}
