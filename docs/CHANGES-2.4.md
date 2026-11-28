# SI Remote 2.4 – what changed (written and checked, NOT yet run on real machines)

* **Automatic updates**: Console → "Program versions" (super-admin): upload UserSetup / AdminSetup / ServerSetup, "Make current". PCs download in the background at check-in, verify the checksum and update silently when no remote screen is open. Servers download and install inside the update window (default 02:00–05:00, local time) when nobody is signed in (or after 3 days). Details shows "Update to X downloaded, will install …". Needs a Cloudflare R2 bucket `siremote-files` bound to the Worker as `FILES` (see README "Automatic updates"). Admin PCs are not auto-updated.
* **Sign-in window**: fixed size, centred (460×580); grows to the remote screen only after a successful sign-in. Hotkey line removed from the sign-in box.
* **Pairing code / client key**: Copy buttons.
* **Admin app for one server**: when making a pairing code choose "All servers" or one server; an admin program paired with a one-server code only ever sees that server (enforced by the Worker, not just the page).
* Worker 2.4.
* Solution Infotech logo on the console header, gate pages, sign-in panel, setup windows, workspace panel, file window and admin sign-in.
* 2.4.1: an address with an enrolled PC that completes a valid handshake counts as known-good; enrolled PCs are never refused by an address block; blocked addresses are released on the next monitor pass.
* 2.4.2: **One session per person** (Security tab, super-admin): on by default; a sign-in from a second PC takes over (the older session is signed out, Activity says which PC) or, with take-over off, is refused at the pre-check ("This account is already signed in from OFFICE-1…"). Writes the Windows policy fSingleSessionPerUser=1 (remembered and put back on switch-off / removal). Administrators are exempt. **Check from outside** on Details → How PCs connect (Direct): the service opens a plain connection to the server's port and says Reachable / Not reachable with what to do; the listener no longer counts such a probe as a failed handshake.
* Link column (Direct / Hosted) in the server list and the Console table; "Hosted link: N servers · N PCs" summary.
