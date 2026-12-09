# HomeNet Pulse

A native SwiftUI app for **macOS and iOS** that keeps an eye on a home network built from Apple AirPort base stations and an AT&T fiber gateway (Arris BGW210/BGW320).

## Features

- **AirPort discovery**: finds base stations over Bonjour (`_airport._tcp`) and gets each one's IPv4 address from its admin port (5009). Shows the model, firmware, Wi-Fi network name, channels and MAC addresses, plus ICMP ping health.
- **Network verification**: tap *Trust This Network* to save your base stations' Ethernet MACs and the gateway's WAN MAC. After that, the app checks that it's on *your* network by matching those MACs.
- **Internet health**: pings a configurable list of targets (default `1.1.1.1` and `8.8.8.8`) and shows latency, loss and jitter.
- **Fiber gateway health**: checks the gateway's web UI response time and ping, and parses `cgi-bin/broadbandstatistics.ha` for line state, link speed, PON status, WAN IP, the ISP gateway, ISP DNS and error/drop counters.
- **Ping from the gateway**: uses `cgi-bin/diag.ha` to have the gateway itself ping the ISP gateway, the ISP DNS servers and your internet targets. That tells you whether a problem is on your Wi-Fi or upstream at the ISP.
- **Reboot**: restarts the gateway through `cgi-bin/restart.ha`, after asking you to confirm. The button is highlighted when the internet is unreachable.
- **Gateway device info**: model, firmware and uptime from `cgi-bin/sysinfo.ha`, and tracked connections from `cgi-bin/nattable.ha` (needs the access code).
- **Gateway delay trend**: every refresh pings the gateway and the main AirPort and charts the difference (what the gateway itself adds) for two weeks, with restarts marked. Flags delay that builds up after a restart, as BGW320s on firmware 6.40.4 do, and counts missed or slow pings.
- **Nightly gateway restart** (optional, Mac and Windows): restarts the gateway at a set time while the app is running. Skipped if the gateway restarted in the last 2 hours; each restart is saved in History.
- **AirPort status** (optional): with the base station password, reads each AirPort's uptime, its own problem list, connected Wi-Fi clients and weak signals, and its system log over the admin protocol (port 5009), plus the main AirPort's DHCP pool use. Read-only: the app never changes AirPort settings. History events keep the AirPorts' logs from the moment of the change, since an AirPort only holds about half an hour of it.
- **Extender backhaul**: confirmed from the AirPorts' own Wi-Fi client lists (a wirelessly extending AirPort is a Wi-Fi client of the one it extends, shown with its signal and speed). Without the password it's inferred from the radio channels.
- **Keychain**: the router URL, Device Access Code and AirPort password are stored in the Keychain (this device only).

## Windows

A port for Windows 10 and 11, with the same dashboard, details, history and gateway actions and a notification-area icon in place of the menu bar extra, is in [`windows/`](windows/README.md). Build it with `windows/build.ps1`. Every release includes it as `HomeNetPulse-X.Y.Z-windows.zip`.

### Installing on Windows

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install-windows.ps1          # latest release
powershell -ExecutionPolicy Bypass -File scripts\install-windows.ps1 1.0.7    # a specific version
powershell -ExecutionPolicy Bypass -File scripts\install-windows.ps1 -Uninstall
```

This downloads the Windows zip from the GitHub release, checks it against the release's SHA-256 list, quits any running release copy and installs `HomeNetPulse.exe` and `HomeNetPulseUpdater.exe` for the current user in `%LOCALAPPDATA%\Programs\HomeNet Pulse` (no administrator rights). It adds a Start menu shortcut and an entry in **Settings ▸ Apps** that uninstalls it, keeps *Launch at sign-in* pointing at the installed copy, and opens the app. After that the app updates itself (below); running the script again also updates it. Settings, history and the gateway access code are kept when updating or uninstalling. As on the Mac, only release builds are installed; Debug builds (`windows/build.ps1 -Configuration Debug`) are a separate app, **HomeNet Pulse (Debug)**.

## Building

Requires Xcode 16+ and [XcodeGen](https://github.com/yonaskolb/XcodeGen) if you change `project.yml`.

```bash
xcodegen generate
open HomeNetPulse.xcodeproj
```

Pick the **HomeNetPulse** scheme, choose *My Mac* or an iPhone, and run. Run the tests with:

```bash
xcodebuild -scheme HomeNetPulse -destination 'platform=macOS' test
```

## Installing on your Mac

```bash
./scripts/install-mac.sh          # latest release
./scripts/install-mac.sh 1.0.2    # a specific version
```

This downloads the notarized DMG from the GitHub release, checks that Gatekeeper accepts it, installs it as `/Applications/HomeNet Pulse.app` and launches it. The app runs from the menu bar. Only notarized releases go into `/Applications`.

## Testing local changes

Only one copy of the release app (`com.kristenadd.HomeNetPulse`) should exist on the Mac: the notarized one in `/Applications`. Two copies with the same ID at different paths, one notarized and one not, confuse macOS permissions. So the release scripts refuse to run outside GitHub Actions, and `install-ios.sh` deletes its device build after installing. Avoid **Product ▸ Archive** in Xcode for the Mac for the same reason.

On the Mac, Debug builds are a separate app, **HomeNet Pulse (Debug)** (`com.kristenadd.HomeNetPulse.debug`), with their own settings, Keychain item and permissions, so testing never touches the notarized release in `/Applications`. iPhone and iPad have just one app, `com.kristenadd.HomeNetPulse`, whether it comes from Firebase or from `install-ios.sh`.

```bash
./scripts/run-debug-mac.sh   # build and run from the build folder (never copied to /Applications)
./scripts/install-ios.sh     # install HomeNet Pulse on paired iPhones/iPads (add --launch to open it)
```

## Installing on iPhone and iPad

```bash
./scripts/install-ios.sh
```

Builds and installs HomeNet Pulse (the same app ID as the Firebase release, replacing it) on every paired iPhone and iPad that's available, or only on the device IDs you pass. Add `--launch` to also open it on each device. A device that isn't registered on the developer account yet (a new phone) is registered automatically, which also adds it to the next Firebase release.

## Releasing

Every push to `main` runs `.github/workflows/release.yml`. It:

1. works out the next version from the `vX.Y.Z` tags (`scripts/next-version.sh`): patch + 1, or `#minor` / `#major` in a commit message. Raise `MARKETING_VERSION` in `project.yml` to jump ahead. The build number is the Actions run number.
2. builds, tests and zips the Windows app on a Windows runner (`windows/build.ps1 -Test -Zip`), signs the zip with `WINDOWS_UPDATE_KEY` and checks the signature with the key built into the updater. If that fails, nothing is released.
3. on a macOS runner, registers Firebase testers' iPhones and iPads with Apple (fastlane `sync_devices`).
4. builds the ad-hoc iPhone/iPad `.ipa` (`scripts/release-ios.sh`) and the Developer ID–signed, notarized and stapled Mac DMG (`scripts/release-mac.sh`).
5. writes the signed Sparkle update feed for the Mac (`scripts/make-appcast.sh`), with the commit messages since the previous release as the release notes.
6. tags `vX.Y.Z`, publishes a GitHub release with the DMG, the `.ipa`, the Windows zip, a SHA-256 list and `appcast.xml`, and uploads the `.ipa` to Firebase App Distribution (project `homenet-pulse`).

Put `[skip release]` in a commit message to push without releasing. Changes to Markdown files and the local-only scripts don't trigger a release. You can also run it by hand from **Actions ▸ Release ▸ Run workflow** and pick the version part to bump and the Firebase groups to invite.

The signing secrets come from `~/Projects/SigningSecrets` (`./signing-secrets push kristenadd/HomeNetPulse`). To invite Firebase testers automatically on every release, add a tester group in the [Firebase console](https://console.firebase.google.com/project/homenet-pulse/appdistribution) and set the repository variable `FIREBASE_GROUPS` to its alias.

Settings shows the installed version and build at the bottom.

### Updates

- **Mac:** the app checks daily with [Sparkle](https://sparkle-project.org) and offers to install new releases. It reads `appcast.xml` from the newest release (`…/releases/latest/download/appcast.xml`), so publishing a release is all it takes. Settings has the automatic-check toggle and **Check for Updates…**, which is also in the app menu while the main window is open. The Debug app never updates itself.
- **Windows:** the app checks the latest GitHub release daily and offers **Install Update**. That starts `HomeNetPulseUpdater.exe` (installed beside the app), which downloads `HomeNetPulse-X.Y.Z-windows.zip` and its `.sig` from the release (GitHub only), checks the signature and the version in the new exe, closes the app, replaces `HomeNetPulse.exe` and opens it again. The app then installs the new updater from the zip and deletes it. Nothing changes unless the download verifies, and only newer versions install. Local builds (build number 0) and the Debug app don't update themselves.
  Updates downloaded this way don't carry the "downloaded from the internet" mark, so SmartScreen doesn't stop them. The exe isn't code-signed, so a zip downloaded in a browser may still get SmartScreen's warning the first time it runs.
  The zip is signed (RSA-3072, PKCS#1 v1.5, SHA-256) with the `WINDOWS_UPDATE_KEY` secret; the public half is in `windows/Shared/UpdatePackage.cs`. The private key is backed up in `~/Projects/Certificates/manual/HomeNetPulse/windows-update-key.pem`. Keep it: without it, installed copies can't verify new updates and have to be updated once with `install-windows.ps1`. To set the secret again: `gh secret set WINDOWS_UPDATE_KEY < windows-update-key.pem`.
- **iPhone and iPad:** Firebase App Distribution emails testers about each new release, and the App Tester app installs it.

Sparkle only installs an update whose feed and DMG are signed with the private key matching `SUPublicEDKey` in `project.yml`, and whose app is signed by the same Developer ID team. The private key is in the login keychain (Sparkle account `HomeNetPulse`, made by `generate_keys --account HomeNetPulse`) and in the `SPARKLE_PRIVATE_KEY` repository secret. Keep a backup: if it's lost, installed copies can't verify new updates and have to be updated by hand once. To set the secret again after a build has fetched Sparkle:

```bash
build/SourcePackages/artifacts/sparkle/Sparkle/bin/generate_keys --account HomeNetPulse -x /tmp/hnp-key && gh secret set SPARKLE_PRIVATE_KEY < /tmp/hnp-key; rm -P /tmp/hnp-key
```

## Notes

- Pings use an unprivileged ICMP datagram socket, so they need no root and no helper tool. On macOS the App Sandbox needs both `network.client` and `network.server` entitlements to receive ICMP replies.
- iOS asks for Local Network permission the first time the app runs. It needs this for Bonjour discovery and for reaching the gateway.
- Gateway login follows the web UI: `hashpassword = md5(accessCode + nonce)`, and the password field is sent as asterisks.
