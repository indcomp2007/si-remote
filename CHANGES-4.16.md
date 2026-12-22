# SI Remote 4.16 (14 Dec 2026): false ransomware alarm on TSTALLY (IDrive)

At 00:03 the ransomware shield raised "a protected decoy file was changed or deleted". The read-only check on TSTALLY showed:
- the two decoys missing were `C:\ProgramData\IDrive\LOGTEMP\DUMP_FILES\~$sirdoc-0117.docx` and `C:\ProgramData\IDrive\LOGTEMP\~sirnote-0077.pdf`;
- no other decoy was missing or changed;
- Defender had no detections.

The IDrive backup emptied its own temporary folder at midnight. This was a false alarm caused by where SI Remote placed its decoys.
Nothing was deployed, uploaded, pushed or installed.

## Why decoys were there
- When no folders are chosen, the shield watches the top folders of every fixed drive. On purpose, that includes each program's folder under ProgramData, because databases such as Tally or SQL may keep data there.
- Decoys were placed in every watched folder tree, so they also landed in program-owned folders like `ProgramData\IDrive\LOGTEMP`. Those programs empty such folders themselves.

## Changes
1. **No decoys in program-owned or throwaway folders.** Decoys are never placed:
   - under ProgramData;
   - in any folder whose path has a part named temp, tmp, cache, log, logs, logtemp, dump, dump_files or crashdumps, or that starts or ends with "temp"/"tmp" or ends with "cache"/"logs".

   Program Files, Windows, AppData, $Recycle.Bin, System Volume Information, and hidden or system subfolders were already excluded.

   Those folders are still watched for a mass of changed files.
2. **After the update:** decoys already in such folders are removed quietly at start. They are marked as SI Remote's own deletions, so no alarm. Decoys are placed in the other folders as before, so the total count will be lower than 251.
3. **Backup and antivirus programs are never stopped for a decoy change.** Examples: IDrive, Veeam, Acronis, Macrium, Cobian, Backblaze, Carbonite, Duplicati, Windows Backup, OneDrive, Dropbox, Kaspersky, ESET, Bitdefender, Avast/AVG, Malwarebytes, McAfee, Norton, Sophos, Quick Heal, K7, SentinelOne, CrowdStrike, Trend Micro, Disk Cleanup.
   - For the decoy trigger they are left out of the "who did it" list, so they are never stopped, signed out or blocked.
   - The mass-encryption trigger is unchanged.
4. **The alarm and monitor.log now name the decoy and what happened,** for example "C:\…\~$sirdoc-0117.docx deleted or renamed" or "… changed (4310 → 0 bytes, written 14 Dec 00:03:12)", up to 3 files.

## What the old code would have done had it named IDrive
- If the IDrive backup runs as a Windows service (session 0, the usual case), nothing: the shield never touches services, administrators or Windows.
- If a non-administrator's own IDrive program had been named, "stop" mode would have ended that program, signed the person out, and blocked their address for 24 hours.
- Change 3 removes that risk for the decoy trigger.

## Tested / not tested
- Compiled (dotnet publish, rc=0).
- Not tested on a server: the placement rules and the quiet removal at start. After the update, TSTALLY's log should show "watching 24 folders, N decoy files" with N below 251, and no alarm.

## Files
- out\ServerSetup-4.16.exe (14 Dec 00:56)
- RansomGuard.cs only. The Worker and web page are unchanged: no Worker redeploy is needed, and the console footer stays 4.15.
