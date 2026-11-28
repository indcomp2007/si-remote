# SI Remote 2.6 – what changed (written and checked, NOT yet run on real machines)

Four things for the PCs and the people who use them, and a few more buttons for the administrator. Everything new needs the 2.6 server program (the admin page says "Update this server to 2.6 to use this." on an older server) and, where the PC takes part, the 2.6 PC program.

## Published apps (Details → Published apps)
* The main administrator publishes a program that is installed on the server (pick it from the server's Start menu or type the path of its .exe; optional display name and arguments). The server extracts the program's icon.
* Every PC set up on that server gets a Desktop shortcut "<App> - <server>" within a few minutes. Opening it signs in as usual (same sign-in screen, saved password, hotkey) and shows only that program as a window on the PC, not the whole remote desktop. Closing the program ends the session.
* Remove takes the shortcut away at the PC's next check-in. Removing the last app puts the server's registry back exactly as it was.
* An administrator sees the list but cannot add or remove.

## Sharing: files, printers, copy and paste (Details → Sharing defaults; Users & access → person → Sharing)
* **Files from the PC**: one folder of the PC, "SI Remote Transfer" in the person's profile, is given its own drive letter (T:, or the next free one) and only that drive is shared with the server. It shows as "My PC" in the SI Remote Files window and as "T on <PC>" in Explorer. Nothing else on the PC is reachable from the server.
* **Printers**: print from the server to a printer at the PC.
* **Copy and paste**: On, Text only (text and pictures, not files) or Off.
* The server's defaults apply to everyone; a person can be given more or less in the person editor ("Same as everyone" is the default). PCs learn a change at their next check-in; people see it when they connect again.

## Messages and server power
* **Message everyone…** on the Dashboard (both roles): a note on every signed-in screen (the SI Remote notice window for workspace users, a plain Windows message box for the full desktop; it closes by itself after a minute). The page reports who saw it.
* **Server power** on Details (main administrator): shut down, restart or sign everyone out, now or in 1–30 minutes, with a message. Everyone signed in sees a countdown. Each action asks twice, can be called off while the countdown runs, and is written to Activity and e-mailed as an alert.
* **Disable all users… / Enable all** on Users & access (main administrator): blocks every ordinary account on the server at once and lets them back in later; administrators are never touched. The server keeps a record of what it changed so Enable all puts back exactly those people.
* **Servers grouped by client** in the server list and the console table, with a fold per client and, for the main administrator, "Message…" and "Disable all users…" for every server of that client at once.

## Device control (Details → Device control; PCs → Device control)
* Off until the main administrator turns it on for a server. While off, PCs ignore every rule and command.
* **Rules for every PC**: screenshots on/off and how often (1–240 minutes); theft lock with the message and phone number to show; inventory every N hours.
* **Commands** to every PC or to the PCs ticked in the list: Screenshot now, Collect inventory, Lock / Unlock, Message, Shut down / Restart / Sign out (one-minute countdown shown on the PC), and Forget saved sign-ins (removes every saved Windows password from the PC; nothing else).
* **Screenshots** are only ever taken while a permanent banner "This PC is monitored by <client>" is on the PC's screen (bottom right, always on top). There is no hidden mode. Pictures (JPEG, at most 1600 px wide) go to the server, are kept 30 days, and the administrator sees them on the Device control page by day. A server on the hosted link receives them through the service at its next heartbeat.
* **Theft lock**: the PC shows a full-screen message with the phone number, is locked, and re-locks itself every two seconds while the lock is on; it reports its public address and Wi-Fi name every 5 minutes. Unlock reverses it. Accounts are never disabled.
* **Inventory** (model, serial, CPU, memory, disks, Windows version, installed programs, last user, addresses, printers, BitLocker and antivirus state), daily or on request, as a table with CSV export.
* A PC with an older program is marked "Update needed (2.6)" in the PCs list while device control is on.

## Service
* Worker 2.6: tables for published apps, device rules, commands and inventory; the new relay paths; screenshot store for hosted-link servers.

## Honest limits
* **Published apps** need Windows Server with the Remote Desktop Session Host role, or Windows 10/11 Pro, where the same registry list works but is not supported by Microsoft. Windows Home cannot do it.
* **Files and printers per person** may not be enforceable: Windows documents the drive and printer switches (fDisableCdm, fDisableCpm) for the whole machine only. SI Remote writes the per-person values anyway and tracks them, but a person turned off while the server default is on may still get the drive or the printer. The server-wide defaults are enforced. Copy and paste per person works (fDisableClip is read per user).
* **Text only** copy and paste needs a Windows that limits the clipboard by level: Server 2022 with the July 2024 update, Windows 11 22H2/23H2 with the June 2024 update, or Windows 11 24H2 / Server 2025. On an older Windows "Text only" counts as On, and the page says so.
* **Screenshots always show the banner.** It cannot be hidden; a person who wants to can cover the banner, but it is still there. The screenshots are visible to the person by design (the banner tells them).
* **Theft lock** cannot stop a thief who reinstalls Windows, removes the disk, or boots from another device. It needs the PC service (SYSTEM) to be running and the PC to reach the service. The position is a public address and a Wi-Fi name, not GPS.
* **Inventory** needs the PC service; a PC whose service is stopped reports nothing.
* **Messages** reach signed-in sessions only; a disconnected session is skipped.
* The RemoteApp, drive-redirection, clipboard-level, LockWorkStation and screenshot code is written against documented Windows interfaces but **nothing in 2.6 has been run on Windows yet**: the interop names (IMsRdpClient7 RemoteProgram2, IMsRdpClientNonScriptable3 DriveCollection), the TSAppAllowList trick on Pro editions, the subst drive inside the sign-in session, the banner window on several monitors, and the per-user policy effects all wait for a real test.
