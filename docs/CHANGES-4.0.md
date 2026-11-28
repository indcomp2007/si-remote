# SI Remote 4.0 — what changed

This is the released version number for the work that was developed as 2.9 (2.9 was never run on real machines; the jump to 4.0 is deliberate). Not yet run on real machines. Worker `VERSION 4.0` (the header of worker.js says so).

## Organisations
- **Server and Local sections (15).** Every organisation's home has two headings:
  - **Server:** Servers, and Account & period.
  - **Local:** PCs & laptops, Organisation key, Device rules, Tags, Local admins, Policies & locks.
  An organisation that only uses local controls works with no server at all.
- **Organisation key (15).** Each organisation has its own key: Local → Organisation key, with Copy and Replace.
  - UserSetup on an office PC with this key joins the PC to the organisation with no server. The PC is managed only: inventory, rules and commands, but never a remote screen.
  - Behind the scenes, the cloud service keeps a hidden "local" entry for the organisation. It is never listed as a server, billed or updated.
  - An organisation with local PCs cannot be deleted.
- **Committed numbers (1). Going over only shows a warning; nothing is stopped.**
  - **Users committed per server:** Account & period → *Users committed…*; 0 = unlimited. Each server now reports how many Windows users it has (total, enabled, disabled, admins; recounted every 30 minutes). The organisation adds them up: "28 of 20 Windows users committed".
  - **Local PCs committed per organisation:** asked when an organisation is added, and changed on the key page. Shown as "3 of 25 local PCs committed".

## Wording and layout
- **Billing → Period (2).** The console tab is **Periods**, the column is **Period**, the e-mails say "period", and the CSV file is `siremote-periods.csv`.
- **Local PCs and devices (14).** This name replaces "Device control" and "Status of PCs and command history". The card is **Command history**: 7 days, Done / Waiting.
- **"Let people save their password" moved (17).** It is now under PCs → **PC options…**, no longer in Server settings.
- **Alternate row colours (8)** in every list and table.
- **Less scrolling (16).** Sign-in history, organisation PCs, memory by program and browser history now show one page at a time (Previous / "1–25 of N" / Next). Some long pages are not yet redesigned as cards; that is still open.

## People and PCs
- **Program limit for everyone (4).** Save now first lists who gets the change: everyone who follows the default (admins and people with their own limit are left out), each one ticked.
  - Untick a person to keep their current limit. It is saved as their own setting.
- **Windows users (7):** counts by kind sit beside the total (Admins, Users, Disabled, Locked, Signed in, Never signed in). Click a count to filter the list.
- **Alias (6)** for a PC: select one PC → *Alias…* (server PCs and organisation PCs). The list shows the alias, with the real name in grey, and search finds it.
- **One pairing code for several servers (3):** Devices → "This code is for" → *Several servers…*, then tick the servers.
- **PC commands fixed (bug).** Shut down, restart, sign out and lock did not run reliably. Now:
  - Each power action has its own timer.
  - A pending action or lock survives a restart of the service or of the PC (`device-pending.json`).
  - Shutdown and restart are forced, and each command's result goes into `connector.log`.

## Memory by program (9, 10)
- **Live now → Memory by program.** Lists every program on the server with the memory it uses now, added up across everyone.
  - Open a program to see each person; open a person to see each process.
  - **Close** one process, or all of one person's copies. Windows' and SI Remote's own programs are never closed. Every close goes into the Activity log.
- **Proof for the Chrome/Edge rules.** The same page shows each browser memory rule as the server's registry holds it (Set to … / Not set) and the installed versions. To see whether a browser accepts a rule, open chrome://policy or edge://policy on the server.
  - These rules put unused tabs to sleep; they do not cap memory. To free memory now, close the biggest copies.

## Browser history, always (11)
- **Server: People → Browser history.**
  - Every 10 minutes, the monitor reads every person's Chrome and Edge history on the server (every profile, read only) into SI Remote's own files (`<DataDir>\history\yyyy-MM-dd.jsonl`). They are kept for 90 days.
  - Clearing the history in the browser does not remove what SI Remote already has.
  - Filters: a date range (Today / 7 days / 30 days, or any dates), a person, and a search. The most visited sites are shown. 50 visits a page.
- **PCs:** a PC that is managed (device control on) reads its Chrome and Edge history every 15 minutes and sends it with its check-ins (300 at a time, never twice). The cloud service keeps it for 60 days.
  - **Server PCs:** select a PC → **Browser history…**.
  - **Organisation PCs:** in the PC's details → **Browser history**.
- No extra library: a small reader of the browser's database file is part of SI Remote (`src/Shared/BrowserHistory.cs`).
- Tell your staff that browser history is recorded on servers and on managed PCs.

## Remote help — see a PC's screen with the person's OK
- An admin can start remote help in three places:
  - **Local PCs and devices:** select one PC → **Remote help…**.
  - **Organisation:** PC & laptop details → **Remote help…**.
  - **Care request:** open it → **Remote help…**.
- The admin can also ask to use the mouse and keyboard.
- **The person at the PC is always asked first.** A window says who is asking and offers:
  - **Allow watching only**
  - **Allow, with mouse and keyboard** (only offered when the admin asked for it)
  - **Don't allow**

  No answer within 2 minutes counts as Don't allow.
- **While help is running:**
  - The person sees a red bar at the top of the screen: "<admin> can see your screen", with **Stop**.
  - The admin's window shows the live screen, about two pictures a second. With control allowed, the admin can click, drag, scroll and type. Esc closes the window.
- **It ends when any of these happens:**
  - the person presses Stop;
  - the admin presses Stop or closes the window;
  - no picture arrives for 1 minute;
  - 2 hours pass.
- **How it travels:** everything goes through the SI Remote service, so no port is opened on the PC. Only the latest picture is kept, and it is deleted when the session ends. The Activity log records every request, every answer and every end.
- **Limit:** like all remote tools, it cannot click into programs that run as administrator on the PC.
- **New local-admin right:** "Remote help". Local admins who already have Screenshots may also use it.

## Care — "Ask for help" for people on the PCs
- **Where people find it:**
  - **Ask for help** on the SI Remote sign-in screen;
  - the **SI Remote Care** icon on every PC's desktop (made when SI Remote is installed or updated).
- **What a request holds:** what the problem is, the details, a phone number and, if the person wants, a picture of their screen.
- **How it travels:** the request goes with the PC's next check-in. The admins of the server and the local admins who look after that PC get an e-mail. If there is no such admin, Solution Infotech gets it.
- **Where admins see requests:**
  - **Care** in the header (Console → **Care requests**);
  - in an organisation: **Local → Care requests**.
- **What an admin can do with a request:** answer it, close it, open it again, start remote help or, for local admins, **Forward to Solution Infotech**. Forwarding e-mails Solution Infotech, who see forwarded requests first.
- **What the person sees:**
  - every state and answer, in the Care window;
  - a note on their screen when an answer arrives.

## Permission history
- **Console → Permissions** (Solution Infotech only) keeps every right that is given, changed or taken away:
  - server admins;
  - local admins, with rights A and B, their tags and what they may do (before and after a change);
  - signed-in admin devices that are removed;
  - the admins of a deleted server or organisation.
- Each row says who changed what and when. Open a row to see what the right was. Filter by Given / Changed / Taken away, or search. Nothing in this list is ever deleted.

## Wrong passwords: block addresses outside India, one e-mail a day
- **Outside India:** an internet address outside India is **blocked permanently at its first wrong password**. The address list of India is downloaded once a week. These are never blocked this way:
  - an exception;
  - an address someone signed in from in the last 30 days;
  - an address on the allowed list.

  This is a switch on the Security tab (on by default). Addresses in India keep the normal pause and block rules. The direct link also blocks an address outside India permanently, instead of for 10 minutes.
- **Exceptions:** an address you **unblock by hand** becomes an exception and is never blocked automatically again. It is not taken over from the other servers either. The Security tab lists the exceptions, where you can add and remove them.
- **One e-mail a day:** wrong passwords, blocked addresses, "many failed sign-ins", "port open to the internet" and direct-link attacks are no longer e-mailed one by one. They are collected and sent as **one e-mail a day** (from 9 in the morning, server time), with a line for each event. The e-mail switches on the Security tab still apply.

## Website content filter (block sites, including porn) — server and PCs
- **On the server:** Security → **Websites**. A switch turns it on, a tick blocks a **built-in adult-site list** (well-known pornographic sites), and you can add your own sites to block and sites to never block.
- **On the PCs:** Local PCs and devices → device rules → **Filter websites** (same adult tick and your own lists). In an organisation it is under **Device rules → Websites**, per tag or for every PC, and Solution Infotech can lock it (Policies & locks → Website filter). A new local-admin right, **Website filter**, controls who may change it.
- **How it works:** through the Windows hosts file — every blocked domain (and its sub-domains and www) is sent to 0.0.0.0. It works in every browser (Chrome, Edge, Firefox, any), with nothing installed and no browser setting, and no proxy. The built-in list and your own additions are combined; anything on the "never block" list is kept reachable.
- Switching it off, or uninstalling SI Remote, removes exactly what it added; the rest of the hosts file is untouched.
- The built-in list covers the best-known adult sites, not every one — add the rest under "Also block these sites".

## Browser history now comes from every PC
- A PC with user-end SI Remote now sends its Chrome and Edge history to the servers it is set up with, **whether or not device control is on** for it (before, only managed PCs did). Open it from a PC's row → **Browser history…**, or an organisation PC's details. The cloud service keeps 60 days.

## "Why can't I connect?" — connection diagnosis for the end user
- When a PC can't connect through SI Remote but plain Remote Desktop would, the person now has a **Why can't I connect?** button on the "Could not connect" screen (and **Check my connection** in the SI Remote window).
- It checks, in order: this PC has internet, the SI Remote background service is running, SI Remote's connection to the server is open on the PC, and then asks the cloud service what it knows about the server (is it online, is the Remote Desktop port open or closed, is this PC blocked).
- The person sees a plain verdict and whether the problem is **at the PC's end** (no internet, service not running — restart advised) or **at the server's end** (server down, port closed — "your administrator has been told").
- **The administrator is always told:** the problem is recorded on the PC (Local PCs and devices → Connection problems, and in an organisation PC's details as "Last connection problem"), and the server's admins (and the organisation's local admins who look after the PC) get **one e-mail per PC per hour** with the device, the organisation, the server and the likely cause (port closed, server down, PC blocked, no internet, service not running).
- It never sends the password.

## Not done
- 5 (local Windows PCs list) and 13: left out, as agreed.
- 16: a card redesign of every remaining long page.

## For the build
- More new files: `src/ClientSetup/Assist.cs` (remote help on the PC), `src/ClientSetup/CareWindow.cs` (the Care window), `worker/src/care.part.js` (care requests and remote help), `web/src/js/47-care.js`.
- New tables in the cloud service: `perm_log`, `care`, `assist`, `assist_input`. Remote help and the pictures with care requests use the file store (FILES), the same one program updates use.
- New files:
  - `src/Shared/BrowserHistory.cs`
  - `src/ServerSetup/Monitor/ProcessesApi.cs`, `src/ServerSetup/Monitor/HistoryApi.cs`
  - `src/ClientSetup/DeviceHistory.cs`
  - `web/src/js/42-programs.js`, `web/src/js/43-browser.js`
- The worker needs no new settings. Its tables and columns are added on first use:
  - Columns: `devices.alias`, `servers.is_local`, `servers.users_committed`, `orgs.local_committed`.
  - Table: `device_history`.
- Tests: worker 1311 passed; admin page 308 passed.
- More new files: `src/ClientSetup/ConnectionDiag.cs` (the diagnosis and its window; worker route `/api/device/diag`), `src/Shared/WebFilter.cs` and `src/Shared/webfilter-adult.txt` (the hosts-file writer and the built-in adult list, shared by server and PC), `src/ServerSetup/Monitor/WebBlock.cs` (the server's website filter).
