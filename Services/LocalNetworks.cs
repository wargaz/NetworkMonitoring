using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using NetworkMonitoring.Core;

namespace NetworkMonitoring.Services;

// One IPv4 network this computer is connected to, through one adapter.
public sealed class LocalNetwork
{
    public required string AdapterName { get; init; }
    public required IPAddress Address { get; init; }
    public required int PrefixLength { get; init; }
    public IPAddress? Gateway { get; init; }
    public PhysicalAddress? Mac { get; init; }
    public bool IsVirtual { get; init; }
    public string InterfaceId { get; init; } = "";
    public bool IsWireless { get; init; }
    // Link speed in bits per second, as Windows reports it.
    public long Speed { get; init; }
    public IPAddress? Dns { get; init; }

    // The hosts that get scanned. Large networks are cut down to the /24 around this computer.
    public required uint FirstHost { get; init; }
    public required uint LastHost { get; init; }

    public int HostCount => (int)(LastHost - FirstHost + 1);
    public string RangeText => $"{IpUtil.FromUInt(FirstHost)} – {IpUtil.FromUInt(LastHost)}";

    public string Cidr
    {
        get
        {
            uint mask = PrefixLength == 0 ? 0 : uint.MaxValue << (32 - PrefixLength);
            return $"{IpUtil.FromUInt(IpUtil.ToUInt(Address) & mask)}/{PrefixLength}";
        }
    }

    // Identifies the network across runs, so remembered devices show up on the right one.
    public string Id => Cidr + (Gateway != null ? " via " + Gateway : "");

    public string Label => $"{AdapterName}  ·  {Cidr}";

    public IEnumerable<IPAddress> Hosts()
    {
        for (uint v = FirstHost; v <= LastHost && v >= FirstHost; v++)
            yield return IpUtil.FromUInt(v);
    }
}

public static class LocalNetworks
{
    static readonly string[] VirtualHints = { "virtual", "vethernet", "hyper-v", "vmware", "virtualbox", "wsl", "loopback", "vpn", "tap-" };

    public static List<LocalNetwork> Detect()
    {
        var result = new List<LocalNetwork>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            IPInterfaceProperties props;
            try { props = ni.GetIPProperties(); } catch { continue; }

            var gateway = props.GatewayAddresses
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));

            var dns = props.DnsAddresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

            string text = (ni.Name + " " + ni.Description).ToLowerInvariant();
            bool isVirtual = VirtualHints.Any(text.Contains);

            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var bytes = ua.Address.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254) continue; // no DHCP answer, not a real network

                int prefix = ua.PrefixLength > 0 ? ua.PrefixLength : IpUtil.PrefixLength(ua.IPv4Mask);
                if (prefix <= 0 || prefix >= 31) continue;

                // Scan the whole subnet up to /22 (1022 hosts). Bigger ones get the /24 around us.
                int scanPrefix = prefix < 22 ? 24 : prefix;
                uint mask = uint.MaxValue << (32 - scanPrefix);
                uint ip = IpUtil.ToUInt(ua.Address);
                uint network = ip & mask;
                uint broadcast = network | ~mask;

                result.Add(new LocalNetwork
                {
                    AdapterName = ni.Name,
                    Address = ua.Address,
                    PrefixLength = prefix,
                    Gateway = gateway,
                    Mac = ni.GetPhysicalAddress(),
                    IsVirtual = isVirtual,
                    InterfaceId = ni.Id,
                    IsWireless = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
                    Speed = ni.Speed,
                    Dns = dns,
                    FirstHost = network + 1,
                    LastHost = broadcast - 1,
                });
            }
        }

        // Real networks with a router first, virtual adapters last.
        return result
            .OrderBy(n => n.IsVirtual)
            .ThenBy(n => n.Gateway == null)
            .ToList();
    }
}
