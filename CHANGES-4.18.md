# SI Remote 4.18 (22 Dec 2026): no more "Possible ransomware" when a person moves or renames a folder (HPSERVER-2)

On 21 Dec at 19:00, HPSERVER-2 e-mailed "Possible ransomware". 39 decoy files under `F:\MONOJIT old\FABRICATORS DETAILS 04.12.26\...` (APRIL-26, AUGUST-19, AUGUST-22, …) were "deleted or renamed" at the same moment.
4.18 contains everything in 4.17. Nothing was deployed, uploaded, pushed or installed.

## Cause
- **Certain (from the code):**
  - Up to 4.17, the shield placed decoys in up to 40 folders, three levels deep, inside each watched top folder. With many top folders that adds up to thousands of decoys; the numbering on HPSERVER-2 is past 2,500.
  - So decoys sat inside people's working folders. A decoy that was gone counted as damage whatever the reason.
- **Suspected (the check below will tell):** someone renamed, moved or deleted "FABRICATORS DETAILS 04.12.26", or a folder around it. The 39 decoys went with it, which is ordinary work.

## Changes
1. **Far fewer decoys, never inside working folders.**
   - One decoy in the folder of each watched tree, never deeper.
   - Three in a hidden folder `!SIRemote-do-not-touch` in the root of each drive that is watched. Its name sorts first, so a program going through the drive meets it early.
   - At most 150 decoys in all.
   - After the update, the decoys deeper down are removed at start. These count as SI Remote's own deletions, so no alarm.
2. **A decoy that is gone is judged by how it went:**
   - **Its folder is gone** (renamed, moved or deleted): not an alarm. A note goes into the shield's Activity list and monitor.log, and a new decoy is placed.
   - **Deleted alone**, with its folder still there and the only one this time (for example someone with hidden files shown): a note, not an alarm.
   - **Alarm, as before**, for:
     - a decoy changed in place (encrypted);
     - a decoy renamed to a new ending in its own folder (report.docx → report.docx.locked);
     - two or more decoys deleted at once while their folders stay;
     - any change in a `!SIRemote-do-not-touch` folder.
   - The mass-change trigger is unchanged: 150 files in 10 seconds with ransomware-style renames, or ransom notes in 5 or more folders.
3. **Why this does not weaken detection:** ransomware encrypts files where they are, or writes an encrypted copy and deletes the original, across many folders within seconds. Each of those still raises the alarm: the decoy changed in place, renamed to a new ending, several decoys deleted at once, the drive's decoy folder touched, or the mass-change trigger. Only a whole folder leaving, or one hidden file deleted by hand, is no longer an alarm.
4. **Alarm e-mail:** it says what was seen and what to check ("open the folders named and look for files with strange endings or ransom notes").

## Check on HPSERVER-2 (read-only)
`out\check-decoy-alarm-hpserver2.ps1`. It shows:
- whether the folder and its parents exist, with their times;
- folders under "MONOJIT old" changed on 21 Dec;
- the missing decoys if they now sit elsewhere on F:;
- the shield's log lines from 18:55 to 19:05;
- how many decoys there are now.

## Tested / not tested
- Compiled (dotnet publish, rc=0).
- Not tested on a server: the new placement, the removal of surplus decoys at start, and the classification.

## Files
- out\ServerSetup-4.18.exe (22 Dec 11:53). It replaces 4.17 for the roll-out.
- worker/worker.js 4.17 and web/portal.html are unchanged since 4.17. Deploy that worker.js; no 4.18 worker is needed.
- Changed: RansomGuard.cs.

## The version shown in the PC and admin programs (owner, 22 Dec 2026)
- **UserSetup, sign-in window:** "SI Remote 4.18" in small grey text under "Change server · Ask for help", and in the blue header ("SI REMOTE 4.18").
  - The number comes from the program itself (`AppInfo.Version`, set by the build), so it cannot go stale.
  - The setup window already showed it in its title bar ("SI Remote 4.18").
- **AdminSetup / LocalAdminSetup:** the title bar now reads "SI Remote · Admin 4.18" or "SI Remote · Local Admin 4.18". The sign-in card already showed "Version …".
- **Explorer → Properties → Details:** File version 4.18.0.0, Product version 4.18, for all three programs.
- **Built as 4.18 with dotnet publish:**
  - out\UserSetup-4.18.exe (12:21)
  - out\AdminSetup-4.18.exe (12:22)
  - out\LocalAdminSetup-4.18.exe (12:22)
- **Updates:** a PC on 4.11 is offered 4.18 once UserSetup-4.18.exe is uploaded and made current under Console → Program versions → "Upload a new version". Versions are compared number by number, so 4.18 is newer than 4.11. The PC installs it by itself at a check-in when nobody is connected.
- **Compatibility:** the PC program's protocol did not change, so the 4.18 PC program works with Worker 4.17 and with servers on 4.11–4.18.
- **Not tested:** the programs were not run on a PC. Only the file versions were read back.
