using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using NetworkMonitoring.Core;

namespace NetworkMonitoring.Services;

public static class WakeOnLan
{
    // Magic packet: 6 x 0xFF followed by the MAC address 16 times, sent as a UDP broadcast.
    public static async Task SendAsync(PhysicalAddress mac, LocalNetwork network)
    {
        var macBytes = mac.GetAddressBytes();
        var packet = new byte[6 + 16 * macBytes.Length];
        for (int i = 0; i < 6; i++) packet[i] = 0xFF;
        for (int i = 0; i < 16; i++) Buffer.BlockCopy(macBytes, 0, packet, 6 + i * macBytes.Length, macBytes.Length);

        uint mask = uint.MaxValue << (32 - network.PrefixLength);
        var broadcast = IpUtil.FromUInt(IpUtil.ToUInt(network.Address) | ~mask);

        using var udp = new UdpClient(new IPEndPoint(network.Address, 0)) { EnableBroadcast = true };
        await udp.SendAsync(packet, packet.Length, new IPEndPoint(broadcast, 9));
        await udp.SendAsync(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
    }
}
