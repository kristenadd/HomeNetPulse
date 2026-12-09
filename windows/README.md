# HomeNet Pulse for Windows

A port of the Mac app to Windows 10 and 11: the same dashboard (internet → fiber gateway → main AirPort → other base stations), the same detail pages, history, copyable reports and gateway actions, with a notification-area icon in place of the Mac menu bar extra.

It's WPF on .NET Framework 4.8, which ships with Windows, so the app is a single `HomeNetPulse.exe` that runs without installing anything. The code is in `HomeNetPulse.Windows/`:

| Mac (Swift) | Windows (C#) |
| --- | --- |
| `Models/*.swift` | `Models/*.cs` (same logic, same names) |
| `Services/*.swift` | `Services/*.cs` |
| `Views/*.swift` (SwiftUI) | `UI/*.cs` (WPF views built in code) |
| `HomeNetPulseTests` | `../HomeNetPulse.Windows.Tests/Tests.cs` |

## Building

Needs Visual Studio 2022 or later (any edition) or the Visual Studio Build Tools, with the .NET desktop workload. `build.ps1` calls the C# compiler directly: no NuGet packages, no XAML compilation.

```powershell
./build.ps1                        # bin/Release/HomeNetPulse.exe
./build.ps1 -Test                  # build, then run the tests ported from the Mac app
./build.ps1 -Configuration Debug   # "HomeNet Pulse (Debug)", with its own settings and credential
./build.ps1 -Version 1.2.0 -Build 57 -Zip   # stamped build plus bin/HomeNetPulse-1.2.0-windows.zip
```

The manufacturer table (`../HomeNetPulse/Resources/manuf.tsv`) and the app icon are embedded in the exe.

## Installing

`../scripts/install-windows.ps1` installs or updates the latest release (or the version you pass) in `%LOCALAPPDATA%\Programs\HomeNet Pulse`, with a Start menu shortcut and a Settings ▸ Apps entry; `-Uninstall` removes it. See the main README.

## How the Mac features map to Windows

| Feature | Mac | Windows |
| --- | --- | --- |
| AirPort discovery | Bonjour (`NWBrowser`) | Multicast DNS-SD queries sent from an ordinary port, so AirPorts answer with legacy unicast replies. Works next to Windows' own mDNS service. |
| Ping | ICMP datagram socket | Windows ICMP API (`System.Net.NetworkInformation.Ping`); no administrator rights |
| LAN device names | Unicast mDNS, Bonjour, reverse DNS | Same, plus Windows' NetBIOS / LLMNR names through reverse lookup |
| ARP table (MAC addresses) | `arp -an` via launchd | `GetIpNetTable`, readable by any process |
| Wi-Fi connection | CoreWLAN | Native Wifi API (`wlanapi.dll`): SSID, BSSID, channel, band, RSSI, link rate. Noise isn't available on Windows. |
| Exact base station match | Location permission reveals the BSSID | Windows 11 24H2 and later only reveal the SSID and BSSID while Location access is on for desktop apps. Settings explains this and links to the Location page. |
| Gateway URL, access code and AirPort password | Keychain (this device only) | Windows Credential Manager, persisted to this PC only |
| AirPort status (uptime, DHCP pool, problems, Wi-Fi clients, log) and confirmed extender backhaul | Admin protocol on port 5009 (`NWConnection`) | Same protocol over `TcpClient`; read-only |
| Settings and history | UserDefaults, Application Support | `%APPDATA%\HomeNetPulse\settings.json`, `%LOCALAPPDATA%\HomeNetPulse\event-history.json` (same JSON format as the Mac) |
| Menu bar extra | Template icon + latency, popover | Notification-area icon (monochrome when healthy, orange / red otherwise, or the latency in ms), popup with the same chain, right-click menu |
| Launch at login | `SMAppService` | `HKCU\…\Run` entry; started at sign-in it opens in the notification area (`--background`) |
| Manage AirPort | AirPort Utility | AirPort Utility 5.6 for Windows if it's installed (`AirPort\APUtil.exe`), else Apple's download page |
| Updates | Sparkle | Checks the latest GitHub release for an asset whose name mentions Windows (e.g. `HomeNetPulse-1.2.0-windows.zip`) and offers to download it; `scripts/install-windows.ps1` installs it. The release workflow builds and attaches that zip to every release. |
| Dark mode | System appearance | Follows Windows' app mode, including the title bar |

Like the Mac app, closing the window keeps monitoring while the notification-area icon is on, and only one copy runs at a time: launching it again brings the window forward.

## Screenshots and UI review

`HomeNetPulse.exe --snapshot <folder> [--wait 30] [--theme light|dark]` checks the network for a while, then saves PNGs of the dashboard, every details page, the tray popup and Settings, plus the text report, and quits.
