# SI Remote 1.9 – what is new

Status: written on the server side, **not yet compiled or run**. The first build on the PC may show compile errors; send `build.log` and they will be fixed. The page (122 browser checks) and the Worker (423 checks) were tested against mocks only.

## What changed (answers to the 19:10 list)
a. **No repeated Windows password.** PC client: "Remember on this PC" saves the sign-in encrypted for that Windows user only (`%LOCALAPPDATA%\SIRemote\signin.dat`). The main administrator can switch this off for a whole server (Details → "Remote Desktop sign-in"). Shift while opening the window shows the sign-in again; "Forget the saved sign-in" removes it.
b. **Network page hidden.** Off for everybody by default. Only the main administrator can switch it on per server (Details → "Network page"). While off the server does no scanning and `/api/network*` answers 403.
c. **Server name, not 127.0.0.1.** The connection opens in SI Remote's own window titled with the server name. If that window cannot start, Windows' own Remote Desktop opens with its address bar hidden.
d. **People at one time (seats).** Users & access → "People at one time" (0 = no limit); administrators do not count by default. The newest person over the limit is signed off with the message "This server is full". Dashboard shows "N of M".
e. **Windows users tab.** Create, update, delete, reset password, enable/disable, unlock. Local accounts fully; on a domain controller the same calls act on domain accounts; on a domain member server a stored domain login is used (best effort, untested). Administrators can look, only the main administrator can change. Group Policy editing is **not** included (password policy only).
f. **Password rules.** Minimum length, maximum/minimum age, history, lockout, complexity, and "always ask for password" (shown and can be cleared).
g. **Own connection window.** Embedded Remote Desktop control: no yellow bar, no address shown. Real RemoteApp (single programs) needs the Remote Desktop Services role and is not part of 1.9.
h. **Backup tab** (main administrator). Scheduled jobs: folders and SQL Server databases (needs `sqlcmd`) → zip, optionally AES-256 encrypted (`.sirbak`) → folder / network share, FTP/FTPS, or S3-compatible storage (IDrive e2, Cloudflare R2). Keep N copies. Test destination button. Failed run raises an alert.
   **Restore:** double-click is not registered; run `SIRemoteServer.exe --restore "<file>"` (or without the file) – a small window asks for the file, the password if encrypted, and a folder; it never overwrites.
j. **Licences.** SI Remote does not remove the need for Remote Desktop Services client access licences (CALs) and does not change Windows to allow extra sessions. Use licences that match your use.

## Updating
Server Setup 1.9 on every server first, then the Worker (`worker/worker.js` pasted into the Cloudflare editor), then client PCs. New pages need a 1.9 monitor; older servers show "Update this server to 1.9 to use this."

## Known limits / untested
* Domain member and domain controller paths, the ActiveX window, secedit, S3 signing (IDrive/R2), FTP behaviour: untested on real systems.
* The dashboard opened on the server itself has role "administrator", so it cannot use Network or seats.
* S3 uploads up to 4.5 GiB per file.
* Flutter phone app changes (N of M people) are not compiled.
