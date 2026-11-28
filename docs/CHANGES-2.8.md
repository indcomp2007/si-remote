# SI Remote 2.8 — organisations, SI Remote Local Admin, compact admin window

Not yet run on real Windows machines. Cloud service and admin page are tested in the sandbox (worker tests 1229 passed, page tests 278 passed).

## What changes for whom

| Who | What they get |
|---|---|
| Solution Infotech (super-admin) | **SI Remote Admin** (AdminSetup) opens on **Organisations**. One organisation opens on big tiles: Servers, Local admins, PCs & laptops, Device rules, Tags, Policies & locks, Account & billing. |
| A client's own admin | New program **SI Remote Local Admin** (LocalAdminSetup), green, its own name. Opens straight on their organisation and shows only what Solution Infotech gave them. |
| The server | **ServerSetup** is a connector only: no "Open dashboard", no sign-in on the server, no Start-menu "SI Remote Dashboard" (removed on update). It says where the settings went. |
| Office PCs | **UserSetup** as before. An admin can make a PC **managed only**: it keeps reporting, follows rules and takes commands, but has no Connect, no remote screen (hotkey and old shortcuts say why), and a 2.8 server refuses its remote screen. Laptops/desktops are now reported in the inventory. |

## Hierarchy

Organisation → servers · local admins · PCs & laptops · users. Organisations are made automatically from the client names servers already have (servers with the same client name, any spelling, join one organisation). A server's client name always equals its organisation's name.

**Tags** group PCs by site: every organisation starts with HO and Branch; admins add, rename and remove tags. A new PC has no tag ("New").

## Local admins and rights (set by Solution Infotech in Organisation → Local admins)

- **A · Server monitoring & changes** — per server ticked. It is the old per-server admin (same table), so every server page works as before.
- **B · Local network & users** — per tag ticked (or "All tags", which also sees new PCs), with ticks: approve/block PCs · assign people and remote desktop · program rules* · website rules* · USB/print/clipboard · screenshots · laptop location · message/lock/log off/restart/shut down · theft lock settings and forgetting saved sign-ins.
  (*stored now; the PC program uses them from the next update.)
- Either or both. **Send sign-in code** e-mails a one-time code (15 minutes) for SI Remote Local Admin.
- Solution Infotech can do everything a local admin can.

## Locks (Organisation → Policies & locks)

Solution Infotech can lock: USB drives, Screenshots, Inventory, Working hours, Remote desktop access. Local admins see a red padlock "… · set by Solution Infotech" and cannot change it; the service refuses it too.

## The admin window (both programs)

- Every level opens on big tiles that say what is inside, with a key number and a badge when something needs attention.
- A server opens on its **home**: Live now, People, PCs & devices, Security, Backups, Server settings, Activity. Inside a section only that section's pages show, with **Home** to go back. The path *Organisations / Office Traders* sits above the server's name.
- PCs & laptops: one compact table for the whole organisation (all its servers) with filters (new, laptops, desktops, offline, managed only, blocked, theft-locked), tag list, search, export, bulk actions (set tag, person, remote desktop, USB, block, commands) and a details window (hardware, disks, addresses, antivirus, BitLocker, programs, rules, waiting commands).
- Device rules for every PC or one tag (screenshots, inventory interval).
- Tighter layout overall (smaller header, paddings, rows).
- Program versions accepts **LocalAdminSetup.exe** and shows who runs it.

## Cloud service (worker-2.8.js)

- New: `orgs.part.js`. Tables orgs, org_tags, org_admins, org_locks (made automatically). Columns servers.org_id, devices.tag / rdp / assigned.
- Routes under `/console/api` and `/a/api`: `GET/POST /orgs`, `/org/<id>` (GET, rename POST, `/delete`), `/servers`, `/tags`, `/admins`, `/admins/<email>` DELETE, `/admins/<email>/code`, `/locks`, `/pcs` (GET, POST tag/assigned/rdp/usb/status), `/pc/<sub>/<id>`, `/rules`, `/command`.
- `/me` lists `orgs` and announces `features.orgs`. The check-in answer carries `rdp`; the server allow-list carries `rdp:false` for managed-only PCs; hosted-link PCs that are managed only lose their access token.
- Releases: kind `localadmin` (LocalAdminSetup). SI Remote Local Admin pairs as platform `windows-local`.
- WORKER_VERSION 2.8.

## Build

`build.cmd` makes four programs now: ServerSetup, UserSetup, AdminSetup, **LocalAdminSetup** (+ worker-2.8.js). Version base 2.8.

## Rollout

1. Build 2.8 on the PC. 2. Paste worker-2.8.js into the Worker. 3. Install AdminSetup-2.8 by hand once. 4. Program versions: upload ServerSetup, UserSetup, AdminSetup and LocalAdminSetup 2.8, make each current. 5. In SI Remote Admin: Organisations → check that each client became an organisation → Local admins → add the client's admins → Send sign-in code. 6. Give them LocalAdminSetup-2.8.exe.

Existing per-server admins keep working in AdminSetup; move them to SI Remote Local Admin when convenient.

## Not in 2.8 yet

PC-side program install/remove blocking, website rules, app allow/usage, program history reports, duration-based access on the PC, and an approval queue for new PCs (new PCs show as "New" until tagged). Laptop location shows what the theft lock reports (Wi-Fi, address); live GPS location is not built.
