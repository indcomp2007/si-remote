# SI Remote 4.14 (13 Dec 2026): attackers abroad treated as Indian on TSTALLY

TSTALLY's flood e-mail (13 Dec, 18:21 IST) said 7 Korean addresses were "below the limit so far (5 wrong tries in India)".
It also said 84 failures were traced to those addresses, about 12 each, but none of them was blocked.
Nothing was deployed, uploaded, pushed or installed.

## What the code shows
- **Where "abroad" comes from.** "Outside India" is decided only from India's address list, `C:\ProgramData\SIRemote\monitor\harden\country\in.txt`.
  - The list was downloaded only from ipdeny.com, at most once an hour.
  - While the list is missing, every address counts as "country unknown" and gets India's rules: 5 tries, and no "SI Remote - outside India" firewall rule.
  - The old "Country filter" card (direct link only) shares the same file but does not switch India-only on or off. So the card being Off on TSTALLY is not the cause.
- **Traced failures already count fully.** Failures traced from event 140 or 131 go through the same counting as ones that carry an address. An address abroad is blocked at its first traced failure, once India's list is there.
  - So 12 traced tries per address should have blocked them under either rule.
  - Since they weren't blocked, one of these held on TSTALLY: the wrong-password guard is switched off there; the firewall refused the blocks; or the list is missing and blocking was also refused.
- **The e-mail misled.** Its wording "below the limit (5 wrong tries in India)" was computed without looking at any of those causes, so it said the same thing whatever the reason was. Fixed below.
- **The footer "SI Remote 4.10" was a label bug.** It shows the Worker's `WORKER_VERSION`, which was never raised from 4.10 in the source. The 4.13 Worker was deployed with that old label. Now 4.14.

## Fixes
1. **India's list:**
   - fetched every 10 minutes while it is missing (was once an hour);
   - when ipdeny.com cannot be reached, a copy is taken from the SI Remote service (new public route `GET /api/country/in`, cached a day at the edge).
2. **The flood e-mail now gives the real reason for each address not blocked yet:**
   - "N wrong tries recorded";
   - in India / outside India / country unknown;
   - the firewall REFUSED the block (with its reason and the retry time), or "block outside India at the first try" is OFF, or "blocked at 5";
   - "the wrong-password guard is switched OFF".
   - Warnings for: India's list missing, the "SI Remote - outside India" rule missing or disabled (read back from the firewall), or "Only India" switched off.
3. **The flood e-mail now breaks down failures without an address,** by logon type, package (NTLM/Kerberos), process and workstation. This shows whether they come from Remote Desktop, file sharing, or something else (an RD Gateway, IIS, a scanner).
4. **The Security tab shows the India-only status:**
   - one line, "Only India may connect: ON · list of N ranges, updated … · firewall rule in place";
   - a red card when the list is missing, the rule is missing, or Only India is off.
5. A refused firewall block keeps its reason (`LastBlockError`) for the e-mail.

## Not done
- **No India list shipped inside ServerSetup.** The fallback through the SI Remote service covers servers that cannot reach ipdeny.com. Shipping a list would also need it to be kept current.
- **SMB and NTLM operational logs are not read.** Event 551 and 8001–8003 must be switched on per server first. The new breakdown shows whether that is worth doing.

## Files
- out\ServerSetup-4.14.exe (13 Dec 23:07)
- worker/worker.js 4.14 and web/portal.html (23:07)
- Changed: CountryList.cs, BruteGuard.cs, FloodTrace.cs, Firewall.cs, SecurityManager.cs, MonitorService.cs; worker main.part.js and admin.part.js (version); web 80-security.js.
