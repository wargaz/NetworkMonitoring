# Network Monitoring

A Windows 11 app that shows every device on your home network and keeps an eye on them.

## What it does

- **Finds devices on your network.** Every address gets a ping and an ARP request at the same time. Devices that ignore ping, like most phones and many Windows PCs, are found too. A /24 network takes about 5 seconds to scan. On networks larger than /22, only the /24 around this computer is scanned, plus the router.
- **Names devices.** Names come from these sources, in this order:
  - a name you gave the device yourself
  - what the device announces about itself on the network (mDNS/Bonjour)
  - its UPnP description, which often includes the model (for example "Synology DS224+")
  - its Windows computer name (NetBIOS)
  - what the router knows about it (reverse DNS)
  - the manufacturer, worked out from the MAC address

  The app guesses what kind of device it is (router, computer, phone, TV, printer, smart home, server) and shows a matching icon.
- **Live latency.** Every device that answers ping is pinged every 2 seconds, or every 5 while the app is only in the tray. Each device gets a small graph of its latest replies, plus average, min and max. Packet loss counts from when the app started watching.
- **Remembers devices.** Devices you have seen before are saved, including your own names for them. When a device you haven't seen before joins, a notice shows it. Devices that left still appear greyed out, with when they were last seen.
- **Internet status.** Every 5 seconds the app checks the router, two internet servers and your DNS server. If something breaks, it tells you where: the router, the internet connection, or only DNS. Outages are logged for 30 days.
- **Uptime history.** For each device, a timeline of the last 24 hours and 7 days shows when it was online, with an uptime percentage. Time when the app wasn't watching is shown grey, so it isn't counted as offline.
- **Wi-Fi details.** Network name, signal strength in % and dBm, band, channel, Wi-Fi generation and link speed.
- **Trace route.** Shows every router between you and a device or the internet, with response times.
- **Tray and notifications.** Closing the window keeps the app running in the system tray. It can notify you when a new device joins, when a device you watch goes offline or comes back, when there is a security warning, and when the internet goes down or comes back. It can start with Windows (off by default; turn it on in the settings menu).
- **Security warnings.** The app warns you if:
  - the router's MAC address changes, which can mean a new router or someone pretending to be it
  - another address answers with the router's MAC address, a common sign of ARP spoofing
  - a port scan finds a risky open port, such as Telnet, FTP, Remote Desktop, VNC, MQTT or a database

  Duplicate IP addresses are not detected. Windows normally catches those itself, and a scan can't tell a real conflict from a device that just changed address.
- **Port scan.** Checks 34 common ports, such as web interfaces, SSH, Remote Desktop, file sharing, printers, Chromecast and Plex. Web interfaces get an "Open" button.
- **Wake-on-LAN.** Sends a magic packet to wake up a sleeping computer.
- **Export.** Saves the device list as a CSV file.
- **Rescans.** The network is scanned again every 3 minutes. Changes are picked up if you switch Wi-Fi or plug in a cable.
- **Follows Windows.** Dark or light theme follows your Windows setting, using the Windows 11 look.

Keyboard: `F5` scans again, `Ctrl+F` jumps to search, `Enter` in the name box saves the name.

## Run it

Requires Windows 10 or 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet run -c Release
```

To build a single exe that runs without .NET installed:

```powershell
dotnet publish NetworkMonitoring.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish
```

## Where data is kept

Everything is stored in `%APPDATA%\NetworkMonitoring`:

| File | Contents |
| --- | --- |
| `devices.json` | Known devices, your names and icons for them, and which ones you watch |
| `settings.json` | Settings, the router MAC address for each network, and which networks have been scanned |
| `history.json` | When each device was online, kept for 8 days |
| `outages.json` | Internet outages, kept for 30 days |
| `error.log` | Details if something goes wrong. At 1 MB it is renamed to `error.old.log` |

Start with Windows adds a value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. Turning it off removes it.

## How it is built

| Folder | Contents |
| --- | --- |
| `Services/` | Network detection, the scanner (ping and ARP), name lookups (mDNS, UPnP, NetBIOS and DNS), Wi-Fi, trace route, the manufacturer list, port scan, Wake-on-LAN, history and settings |
| `Models/Device.cs` | One device: names, kind, latency and uptime history, status |
| `ViewModels/MainViewModel.cs` | Scanning, live pings, security warnings, notifications, search and filters, commands |
| `ViewModels/InternetMonitor.cs` | Internet checks and the outage log |
| `Controls/` | The small latency graphs and the uptime timelines |
| `MainWindow.xaml` | The main window |
| `TraceWindow.xaml` | The trace route window |
| `TrayIcon.cs` | The tray icon and notifications |

Manufacturer names come from the Wireshark list, bundled with [MacAddressVendorLookup](https://www.nuget.org/packages/MacAddressVendorLookup). mDNS uses [Zeroconf](https://www.nuget.org/packages/Zeroconf).

Only scan networks you own or are allowed to scan.
