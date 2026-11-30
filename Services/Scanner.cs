using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace NetworkMonitoring.Services;

public sealed record ScanHit(IPAddress Ip, PhysicalAddress? Mac, long? LatencyMs);

// Finds devices on a local network. Every address gets both a ping and an ARP request at the same
// time: ARP finds devices that block ping (most phones, many Windows PCs), ping gives the latency.
public static class Scanner
{
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    static extern int SendARP(uint destIp, uint srcIp, byte[] macAddr, ref uint physAddrLen);

    public static async Task ScanAsync(LocalNetwork network, Action<ScanHit> onHit,
        IProgress<double>? progress, CancellationToken ct)
    {
        // SendARP blocks for up to a few seconds per missing host, so it needs many threads at once.
        ThreadPool.GetMinThreads(out int workers, out int io);
        if (workers < 160) ThreadPool.SetMinThreads(160, io);

        var hosts = network.Hosts().Where(ip => !ip.Equals(network.Address)).ToList();
        int done = 0;

        var options = new ParallelOptions { MaxDegreeOfParallelism = 128, CancellationToken = ct };
        await Parallel.ForEachAsync(hosts, options, async (ip, token) =>
        {
            var ping = PingAsync(ip, 900);
            var arp = Task.Run(() => Arp(ip, network.Address), token);
            await Task.WhenAll(ping, arp);

            if (ping.Result != null || arp.Result != null)
                onHit(new ScanHit(ip, arp.Result, ping.Result));

            progress?.Report(Interlocked.Increment(ref done) / (double)hosts.Count);
        });
    }

    public static async Task<long?> PingAsync(IPAddress ip, int timeoutMs)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(ip, timeoutMs);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch
        {
            return null;
        }
    }

    public static PhysicalAddress? Arp(IPAddress ip, IPAddress source)
    {
        try
        {
            var mac = new byte[6];
            uint len = (uint)mac.Length;
            uint dest = BitConverter.ToUInt32(ip.GetAddressBytes(), 0);
            uint src = BitConverter.ToUInt32(source.GetAddressBytes(), 0);
            if (SendARP(dest, src, mac, ref len) != 0 || len != 6 || mac.All(b => b == 0)) return null;
            return new PhysicalAddress(mac);
        }
        catch
        {
            return null;
        }
    }
}
