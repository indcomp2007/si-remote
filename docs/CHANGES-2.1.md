# SI Remote 2.1 – what changed (written, NOT yet compiled or run on a real machine)

## Security (like TS Plus)
* **Ransomware shield** (Security tab): watches chosen folders (default: fixed drives) plus hidden decoy files. A burst of changes or a damaged decoy raises an alarm. Reaction: *Stop the suspect and alert* (default), *Alert only*, or *Lockdown* (shares read-only until Clear). Never touches administrators or services (alert only). Test and Clear buttons. Heuristic: it can miss slow encryption and can false-alarm on bulk copies; keep real backups.
* **Programs in user folders**: blocks running programs from Downloads, Desktop, Temp, AppData\Roaming (Software Restriction Policies; administrators excluded; exceptions list; scripts optional). Can stop per-user installers working. Fully reverted by switching off or uninstalling.
* **Country filter**: allow or block by country (ipdeny lists, refreshed weekly). Works on the Direct link only.
* **Blocked addresses**: list, block (single IPv4, optional minutes) and unblock; applies to RDP port and Direct link.
* Working hours per person already existed; **Allowed PCs** now binds a person to a PC by hardware ID.

## PC identity
Each PC reports a hardware ID (salted hashes of system UUID, board, disk and network serials, Windows install). Id = first 16 hex of SHA-256 over the stable parts; two of three must match. Raw serials never leave the PC. PCs tab shows model, Windows, short ID and warns about duplicate names. Unknown identity never locks anyone out (falls back to name).

## Smoother Remote Desktop
* Window opens at once with "Connecting…" (service start no longer blocks).
* Dynamic resolution, real pixels, scale factors, performance flags, compression, bitmap cache; .rdp fallback tuned.
* Direct link sockets: NoDelay, keep-alive, 256 KB buffers.
* Server **Smooth display** switch (Details): hardware graphics before software and TCP-only transport, written as policy values, reverted on off/uninstall; takes effect at next sign-in.

## Windows users
Clearer errors (exists, group name, password rules, access denied), diagnosis banner, password-rule hint, warnings; local dashboard may change users, an administrator cannot.

## New look
Web console restyled (colour tokens, header band, cards, tables, dialogs, phone layout). Server Setup, PC Setup and the connection window have a brand band and flat modern controls.

## Worker
WORKER_VERSION 2.1; relays /api/ransom, /api/harden, /api/tuning (monitor 2.1+ only).

## Known limits / unverified on Windows
SRP path wildcards and admin exemption under UAC; lockdown also blocks admins/SYSTEM on locked shares; SelectTransport value; per-monitor DPI in the connection window; 4624 source-port matching; secedit; SMBIOS parsing; FileSystemWatcher load on busy servers. Test round needed.
