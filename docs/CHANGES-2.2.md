# SI Remote 2.2 – what changed (written, NOT yet run on real machines)

## Two PC programs
* **UserSetup.exe** (end user): installs the connector, hotkey and USB helper; adds/removes servers; creates desktop shortcuts: "SI Remote" (sign-in with server drop-down) and "SI Remote - <server>" per server. Replaces the old ClientSetup start screen.
* **AdminSetup.exe** (administrator): per-user install (no Windows administrator permission), desktop shortcut "SI Remote Admin", Start menu entry, Apps & features entry. In the admin window the button "Desktop shortcut for this server" makes "SI Remote Admin - <server>" which opens that server's console directly.
* Professional icons (tools/make-icons.py): User = blue with monitor and green dot; Admin = navy with monitor and gold shield.
* `build.cmd` publishes both: out\UserSetup.exe, out\AdminSetup.exe (ClientSetup.exe is no longer made).

## Several servers on one PC
Each PC can hold several servers (own loopback port each; the old single server becomes the first entry, same port). The sign-in screen shows a Server drop-down when there is more than one. USB setting: the strictest answer of all servers wins. Add/remove a server without restarting the service.

## Hotkey chosen by the administrator
Per PC in the console (PCs tab: Hotkey column, "Hotkey…", "Set hotkey for all PCs"); default Ctrl+Alt+Q; Ctrl or Alt required; common editing keys refused. The PC fetches it at its check-in; the hotkey helper re-registers within 30 s. The PC setup shows it read-only.

## PC ID hidden
PC setup shows "••••-••••" with Show (15 s). Console PCs tab, Dashboard and Allowed-PCs picker show "ID ••••" with Show per row and a "Show IDs" switch.

## Login screen and window
New sign-in screen (brand band, server drop-down, remember sign-in, clear errors). Maximise/restore: no black margins or jumps (temporary scaling while resizing, resolution sent once the size settles, no control rebuild, F11 changes style in place).

## Folder disk quota
Per read-and-write folder (MB/GB) in the person editor. The monitor measures every 60 s; alert at 90% and at full; at 100% writes are refused for that person (read and delete stay allowed) until usage is below 95%. Usage bars in the editor; Dashboard shows "N folders full". Administrators are never limited. Needs server 2.2.

## Folder window left pane
Per-person Explorer setting hides the left navigation pane (Sizer value, re-applied before each folder opens); folders open rooted. Verified only from web sources, not on Windows.

## Limits / unverified
Quota ACL also blocks editing existing files when full; explicit allow ACEs on subfolders outrank it. Left-pane hiding may not work on every Windows version. Smooth resize relies on SmartSizing toggling while connected. Multi-server registry layout (HKLM\SOFTWARE\SIRemote\Servers\<id>) is new. Requires Worker 2.2 and servers updated to 2.2 for hotkey/quota.
