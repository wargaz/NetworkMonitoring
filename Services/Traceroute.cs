using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using NetworkMonitoring.Core;

namespace NetworkMonitoring.Services;

public sealed class Hop : ObservableObject
{
    public int Number { get; init; }
    public string Address { get; init; } = "";
    public string Time { get; init; } = "";
    public bool TimedOut { get; init; }

    string name = "";
    public string Name { get => name; set => Set(ref name, value); }
}

// Finds the routers between this computer and a target by sending pings that may only pass a
// limited number of routers (TTL). Each router that drops one says where it is.
public static class Traceroute
{
    const int MaxHops = 30;
    const int Batch = 6;

    public static async Task RunAsync(IPAddress target, Action<Hop> onHop, CancellationToken ct)
    {
        for (int first = 1; first <= MaxHops; first += Batch)
        {
            var batch = Enumerable.Range(first, Math.Min(Batch, MaxHops - first + 1))
                .Select(ttl => ProbeAsync(target, ttl)).ToList();
            var results = await Task.WhenAll(batch);
            ct.ThrowIfCancellationRequested();

            foreach (var hop in results)
            {
                onHop(hop.Hop);
                if (hop.Hop.Address != "" && !hop.Hop.TimedOut)
                    _ = NameAsync(hop.Hop);
                if (hop.Reached) return;
            }
        }
    }

    static async Task<(Hop Hop, bool Reached)> ProbeAsync(IPAddress target, int ttl)
    {
        using var ping = new Ping();
        var sw = Stopwatch.StartNew();
        try
        {
            var reply = await ping.SendPingAsync(target, 1500, new byte[32], new PingOptions(ttl, true));
            long ms = sw.ElapsedMilliseconds;
            if (reply.Status is IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimeExceeded)
            {
                var hop = new Hop { Number = ttl, Address = reply.Address.ToString(), Time = ms < 1 ? "<1 ms" : $"{ms} ms" };
                return (hop, reply.Status == IPStatus.Success);
            }
        }
        catch
        {
        }
        return (new Hop { Number = ttl, Address = "", Time = "*", TimedOut = true, Name = "No answer" }, false);
    }

    static async Task NameAsync(Hop hop)
    {
        if (!IPAddress.TryParse(hop.Address, out var ip)) return;
        string name = await NameResolver.ReverseDnsAsync(ip);
        if (name != "") hop.Name = name;
    }
}
