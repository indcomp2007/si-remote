# SI Remote 2.0 – Direct link

Status: written and statically checked on the server side; compiled on the PC build; **not yet run between a real server and a real PC**. Plan: `docs/DESIGN-2.0-direct.md`, contract: `docs/CONTRACT-2.0.md`.

## What it does
* New default for new servers: **Direct link**. PCs connect to the server's address over one TCP port (default 443, or another if 443 is busy) using TLS with certificates on both sides. The server only completes a handshake with a PC whose certificate it knows (the list comes from the console); everyone else gets a failed handshake and nothing else. The PC checks the server's certificate by its fingerprint (no public certificate authority).
* Remote Desktop's own port (3389) stays closed to the network; the link forwards to it on the server itself.
* **Hosted link** (the older private connection through a hosting service) stays available. A main administrator can switch a server either way in Details → "How PCs connect". PCs switch themselves at their next check-in; no new key is needed (a new key still works, and carries the address for new PCs).
* Existing servers stay on the hosted link until switched. Update every server to 2.0 first, then paste the new `worker/worker.js` into the Worker, then update PCs.
* Address: a name or IP the PCs use (Details → address); empty = the server's public address.
* Protection on the open port: handshake limit and timeout, address blocking after repeated failures (with an e-mail alert), "only allowed addresses" scopes the firewall rule, every PC listed by certificate tag in the PCs tab, revoking a PC cuts its open connection.

## Limits
* One port is open on the server's address. Without a valid PC certificate nothing answers, but a flood of traffic is not absorbed by anyone.
* The console, keys, alerts, e-mails and phone app still run on the hosting service (Worker). Only the Remote Desktop path is independent.
* TLS 1.2 and 1.3 are both accepted (Windows 10 has no TLS 1.3 server/client in .NET 8 on all builds).
* Needs a static address (or name) and a router/firewall port forward for the direct port.
* Not tested on real machines: certificate use by Windows (SChannel), the firewall rule, mode switching, the Worker against the real provider API.

## Version number
Builds are now `2.<n>`: `version2.txt` holds the next number (starts at 0). The old `version.txt` is no longer used.
