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

    // Scans can overlap for a moment when one is stopped and the next starts.
    static readonly object threadsGate = new();
    static int running, normalWorkers;

    public static async Task ScanAsync(LocalNetwork network, Action<ScanHit> onHit,
        IProgress<double>? progress, int parallel, CancellationToken ct)
    {
        // SendARP blocks for up to a few seconds per missing host, so it needs many threads at once.
        lock (threadsGate)
        {
            ThreadPool.GetMinThreads(out int workers, out int io);
            if (running++ == 0) normalWorkers = workers;
            if (workers < parallel + 32) ThreadPool.SetMinThreads(parallel + 32, io);
        }

        var hosts = network.Hosts().Where(ip => !ip.Equals(network.Address)).ToList();
        // On large networks the router can be outside the part that is scanned.
        if (network.Gateway != null && !hosts.Contains(network.Gateway)) hosts.Add(network.Gateway);
        int done = 0;

        var options = new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct };
        try
        {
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
        finally
        {
            lock (threadsGate)
            {
                ThreadPool.GetMinThreads(out _, out int io);
                if (--running == 0) ThreadPool.SetMinThreads(normalWorkers, io);
            }
        }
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
