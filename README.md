# Network Monitoring

A Windows 11 app that shows every device on your home network and keeps an eye on them.

## What it does

- **Finds devices on your network.** Every address gets a ping and an ARP request at the same time. Devices that ignore ping, like most phones and many Windows PCs, are found too. A /24 network takes about 5 seconds to scan.
- **Names devices.** Names come from these sources, in this order:
  - a name you gave the device yourself
  - what the device announces about itself on the network (mDNS/Bonjour)
  - what the router knows about it (reverse DNS)
  - the manufacturer, worked out from the MAC address

  The app guesses what kind of device it is (router, computer, phone, TV, printer, smart home, server) and shows a matching icon.
- **Live latency.** Every device that answers ping is pinged every 2 seconds. Each device gets a small graph of the last two minutes, plus average, min, max and packet loss.
- **Remembers devices.** Devices you have seen before are saved, including your own names for them. When a device you haven't seen before joins, a notice shows it. Devices that left still appear greyed out, with when they were last seen.
- **Port scan.** Checks about 30 common ports, such as web interfaces, SSH, Remote Desktop, file sharing, printers, Chromecast and Plex. Web interfaces get an "Open" button.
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
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

## Where data is kept

Known devices and your names for them are stored in `%APPDATA%\NetworkMonitoring\devices.json`. If something goes wrong, the details end up in `error.log` in the same folder.

## How it is built

| Folder | Contents |
| --- | --- |
| `Services/` | Network detection, the scanner (ping and ARP), name lookups (mDNS and DNS), the manufacturer list, port scan, Wake-on-LAN, saving |
| `Models/Device.cs` | One device: names, kind, latency history, status |
| `ViewModels/MainViewModel.cs` | Scanning, live pings, search and filters, commands |
| `Controls/Sparkline.cs` | The small latency graphs |
| `MainWindow.xaml` | The window |

Manufacturer names come from the Wireshark list, bundled with [MacAddressVendorLookup](https://www.nuget.org/packages/MacAddressVendorLookup). mDNS uses [Zeroconf](https://www.nuget.org/packages/Zeroconf).

Only scan networks you own or are allowed to scan.
