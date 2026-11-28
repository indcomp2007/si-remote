# SI Remote Admin (phone app)

Manage SI Remote from a phone, as a super-admin or as a company admin.

| You are | What the app shows |
|---|---|
| **Admin** (one company) | Your servers; for each: status and usage, who is signed in now, the full dashboard, the server's network, the PCs set up for it (allow, block, remove, USB drives), the people who sign in and what each may use, security, the client key (copy, email, replace), the admins and the activity. |
| **Super-admin** (Solution Infotech) | Everything above for **all** servers, plus: new servers waiting for approval (approve with the code on the server's screen, or reject), unfinished setups, the full activity log, adding and removing admins, renaming and removing servers. |

There is no password and no vendor sign-in page. A phone signs in **once with a pairing code**, then holds its own
sign-in key (kept in the phone's secure storage). Any admin can remove a phone from the device list at any time, and a
phone that is not used for 90 days is signed out automatically.

## What is new in 4.5

* **Super-admin Home** (first tab for super-admins): servers, online and offline counts, an approvals banner and tiles for
  Organisations, Servers, Approvals, Care requests, Periods, Permissions, Program versions and Devices. Approvals, Servers and
  Devices are native screens; the others open the same admin window page as on Windows, already signed in.
* Inside a server, **Full dashboard** and **Users & access → Default access settings** show the new Programs list (copies per
  person, default no limit), the users list with search and filter chips, and the backup names of the server's address.
* Needs SI Remote 4.5 on the cloud service (paste `worker-4.5.js`) for the backup names; the phone app itself only reads them.
* Not in this build: push alerts (they need a separate Google service).

## What was new in 1.6

* Each server has the tabs **Overview, Network, PCs, Users, Security, Key, Admins, Activity**.
* **Overview**: who is using the server now, with Send message, Disconnect and Sign out. **Full dashboard** opens the
  same admin window page as on Windows (load chart, sign-in history, time per person, settings for everyone).
* **Network**: the devices on the server's own network, which of them have SI Remote, new and offline devices,
  Scan now, Mark as known, Remove from list.
* **PCs**: select one or more PCs; USB drives (Allow / Read only / Block), Allow, Block, Remove. "Waiting for the PC"
  until the PC has applied a USB change (within about 5 minutes; faster once the PCs tab has been open for a while).
* **Users**: what each person sees (full desktop or SI Remote workspace, its look, apps, open at sign-in, folders
  shown as drives), working hours, allowed PCs, copy and paste; Add a person.
* **Security**: close Remote Desktop to the internet with a test first and a 5-minute confirmation, allow some
  addresses, emergency access, repeat offenders, people signed in without SI Remote, e-mail switches.
* The app never shows or copies a web address of the service or of a server.
* The new tabs need SI Remote 1.6 on the server; an older server shows "This server needs the SI Remote 1.6 update".

## One-time setup on your Windows PC

You need [Flutter](https://docs.flutter.dev/get-started/install/windows/mobile) (with Android Studio, which brings the
Android SDK). Check it with `flutter doctor`.

```powershell
cd mobile
powershell -ExecutionPolicy Bypass -File .\setup-android.ps1
flutter analyze
flutter test
```

`setup-android.ps1` creates the `android\` folder, allows internet access, names the app **SI Remote Admin**, sets the
minimum Android version to 6.0 and downloads the packages. It never changes anything in `lib\`.
If you prefer to do it by hand: run
`flutter create --org in.solutioninfotech --project-name si_remote_admin --platforms android .`, add
`<uses-permission android:name="android.permission.INTERNET"/>` to `android\app\src\main\AndroidManifest.xml` (inside
`<manifest>`, before `<application>`) and make sure `minSdk` in `android\app\build.gradle(.kts)` is at least `23`.

`flutter analyze` should end with **No issues found**. If it does not, send me the text and I will fix it.

## Try it, then build the app file

```powershell
flutter run                      # phone connected by USB (USB debugging on), or an emulator
flutter build apk --release      # the file for phones: build\app\outputs\flutter-apk\app-release.apk
```

Copy `app-release.apk` to a phone (cable, cloud drive, chat) and open it; Android asks once to allow installing from
that source. The file is signed with Flutter's debug key, which is fine for sideloading to your own and your customers'
admins. For the Play Store you need your own signing key (see the Flutter guide "Build and release an Android app").

**iPhone:** the same code works, but building for iPhone needs a Mac with Xcode. On the Mac run
`flutter create --org in.solutioninfotech --project-name si_remote_admin --platforms ios .` and build as usual.

## Signing in on a phone

1. On a Windows PC, open SI Remote, choose **Admin** and open **Devices** (or open **Devices** in the app on another
   phone).
2. Press **Make a pairing code**. The code looks like `ABCD-EFGH` and works once, for 15 minutes.
   A super-admin can also make a code for another admin's email address.
3. Type the code in the app. Done. The admin gets an email saying a device was paired, so a stolen code is noticed.

To sign out: **Devices > Sign out of this phone** (or "Sign out" inside the admin window page). To remove a lost phone:
**Devices**, press the bin next to it (from any other phone, or from the Windows Admin option).

## What to know

* **The full dashboard** opens inside the app, already signed in, through the SI Remote service; it has no address bar.
  Downloading CSV files from it is not possible inside the app; use a PC for that.
* **Asking servers for news costs the service**, so only the tab on screen refreshes: Overview every 15 seconds,
  Network every 20 seconds, Security every 20 seconds (every 4 seconds while a closing waits to be confirmed or a
  Security sheet is open), the other tabs when they open, when you pull down or press Refresh, and after your own
  changes. Nothing refreshes while the app is in the background or another page covers the server. A server that does
  not answer is not asked again until you ask. While a server is open it is woken every 60 seconds so that its usage
  monitor answers quickly. Only while the **PCs** tab is open are that server's PCs also asked to check in every 15
  seconds (so a USB change reaches them quickly); on every other tab they keep to their normal 5-minute check-in,
  because a fast check-in from many PCs would use up the service's daily request allowance.
* **No push messages.** The number on the **Requests** tab is refreshed when the app opens and whenever you come back
  to it; the server list refreshes every minute while it is on screen.
* The app only ever talks to the SI Remote service and refuses plain `http`. The service address is built in; the
  sign-in screen's **Advanced** field (empty by default) can point one phone elsewhere if Solution Infotech asks.
* The server list and everything else is read live from the service; nothing is stored on the phone except the sign-in key.

## For the developer

```
lib/main.dart             app shell: splash, sign-in screen or the app, depending on the session
lib/session.dart          sign-in state, secure storage, role refresh, sign-out
lib/api.dart              every call to the service (Authorization: Bearer <device key>); dashGet/dashPost reach a
                          server's monitor through the service (409 -> NeedsUpdateException, 502/504 -> "did not answer")
lib/models.dart           the data shapes, tolerant of missing fields; rules keep fields the app does not edit
lib/poller.dart           the timer each tab uses while it is visible, and the page observer
lib/screens/              pair, home (bottom bar), servers, server (tabs: server_tabs, live_card, network_tab,
                          users_tab, security_tab), person (person_screen, hours_screen, clip_screen, folder_picker,
                          program_picker), approvals, activity, devices, web (admin window page)
test/widget_test.dart     quick checks of the helpers and the data parsing
```

Packages: `http`, `flutter_secure_storage` (needs Android 6+), `webview_flutter`. No new package in 1.6.
The service address is `kDefaultBase` in `lib/config.dart`.
