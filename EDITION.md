# SI Remote (hosted edition)
For clients who take a server subscription from us. Runs on our cloud service.

## Contains
- ServerSetup, UserSetup, AdminSetup, LocalAdminSetup (src\)
- Cloud service (worker\), admin page (web\), phone app (mobile\)
- **SI AMC is included**: AMC sites are managed from this edition's cloud console.
- MeshCentral remote help (tools\mesh\, src\Shared\MeshHelp.cs) for super-admins and admins.
- release-push.txt: build upload key (secret, never ship).

## Shared parts (keep in sync across the three folders)
- `src\Shared\` (incl. MeshHelp.cs, Secrets.cs) — used by every edition.
- `src\ClientSetup\` — UserSetup (all editions), LocalAdminSetup (SI Remote, SI Local), AdminSetup (SI Remote).
- `tools\mesh\` — MeshCentral help-server install script.
A fix in a shared part must be copied to the other folders that have it.
Copied from E:\SIRemote-v3\SIRemote-4.3 (version 4.7) on 26 Nov 2026. Secrets.cs is private: never zip or ship it.
