# SI Remote 2.5 – what changed (written and checked, NOT yet run on real machines)

* **Server dashboard inside SI Remote Server only.** "Open dashboard" opens the dashboard in the program's own window; a browser gets "Use SI Remote Server". The local window has the admin app's server-level abilities: people/folders/hours/PCs/quotas, Windows users, security cards (ransomware, program block, country, blocked addresses, wrong passwords, one session), smooth display, backups, network page. Cloud-only pages (PCs list, client key, admins, branding, program versions, link mode) stay in the admin app/console.
* **Admin pairing screen redesigned**: card with the logo, eight code boxes (XXXX-XXXX), Pair button (Enter works too), paste fills the code, clear error text.
* **Client name per server**, **service start date** and **billing cycle** (1/2/3/4/6/9/12 months): set when approving a server or in Details → "Edit account…"; shown in the server list, console table ("Client", "Renews"), and a new Console → **Billing** page with CSV export. E-mail to super-admins 7 days before renewal and once when overdue.
* Also in this line (from 2.4.x): one session per person, "Check from outside" on the link card, Link column + hosted-link summary, known-good addresses via the link, permanent blocks for scanners.
* Worker 2.5.

## Unverified on Windows
WebView2 header injection for the server dashboard (user-agent mark is the second path), the redesigned pairing card layout, fSingleSessionPerUser policy effects, the link probe from Cloudflare's edge.
