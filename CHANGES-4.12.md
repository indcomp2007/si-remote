# SI Remote 4.12 (12 Dec 2026) — server program only

After 4.11, ANAND-CARBO e-mailed: "1 address was blocked earlier and still tries (154.192.202.217) — the firewall is not stopping it; Windows Firewall is on".
4.12 checks the firewall itself before saying so, and says how the attempts arrive. Nothing was deployed, uploaded, pushed or installed.

- Read-back: for each address "blocked earlier and still trying", the flood e-mail now reads the firewall policy in effect (Windows Firewall API,
  HNetCfg.FwPolicy2) and says whether the address really is in an enabled inbound block rule of SI Remote. If it is missing, the e-mail says so and
  the rule is written again at once. (Firewall.Verify, Firewall.ForceRewriteBlocked)
- Detects what makes local rules useless although the firewall is "on": Group Policy "Apply local firewall rules: No" (LocalPolicyModifyState 1),
  and Windows Firewall off for an active profile (domain/private/public). Named in the e-mail.
- Names how the failures arrive: logon type (3 network / 10 Remote Desktop / 8 web), process and workstation of the last failure from that
  address (from event 4625). Traced addresses (Remote Desktop logs) are marked "probably".
- When the rule is in place and in effect, the e-mail says the attempts reach Windows another way (file sharing / web or mail service on the
  server, an RD Gateway or web server signing in for the attacker, or another firewall product).
- Worker, web console and the PC/admin programs: unchanged (stay 4.10 / 4.11). version-base.txt = 4.12.

File: out\ServerSetup-4.12.exe
