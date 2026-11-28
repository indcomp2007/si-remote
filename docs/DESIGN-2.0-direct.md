# SI Remote 2.0 – Direct link (design, not yet built)

Goal: PCs reach a server's Remote Desktop **without any third-party service on the data path**, with the Windows RDP port (3389) closed to the network. Cloudflare Tunnel stays as an **optional** mode that an administrator can switch on per server.

## 1. Today (1.9)
* Server: `SIRemoteLink` service runs `middleman.exe` (= cloudflared) → outbound tunnel; Cloudflare Access app + tunnel ingress `rdp://localhost:<rdpPort>` are created by the Worker at set-up.
* PC: service `SIRemote` runs `middleman access rdp --hostname H --url rdp://127.0.0.1:13389` with a per-PC Cloudflare Access service token (created at enrolment); the RDP window / mstsc connects to 127.0.0.1:13389.
* Key (`SIRK1.`, AES-GCM): `{v, h (tunnel host name), n (label), p (local port), s (server id), e (enrol secret)}`.
* Control plane (console, keys, enrolment, approvals, alerts, relay to the monitor) = Cloudflare Worker + D1; the monitor polls it outbound. **This does not change in 2.0.**

## 2. Direct mode
```
 PC: RDP window -> 127.0.0.1:13389 -> [SIRemote service: DirectConnector]
        == TLS 1.3, mutual certificates, one TCP port (default 443) ==>
 Server: [SIRemoteLink service: DirectListener] -> 127.0.0.1:<rdpPort> (RDP, never reachable from the network)
```
* **Server certificate:** self-signed ECDSA P-256 made at set-up, private key protected with DPAPI (machine) and a restrictive ACL; random subject name; its SHA-256 is **pinned** by the PCs. No public CA.
* **PC certificate:** each PC makes its own key pair and self-signed certificate at enrolment (private key never leaves the PC; DPAPI machine-protected). Its SHA-256 is sent to the Worker when the PC enrols (existing approval flow), stored with the device row.
* **Allow-list:** the Worker gives the monitor the SHA-256 of every enrolled, not-revoked PC of that server; the monitor stores it (`<DataDir>\direct\devices.json`, so it works when the Worker is unreachable) and hands it to the listener. A client certificate not on the list is refused in the handshake: nothing but a TLS failure is ever seen, no banner, no application bytes. Revoking a PC removes it from the list at the next poll and drops its open connection.
* **Never raw RDP on the network.** Windows Firewall: inbound 3389 stays blocked (Security tab "port" logic unchanged); only the direct port is open, scoped by the existing "only allowed addresses" list when it is on.
* **Abuse limits:** handshake timeout 5 s; at most N half-open connections; per-address failure counter with temporary block (and a Security alert after repeated failures); one RDP forward per accepted client, byte pump both ways, idle/half-closed handling; clock-independent (no token expiry).
* **Port:** configurable per server; default 443, falls back to a free port suggestion (8443) when 443 is in use (IIS etc.). Server Setup opens/removes the firewall rule; the Details tab shows "Direct link: listening on port N / not reachable from outside" using a check the Worker can run (Worker fetch to the address -> the TLS handshake failing is the success signal).
* **Address:** the key/Worker carries `host` (DNS name preferred, IP allowed) and `port`. PCs refresh it from the Worker at every check-in, so an IP change or a mode switch does not need new keys.

## 3. Modes and switching (admin panel, main administrator only)
`link_mode` per server: `direct` (new default for new servers), `tunnel` (today's behaviour), later `both`.
* Switching to **tunnel**: Worker provisions the Cloudflare tunnel/Access app if missing (existing code), monitor/link service starts `middleman`, DirectListener stops. Switching back: the reverse; Cloudflare resources may be kept or removed (admin choice).
* PCs learn the new mode and address from the next check-in (answer gains `link: { mode, host, port, serverFp }`) and switch themselves. A newly issued key (Replace key) also carries the same data for PCs that are offline for long.
* Existing 1.x servers stay in tunnel mode until the administrator switches them.

## 4. Pieces
| Package | Work |
|---|---|
| SERVER-LINK | `DirectListener` (+ cert store, allow-list file, limits, firewall rule, health), `LinkService` runs listener or `middleman` by mode, monitor module `DirectApi` (state, port change, mode switch request, connection count in `/api/live`), Server Setup screens. |
| CLIENT | `DirectConnector` (local 127.0.0.1 listener, TLS client, pinned server cert, retry/backoff) in the `SIRemote` service; PC key pair + enrolment of its fingerprint; key `SIRK2` parser; mode switching from the check-in answer; keep tunnel path. |
| WORKER | `link_mode`, `direct_host`, `direct_port`, `server_fp` on servers; `cert_fp` on devices; enrolment accepts `certFp`; agent endpoint for the allow-list; check-in answer `link`; mode-switch endpoint (super only) with provisioning/de-provisioning; new keys (`SIRK2`); no Cloudflare call for a direct server. |
| PAGE | Details: "How PCs connect" card (Direct / Tunnel, address, port, status, switch button with explanation), PCs tab shows each PC's fingerprint (short) and "connected now"; Key tab explains key changes. |
| PHONE | read-only mode display only. |

## 5. Honest limits
* One TCP port **is open** on the server's address (Direct mode). It is silent without a valid PC certificate, but it exists. A flood of traffic is not absorbed by anyone; the ISP/firewall must handle that.
* The control plane (Worker, console, phone app, e-mails) still runs on Cloudflare. Only the Remote Desktop data path becomes independent. Self-hosting the Worker is a separate, larger project.
* Needs a reachable static address and a router port forward; two servers behind one IP need two ports.
* New code: mutual TLS, certificate handling and the handshake limits have never run on a real machine; expect a test round (server + one PC) before trusting it.
