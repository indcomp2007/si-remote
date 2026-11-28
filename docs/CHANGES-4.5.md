# SI Remote 4.5 (22 Nov 2026)

Not compiled here (no .NET or Flutter in the workspace): run `BUILD-4.4.cmd` / build.cmd (version base is now 4.5) and `flutter analyze` in `mobile`, and paste back any errors.

## 1. Users & access: the list of people
- Fixed-height box (follows the window) with its own scroll bar; search by name or Windows account; filter chips All / Signed in / Workspace / Full desktop with counts; "4 of 46 people"; Add person stays pinned. (web/src/js/70-users.js, styles.css)

## 2. Programs list with limits (Default access settings -> Programs)
- Lists every program found on the server (Start-menu catalogue, by program file) plus limits added by hand. Per program: copies per person (No limit, 1-5, 8, 10, 20) and what to do when over (close the new copy / warn). Search, "Limited only", "Add a program by file name".
- Tab "On users' PCs": programs the PCs reported in their inventory, with how many PCs have each (list only; limits are enforced on the server).
- Every program starts at No limit; the built-in Tally limit of 1 is gone for new servers (Rules.cs). Servers that already saved limits keep them. Up to 200 limits (was 20). The whole-server count is kept in stored data but no longer shown.

## 3. Backup names for the server's address
- Cloud service: `servers.direct_backup` (JSON, up to 3 names); `POST /server/<sub>/link { backup: [...] }` (main administrator); `link.backup` reaches PCs at check-in. Worker 4.5 (`worker-4.5.js`).
- Server page, How PCs connect: "Backup names" box.
- PC (UserSetup): main address 3 s, then each backup name looked up afresh and every IP tried; the name that worked is tried first for 5 minutes, then the main address again. The pinned certificate is checked on every address.

## 4. Android app 4.5.0
- New Home tab for super-admins (counts, approvals banner, eight tiles). Organisations, Care requests, Periods, Permissions and Program versions open the admin window page inside the app. Version 4.5.0+1. Push alerts not included.
