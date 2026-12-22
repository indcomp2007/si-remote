using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace SIRemote;

/// <summary>
/// The direct link, server side. Listens on one TCP port, speaks TLS 1.3 (and 1.2 for older Windows) and asks every client for a certificate: a PC whose certificate
/// fingerprint is not on the allow-list is refused inside the handshake, so nothing but a failed handshake is ever seen from outside.
/// An accepted PC gets a byte pipe to Remote Desktop on this computer (127.0.0.1), which is never reachable from the network.
/// 2.3: a PC may instead send "SIRA1\n" and one JSON line first: a password pre-check (answered in one JSON line, then closed; see AuthCheck), and a PC
/// blocked after too many wrong passwords (BruteGuard) is refused inside the handshake like a PC that is not on the allow-list.
/// 2.4: an address on the administrator's list of blocked addresses (harden\blocked.json, kept by the monitor from BadIps) is not dropped before the handshake
/// any more: the handshake decides — a PC with an allow-listed certificate gets in, anything else from that address is refused inside the handshake like a
/// PC that is not on the allow-list. An enrolled PC that completes the handshake makes its address known-good to BruteGuard (NoteLinkSuccess), because Windows
/// sees these sign-ins as 127.0.0.1 and would never spare the office's address on its own. The country filter and the in-memory flood block (repeated
/// failed handshakes) still act before the handshake.
/// 2.4.2: a connection that sends nothing and closes within a second (the admin window's "Check from outside", a port scanner) is a probe: logged once a minute, never a strike.
/// Runs inside the SI Remote Link service. Reports to the usage monitor through <c>direct\state.json</c> and <c>direct\events.json</c>.
/// Nothing is logged about payload, addresses of refused clients, certificates or keys.
/// </summary>
internal sealed class DirectListener : IDisposable
{
    const int MaxHandshakes = 64;       // unauthenticated connections in progress at one time
    const int MaxSessions = 200;        // forwarded sessions at one time
    const int FailLimit = 5;            // failed handshakes from one address ...
    const int BufferSize = 65536;
    const int MaxEvents = 100;
    static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    static readonly TimeSpan ProbeWindow = TimeSpan.FromSeconds(1);     // 2.4.2: connect, send nothing, close within this time = a probe, not a strike
    static readonly TimeSpan FailWindow = TimeSpan.FromSeconds(60);   // ... within this time block the address ...
    static readonly TimeSpan BlockFor = TimeSpan.FromMinutes(10);     // ... for this long

    sealed class Session
    {
        public long Id;
        public string Fp = "";
        public CancellationTokenSource? Cts;
    }

    sealed class Strikes
    {
        public DateTime First;
        public int Count;
        public DateTime BlockedUntil;
    }

    readonly int port;
    readonly object gate = new();
    readonly ConcurrentDictionary<long, Session> sessions = new();
    readonly Dictionary<string, Strikes> strikes = new();
    readonly List<DirectEvent> events = new();
    readonly Dictionary<string, DateTime> countrySeen = new();   // 2.1: address -> last "country" line written to events.json
    CancellationTokenSource? run;
    HashSet<string> allow = new();
    DateTime allowStamp = DateTime.MinValue;
    bool allowLoaded;
    X509Certificate2? cert;
    TcpListener? listener;
    Task? accepting, ticking;
    string serverFp = "";
    string lastError = "";
    DateTime since = DateTime.Now;
    DateTime lastRefusedLog = DateTime.MinValue;
    DateTime lastProbeLog = DateTime.MinValue;
    long nextId;
    int handshakes;
    volatile bool listening;
    bool eventsDirty;
    bool disposed;

    public DirectListener(int port) { this.port = port; }

    public int Port => port;
    public bool Listening => listening;
    public int Sessions => sessions.Count;

    /// <summary>Starts listening in the background. Returns at once; a port that cannot be used is retried every 10 seconds and shown as the last error.</summary>
    public void Start(CancellationToken outer)
    {
        run = CancellationTokenSource.CreateLinkedTokenSource(outer);
        lock (gate) events.AddRange(DirectStore.LoadEvents());
        var token = run.Token;
        ticking = Task.Run(() => TickLoop(token));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { run?.Cancel(); } catch { /* already cancelled */ }
        listening = false;
        try { listener?.Stop(); } catch { /* already stopped */ }
        foreach (var s in sessions.Values)
        {
            try { s.Cts?.Cancel(); } catch { /* ended already */ }
        }
        try { Task.WaitAll(new[] { ticking, accepting }.Where(t => t is not null).Cast<Task>().ToArray(), 3000); } catch { /* stopping */ }
        WriteState();
        try { cert?.Dispose(); } catch { /* nothing to do */ }
        Log.Write("direct: stopped listening");
    }

    // ───────── background upkeep ─────────

    async Task TickLoop(CancellationToken ct)
    {
        var lastTry = DateTime.MinValue;
        var lastAllow = DateTime.MinValue;
        var lastState = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.UtcNow;
                if ((now - lastAllow).TotalSeconds >= 5) { lastAllow = now; ReloadAllow(); }
                if (!listening && (now - lastTry).TotalSeconds >= 10) { lastTry = now; TryBind(ct); }
                if ((now - lastState).TotalSeconds >= 5) { lastState = now; WriteState(); }
            }
            catch (Exception e) { Log.Write($"direct: upkeep failed: {e.GetType().Name}"); }
            try { await Task.Delay(500, ct); } catch (OperationCanceledException) { break; }
        }
    }

    void SetError(string sentence)
    {
        if (lastError != sentence) Log.Write("direct: " + sentence);
        lastError = sentence;
        WriteState();
    }

    void TryBind(CancellationToken ct)
    {
        try
        {
            var problem = DirectStore.PortProblem(port, 0);
            if (problem is not null) { SetError(problem); return; }

            serverFp = DirectStore.EnsureServerCert();
            var loaded = DirectStore.LoadServerCertificate();
            if (loaded is null)
            {
                SetError("The certificate of this server could not be read. Switch to the private tunnel and back to Direct to make a new one.");
                return;
            }
            try { cert?.Dispose(); } catch { /* nothing to do */ }
            cert = loaded;
            serverFp = DirectStore.Fingerprint(loaded);

            var ipv6 = Socket.OSSupportsIPv6;
            var l = ipv6 ? new TcpListener(IPAddress.IPv6Any, port) : new TcpListener(IPAddress.Any, port);
            if (ipv6) l.Server.DualMode = true;
            l.ExclusiveAddressUse = true;
            l.Start(512);
            listener = l;
            since = DateTime.Now;
            lastError = "";
            listening = true;
            Log.Write($"direct: listening on port {port}");
            accepting = Task.Run(() => AcceptLoop(l, ct));
            WriteState();
        }
        catch (SocketException e)
        {
            SetError(e.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {port} is already used by another program on this server. Choose another port."
                : $"This server could not listen on port {port}. Choose another port.");
        }
        catch (Exception e)
        {
            SetError("The direct link could not start: " + Env.Scrub(e.Message));
        }
    }

    void ReloadAllow()
    {
        var stamp = DirectStore.AllowStamp();
        if (allowLoaded && stamp == allowStamp) return;
        var list = DirectStore.LoadAllowList();
        if (list is null) return;   // being written or damaged: keep what we have, try again in 5 seconds
        var next = new HashSet<string>(list);
        allow = next;
        allowStamp = stamp;
        allowLoaded = true;
        foreach (var s in sessions.Values)
        {
            if (!next.Contains(s.Fp))
            {
                try { s.Cts?.Cancel(); } catch { /* ended already */ }
            }
        }
        Log.Write($"direct: allow-list loaded ({next.Count} {(next.Count == 1 ? "PC" : "PCs")})");
    }

    void WriteState()
    {
        int blocked;
        List<DirectEvent>? toSave = null;
        lock (gate)
        {
            var now = DateTime.UtcNow;
            blocked = strikes.Count(p => p.Value.BlockedUntil > now);
            if (eventsDirty)
            {
                toSave = new List<DirectEvent>(events);
                eventsDirty = false;
            }
        }
        if (toSave is not null) DirectStore.SaveEvents(toSave);
        DirectStore.SaveState(new DirectState
        {
            Mode = "direct",
            Listening = listening,
            Port = port,
            Sessions = sessions.Count,
            ServerFp = serverFp,
            Since = listening ? new DateTimeOffset(since).ToString("o") : "",
            LastError = lastError,
            Blocked = blocked,
            At = DateTimeOffset.Now.ToString("o"),
            ByPc = SessionsByPc(),
        });
    }

    /// <summary>2.1: number of forwarded sessions per PC (key = first 8 characters of its certificate fingerprint).</summary>
    Dictionary<string, int> SessionsByPc()
    {
        var map = new Dictionary<string, int>();
        try
        {
            foreach (var s in sessions.Values)
            {
                if (s.Fp.Length < 8) continue;
                var key = s.Fp.Substring(0, 8);
                map[key] = map.TryGetValue(key, out var n) ? n + 1 : 1;
            }
        }
        catch { /* a session ended while counting */ }
        return map;
    }

    // ───────── accepting ─────────

    async Task AcceptLoop(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket socket;
            try { socket = await l.AcceptSocketAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException e)
            {
                if (ct.IsCancellationRequested) break;
                if (e.SocketErrorCode == SocketError.OperationAborted || e.SocketErrorCode == SocketError.Interrupted) break;
                try { await Task.Delay(100, ct); } catch (OperationCanceledException) { break; }
                continue;
            }
            catch (Exception)
            {
                break;
            }
            _ = Task.Run(() => HandleAsync(socket, ct));
        }
        if (!ct.IsCancellationRequested)
        {
            // The listening socket failed: close it, and the upkeep loop binds again within 10 seconds.
            listening = false;
            try { l.Stop(); } catch { /* already closed */ }
            SetError("The direct link stopped listening and will try again.");
        }
    }

    static string AddressOf(Socket socket)
    {
        try
        {
            if (socket.RemoteEndPoint is IPEndPoint ep)
            {
                var ip = ep.Address;
                if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                return ip.ToString();
            }
        }
        catch { /* the peer is already gone */ }
        return "";
    }

    /// <summary>
    /// 2.1: asks the country filter (Monitor\CountryList.cs, settings in the harden folder) about this address: "" = it may connect, "country" = the filter
    /// refuses it before the handshake, "blocked" = it is on the administrator's list of blocked addresses (harden\blocked.json). 2.4: a blocked address is not
    /// dropped here any more — the handshake decides, so that an enrolled PC behind it gets in (<see cref="HandleAsync"/>).
    /// Writes one "country" line per address per minute to events.json. Never throws: when in doubt the connection goes on to the normal handshake.
    /// </summary>
    string AddressRefusal(string addr)
    {
        try
        {
            if (!IPAddress.TryParse(addr, out var ip)) return "";
            var refusal = SIRemote.Monitor.CountryList.Refusal(ip);
            if (refusal != "country") return refusal;
            var record = false;
            lock (gate)
            {
                var now = DateTime.UtcNow;
                if (!countrySeen.TryGetValue(addr, out var last) || now - last > TimeSpan.FromMinutes(1))
                {
                    if (countrySeen.Count > 2000) countrySeen.Clear();
                    countrySeen[addr] = now;
                    record = true;
                }
            }
            if (record) AddEvent("country", addr, "");
            return "country";
        }
        catch (Exception) { return ""; }
    }

    /// <summary>The in-memory flood block: repeated failed handshakes from this address within the last 10 minutes (<see cref="Strike"/>). Acts before the handshake.</summary>
    bool IsBlocked(string addr)
    {
        lock (gate)
        {
            return strikes.TryGetValue(addr, out var s) && s.BlockedUntil > DateTime.UtcNow;
        }
    }

    /// <summary>Counts a failed handshake. After 5 within 60 seconds the address is blocked for 10 minutes (in memory only).</summary>
    void Strike(string addr, string fp, string why)
    {
        // 4.10: an address inside a network (or this computer) is never blocked by an automatic rule, not even for 10 minutes in memory
        if (SIRemote.Monitor.Firewall.IsLan(addr)) { AddEvent("refused", addr, fp); return; }
        var blockedNow = false;
        lock (gate)
        {
            var now = DateTime.UtcNow;
            if (!strikes.TryGetValue(addr, out var s))
            {
                s = new Strikes { First = now };
                strikes[addr] = s;
            }
            if (now - s.First > FailWindow) { s.First = now; s.Count = 0; }
            s.Count++;
            if (s.Count >= FailLimit && s.BlockedUntil <= now)
            {
                s.BlockedUntil = now + BlockFor;
                s.Count = 0;
                blockedNow = true;
            }
            if (strikes.Count > 5000)
            {
                foreach (var old in strikes.Where(p => p.Value.BlockedUntil < now && now - p.Value.First > FailWindow).Select(p => p.Key).ToList())
                    strikes.Remove(old);
            }
        }
        AddEvent(blockedNow ? "blocked" : "refused", addr, fp);
        if (blockedNow) Log.Write("direct: blocked an address after repeated failed connections");
        else if ((DateTime.UtcNow - lastRefusedLog).TotalSeconds >= 30)
        {
            lastRefusedLog = DateTime.UtcNow;
            Log.Write("direct: refused a connection (" + why + ")");
        }
    }

    /// <summary>2.4.2: one log line per minute at most for probes (a port check is not worth a line each).</summary>
    void NoteProbe()
    {
        if ((DateTime.UtcNow - lastProbeLog).TotalSeconds < 60) return;
        lastProbeLog = DateTime.UtcNow;
        Log.Write("direct: probe (a connection that sent nothing and closed at once; not counted as a failed handshake)");
    }

    void AddEvent(string kind, string addr, string fp)
    {
        lock (gate)
        {
            events.Add(new DirectEvent
            {
                At = DateTimeOffset.Now.ToString("o"),
                Addr = addr,
                Kind = kind,
                Fp = fp.Length >= 8 ? fp.Substring(0, 8) : fp,
            });
            if (events.Count > MaxEvents) events.RemoveRange(0, events.Count - MaxEvents);
            eventsDirty = true;
        }
    }

    static void KeepAlive(Socket socket)
    {
        try
        {
            socket.NoDelay = true;
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 60);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 15);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 4);
        }
        catch { /* a socket option this Windows does not know is not a reason to refuse the PC */ }
        try
        {
            // 256 KB buffers so a fast link is not held back by the default window (each option on its own, never a reason to refuse the PC)
            socket.ReceiveBufferSize = 262144;
            socket.SendBufferSize = 262144;
        }
        catch { }
    }

    // ───────── one connection ─────────

    async Task HandleAsync(Socket socket, CancellationToken ct)
    {
        var addr = "";
        var counted = false;
        var stage = 0;                  // 0 = handshake, 1 = connecting to Remote Desktop, 2 = forwarding
        var fp = "";
        var addrBlocked = false;        // 2.4: the address is on the administrator's list of blocked addresses: decided inside the handshake, not before
        var why = "";                   // what the handshake refused, for the log (never the address)
        var started = DateTime.UtcNow;
        CountingStream? wire = null;    // 2.4.2: counts the bytes the other side sent, so a bare connect-and-close (a reachability probe) is told from a failed handshake
        SslStream? ssl = null;
        TcpClient? rdp = null;
        Session? session = null;
        try
        {
            addr = AddressOf(socket);
            // the order of the checks: 1. flood block (repeated failed handshakes, in memory) and 2. country filter drop the connection before any TLS work;
            // 3. the handshake: no certificate, or one not on the allow-list → refused (and so is a blocked address, since only an enrolled certificate gets past
            // this point); an allow-listed certificate → 4. BruteGuard (a PC blocked by the main administrator), never the block of its address
            if (addr.Length > 0 && IsBlocked(addr)) return;
            if (addr.Length > 0)
            {
                var refusal = AddressRefusal(addr);
                if (refusal == "country") return;      // 2.1: country filter
                addrBlocked = refusal == "blocked";    // 2.4: see the handshake below
            }
            if (Interlocked.Increment(ref handshakes) > MaxHandshakes)
            {
                Interlocked.Decrement(ref handshakes);
                return;
            }
            counted = true;
            KeepAlive(socket);

            wire = new CountingStream(new NetworkStream(socket, true));
            ssl = new SslStream(wire, false);
            var options = new SslServerAuthenticationOptions
            {
                ServerCertificate = cert,
                ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ApplicationProtocols = new List<SslApplicationProtocol> { new SslApplicationProtocol(DirectStore.Alpn) },
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
                {
                    if (certificate is null) return false;
                    var seen = DirectStore.Fingerprint(certificate);
                    fp = seen;
                    var enrolled = allow.Contains(seen);
                    // 2.4: an address the administrator blocked (blocked.json) is refused here, once the certificate was seen, so that an enrolled PC behind
                    // that address (an office whose public address was blocked after wrong passwords over plain Remote Desktop) still gets in; anything else
                    // from such an address is refused like a PC that is not on the allow-list
                    if (!enrolled) { why = addrBlocked ? "address blocked" : "certificate not allowed"; return false; }
                    if (BruteRefused(seen, addr, true)) { why = "PC blocked after wrong passwords"; return false; }   // 2.3: blocked by the main administrator
                    return true;
                },
            };
            using (var hs = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                hs.CancelAfter(HandshakeTimeout);
                await ssl.AuthenticateAsServerAsync(options, hs.Token);
            }
            Interlocked.Decrement(ref handshakes);
            counted = false;

            if (fp.Length == 0 && ssl.RemoteCertificate is { } remote) fp = DirectStore.Fingerprint(remote);
            if (!allow.Contains(fp)) { Strike(addr, fp, addrBlocked ? "address blocked" : "certificate not allowed"); return; }
            // 2.4: a completed handshake with an allow-listed certificate proves a genuine SI Remote PC at this address: BruteGuard counts the address as
            // known-good (Windows logs these sign-ins as 127.0.0.1, so event 4624 never shows it), and the monitor lifts a block it holds in its next pass
            NoteLinkSuccess(addr);
            if (sessions.Count >= MaxSessions) return;

            // 2.3: the first bytes decide: "SIRA1\n" is a password pre-check (answered here, then closed); anything else is Remote Desktop and is passed on whole.
            var head = await PeekAsync(ssl, PreCheckMagic.Length, ct);
            if (head is null) return;                                   // closed, or nothing within the handshake time
            if (head.Length == PreCheckMagic.Length && head.AsSpan().SequenceEqual(PreCheckMagic))
            {
                await PreCheckAsync(ssl, fp, addr, ct);
                return;
            }
            if (head.Length == ShotMagic.Length && head.AsSpan().SequenceEqual(ShotMagic))
            {
                await ShotUploadAsync(ssl, fp, ct);   // 2.6 DEVICE: stored under <DataDir>\shots, served to the admin by Monitor\ShotsApi
                return;
            }
            // 2.8: a managed-only PC (an admin took remote desktop away) keeps its check-in and screenshots but gets no Remote Desktop
            if (SIRemote.Monitor.PcIdentity.Lookup(fp) is { Rdp: false })
            {
                AddEvent("managed", addr, fp);
                return;
            }
            Stream fromPc = head.Length > 0 ? new PrefixedStream(head, ssl) : (Stream)ssl;

            stage = 1;
            rdp = new TcpClient { NoDelay = true };
            using (var cc = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cc.CancelAfter(ConnectTimeout);
                await rdp.ConnectAsync(IPAddress.Loopback, DirectStore.RdpPortNow(), cc.Token);
            }
            KeepAlive(rdp.Client);
            try
            {
                // 2.1: the usage monitor learns which PC a Windows sign-in came from by matching this local port with the sign-in event
                if (rdp.Client.LocalEndPoint is IPEndPoint localEnd) DirectStore.AddConn(localEnd.Port, fp, addr);   // 4.10: with the address
            }
            catch { /* identity is optional */ }

            stage = 2;
            session = new Session { Id = Interlocked.Increment(ref nextId), Fp = fp, Cts = CancellationTokenSource.CreateLinkedTokenSource(ct) };
            sessions[session.Id] = session;
            AddEvent("ok", addr, fp);
            if (!allow.Contains(fp)) session.Cts.Cancel();   // removed while we were connecting

            var rdpStream = rdp.GetStream();
            var token = session.Cts.Token;
            var toRdp = Pump(fromPc, rdpStream, token);
            var toPc = Pump(rdpStream, ssl, token);
            await Task.WhenAny(toRdp, toPc);
            try { session.Cts.Cancel(); } catch { /* ended already */ }
            await Task.WhenAny(Task.WhenAll(toRdp, toPc), Task.Delay(2000));
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested)
            {
                // 2.4.2: a connection that sent nothing and went away within a second is a reachability probe ("Check from outside" in the admin window,
                // a port scanner, a load balancer's health check): noted, never counted as a failed handshake
                if (stage == 0 && wire is not null && wire.BytesRead == 0 && e is not OperationCanceledException && (DateTime.UtcNow - started) < ProbeWindow) NoteProbe();
                else if (stage == 0) Strike(addr, fp, e is OperationCanceledException ? "no handshake in time" : why.Length > 0 ? why : "certificate not allowed");
                else if (stage == 1 && (DateTime.UtcNow - lastRefusedLog).TotalSeconds >= 30)
                {
                    lastRefusedLog = DateTime.UtcNow;
                    Log.Write("direct: Remote Desktop on this server did not answer");
                }
            }
        }
        finally
        {
            if (counted) Interlocked.Decrement(ref handshakes);
            if (session is not null)
            {
                sessions.TryRemove(session.Id, out _);
                try { session.Cts?.Dispose(); } catch { /* ended already */ }
            }
            try { rdp?.Dispose(); } catch { /* ended already */ }
            try { ssl?.Dispose(); } catch { /* ended already */ }
            try { socket.Dispose(); } catch { /* ended already */ }
        }
    }

    // ───────── 2.3: password pre-check in band ─────────

    static readonly byte[] PreCheckMagic = Encoding.ASCII.GetBytes("SIRA1\n");
    static readonly byte[] ShotMagic = Encoding.ASCII.GetBytes("SIRS1\n");   // 2.6 DEVICE: an in-band screenshot upload from a PC
    const int PreCheckMaxLine = 8192;
    const int ShotMaxBytes = 3 * 1024 * 1024;   // a 1600-pixel JPEG is well under 1 MB; anything bigger is not a screenshot

    /// <summary>
    /// 2.3: asks BruteGuard (harden\brute.json) whether this PC is blocked after too many wrong passwords (2.4: by the main administrator only; with
    /// <paramref name="enrolled"/> a block of the address never counts). Never throws; when in doubt the PC is let in.
    /// </summary>
    static bool BruteRefused(string certFp, string addr, bool enrolled)
    {
        try { return SIRemote.Monitor.BruteGuard.Refused(certFp, addr, enrolled); }
        catch (Exception) { return false; }
    }

    /// <summary>2.4: tells BruteGuard that an enrolled PC is at this address (see <see cref="SIRemote.Monitor.BruteGuard.NoteLinkSuccess"/>). Never throws.</summary>
    static void NoteLinkSuccess(string addr)
    {
        try { SIRemote.Monitor.BruteGuard.NoteLinkSuccess(addr); }
        catch (Exception) { /* a missed note costs nothing */ }
    }

    /// <summary>
    /// Reads the first bytes a PC sends after the handshake, at most <paramref name="want"/>, within the handshake time. Stops early when what came so far
    /// can no longer be the pre-check magic (Remote Desktop starts with 0x03). Null when the PC closed or sent nothing in time. The bytes are never lost:
    /// the caller passes them on.
    /// </summary>
    static async Task<byte[]?> PeekAsync(Stream s, int want, CancellationToken ct)
    {
        var buffer = new byte[want];
        var have = 0;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(HandshakeTimeout);
            while (have < want)
            {
                var n = await s.ReadAsync(buffer.AsMemory(have, want - have), timeout.Token);
                if (n <= 0) break;
                have += n;
                // 2.6: keep reading while the bytes so far are still the start of a pre-check (SIRA1) or a screenshot upload (SIRS1); anything else is Remote Desktop
                if (!buffer.AsSpan(0, have).SequenceEqual(PreCheckMagic.AsSpan(0, have)) && !buffer.AsSpan(0, have).SequenceEqual(ShotMagic.AsSpan(0, have))) break;
            }
        }
        catch (Exception) { /* closed or out of time: what we have decides */ }
        if (have == 0) return null;
        return have == want ? buffer : buffer.AsSpan(0, have).ToArray();
    }

    /// <summary>
    /// The pre-check: one JSON line {"user","password","pc","v"} (at most 8 KB) after the magic, one JSON line back, then the connection is closed.
    /// The check itself (Windows, the person's rules, BruteGuard) is <see cref="SIRemote.Monitor.AuthCheck"/>. Nothing about the line is logged.
    /// </summary>
    static async Task PreCheckAsync(SslStream ssl, string fp, string addr, CancellationToken ct)
    {
        string? line = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(HandshakeTimeout);
            var buffer = new byte[PreCheckMaxLine];
            var have = 0;
            while (have < buffer.Length)
            {
                var n = await ssl.ReadAsync(buffer.AsMemory(have, buffer.Length - have), timeout.Token);
                if (n <= 0) break;
                var end = Array.IndexOf(buffer, (byte)'\n', have, n);
                have += n;
                if (end >= 0) { line = Encoding.UTF8.GetString(buffer, 0, end); break; }
            }
            Array.Clear(buffer, 0, buffer.Length);
        }
        catch (Exception) { line = null; }

        SIRemote.Monitor.AuthCheck.Answer answer;
        if (line is null) answer = SIRemote.Monitor.AuthCheck.Error("The request was not understood. Try again.");
        else
        {
            var req = SIRemote.Monitor.AuthCheck.Parse(line);
            answer = req is null
                ? SIRemote.Monitor.AuthCheck.Error("The request was not understood. Try again.")
                : await SIRemote.Monitor.AuthCheck.RunAsync(req.User, req.Password, req.Pc, fp, addr);
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(HandshakeTimeout);
            var bytes = Encoding.UTF8.GetBytes(answer.ToJsonLine());
            await ssl.WriteAsync(bytes.AsMemory(0, bytes.Length), timeout.Token);
            await ssl.FlushAsync(timeout.Token);
            try { await ssl.ShutdownAsync(); } catch (Exception) { /* the PC may have closed first */ }
        }
        catch (Exception) { /* the PC went away: nothing to answer */ }
    }

    /// <summary>
    /// 2.6 DEVICE: a screenshot sent in-band by a PC: the magic "SIRS1\n", then one JSON line {"pc","at","size"} (at most 4 KB) and exactly
    /// `size` bytes of JPEG. Stored under &lt;DataDir&gt;\shots by <see cref="SIRemote.Monitor.ShotStore"/> and served to the admin by ShotsApi.
    /// The PC's certificate has already been checked on the allow-list; nothing about the picture is logged.
    /// </summary>
    static async Task ShotUploadAsync(SslStream ssl, string fp, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            // the JSON header line
            var hdr = new byte[4096];
            var have = 0;
            var after = 0;   // the first bytes of the picture may arrive in the same read as the header line: they start at hdr[after]
            string? line = null;
            while (have < hdr.Length)
            {
                var n = await ssl.ReadAsync(hdr.AsMemory(have, hdr.Length - have), timeout.Token);
                if (n <= 0) break;
                var end = Array.IndexOf(hdr, (byte)'\n', have, n);
                have += n;
                if (end >= 0) { line = Encoding.UTF8.GetString(hdr, 0, end); after = end + 1; break; }
            }
            if (line is null) return;
            long size = 0;
            var pc = "";
            using (var doc = JsonDocument.Parse(line))
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                if (root.TryGetProperty("pc", out var p) && p.ValueKind == JsonValueKind.String) pc = (p.GetString() ?? "").Trim().ToLowerInvariant();
                if (root.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out var s)) size = s;
            }
            if (size <= 0 || size > ShotMaxBytes) return;
            var pcId = pc.Length == 16 && pc.All(Uri.IsHexDigit) ? pc : (fp.Length >= 16 ? fp.Substring(0, 16) : fp);
            var buf = new byte[size];
            var got = 0;
            var spill = have - after;   // picture bytes already read with the header
            if (spill > 0)
            {
                if (spill > size) return;   // more than the header promised
                Array.Copy(hdr, after, buf, 0, spill);
                got = spill;
            }
            while (got < size)
            {
                var n = await ssl.ReadAsync(buf.AsMemory(got, (int)(size - got)), timeout.Token);
                if (n <= 0) break;
                got += n;
            }
            if (got != size) return;
            SIRemote.Monitor.ShotStore.Save(pcId, buf, DateTime.UtcNow);
            try
            {
                var ok = Encoding.UTF8.GetBytes("{\"ok\":true}\n");
                await ssl.WriteAsync(ok.AsMemory(0, ok.Length), timeout.Token);
                await ssl.FlushAsync(timeout.Token);
                try { await ssl.ShutdownAsync(); } catch (Exception) { /* the PC may have closed first */ }
            }
            catch (Exception) { /* the PC went away */ }
        }
        catch (Exception) { /* a bad upload simply ends */ }
    }

    /// <summary>2.4.2: the connection's stream with a count of the bytes the other side sent (read before the TLS layer sees them).</summary>
    sealed class CountingStream : Stream
    {
        readonly Stream inner;
        long bytesRead;

        public CountingStream(Stream inner) { this.inner = inner; }

        public long BytesRead => Interlocked.Read(ref bytesRead);

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => inner.WriteAsync(buffer, offset, count, ct);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => inner.WriteAsync(buffer, ct);

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            if (n > 0) Interlocked.Add(ref bytesRead, n);
            return n;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            var n = await inner.ReadAsync(buffer, offset, count, ct);
            if (n > 0) Interlocked.Add(ref bytesRead, n);
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var n = await inner.ReadAsync(buffer, ct);
            if (n > 0) Interlocked.Add(ref bytesRead, n);
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { try { inner.Dispose(); } catch { /* closed already */ } }
            base.Dispose(disposing);
        }
    }

    /// <summary>A read-only stream that gives back the bytes already peeked, then reads on from the connection. Writes go straight through.</summary>
    sealed class PrefixedStream : Stream
    {
        readonly byte[] head;
        readonly Stream inner;
        int at;

        public PrefixedStream(byte[] head, Stream inner) { this.head = head; this.inner = inner; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => inner.WriteAsync(buffer, ct);

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (at < head.Length)
            {
                var n = Math.Min(count, head.Length - at);
                Array.Copy(head, at, buffer, offset, n);
                at += n;
                return n;
            }
            return inner.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (at < head.Length)
            {
                var n = Math.Min(buffer.Length, head.Length - at);
                head.AsMemory(at, n).CopyTo(buffer);
                at += n;
                return new ValueTask<int>(n);
            }
            return inner.ReadAsync(buffer, ct);
        }

        protected override void Dispose(bool disposing)
        {
            // the connection itself is disposed by its owner
            base.Dispose(disposing);
        }
    }

    /// <summary>Copies bytes until either side ends. Never throws: a closed or cancelled connection simply ends the copy.</summary>
    static async Task Pump(Stream from, Stream to, CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var n = await from.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                if (n <= 0) break;
                await to.WriteAsync(buffer.AsMemory(0, n), ct);
            }
        }
        catch { /* the connection ended */ }
    }
}

/// <summary>
/// A tiny answer on 127.0.0.1 for the usage monitor and Server Setup, the same shape the connection program gives in tunnel mode:
/// GET /ready → { "readyConnections": 1 } while the direct link listens, 0 and HTTP 503 otherwise. Only this computer can reach it.
/// </summary>
internal sealed class DirectHealth : IDisposable
{
    readonly int port;
    readonly Func<bool> ready;
    readonly CancellationTokenSource cts = new();
    TcpListener? listener;
    Task? loop;

    public DirectHealth(int port, Func<bool> ready)
    {
        this.port = port;
        this.ready = ready;
    }

    public void Start()
    {
        var l = new TcpListener(IPAddress.Loopback, port);
        l.Start(16);
        listener = l;
        var token = cts.Token;
        loop = Task.Run(() => AcceptLoop(l, token));
    }

    async Task AcceptLoop(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await l.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception)
            {
                try { await Task.Delay(200, ct); } catch (OperationCanceledException) { break; }
                continue;
            }
            _ = Task.Run(() => Answer(client, ct));
        }
    }

    async Task Answer(TcpClient client, CancellationToken ct)
    {
        try
        {
            using (client)
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(2000);
                var stream = client.GetStream();
                var buffer = new byte[1024];
                _ = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeout.Token);
                var up = ready();
                var body = up ? "{\"readyConnections\":1}" : "{\"readyConnections\":0}";
                var head = $"HTTP/1.1 {(up ? "200 OK" : "503 Service Unavailable")}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                var bytes = Encoding.ASCII.GetBytes(head + body);
                await stream.WriteAsync(bytes.AsMemory(0, bytes.Length), timeout.Token);
            }
        }
        catch { /* the caller went away */ }
    }

    public void Dispose()
    {
        try { cts.Cancel(); } catch { /* already cancelled */ }
        try { listener?.Stop(); } catch { /* already stopped */ }
        try { loop?.Wait(1000); } catch { /* stopping */ }
    }
}
