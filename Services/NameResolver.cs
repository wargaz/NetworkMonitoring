using System.Net;
using Zeroconf;

namespace NetworkMonitoring.Services;

public sealed record MdnsInfo(string Name, IReadOnlyList<string> Services);

// Device names from reverse DNS (what the router knows) and mDNS/Bonjour (what devices announce
// themselves: printers, TVs, Chromecasts, Macs, iPhones and so on).
public static class NameResolver
{
    public static async Task<string> ReverseDnsAsync(IPAddress ip)
    {
        try
        {
            var lookup = Dns.GetHostEntryAsync(ip);
            // If the lookup fails after the timeout, nobody is awaiting it any more. Observe it quietly.
            _ = lookup.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            var entry = await lookup.WaitAsync(TimeSpan.FromSeconds(3));
            string name = entry.HostName;
            return string.IsNullOrWhiteSpace(name) || name == ip.ToString() ? "" : name;
        }
        catch
        {
            return "";
        }
    }

    // Key: IPv4 address as text.
    public static async Task<Dictionary<string, MdnsInfo>> MdnsAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, MdnsInfo>();
        try
        {
            var domains = await ZeroconfResolver.BrowseDomainsAsync(
                scanTime: TimeSpan.FromSeconds(2), cancellationToken: ct);
            var protocols = domains.Select(d => d.Key).Distinct().ToList();
            if (protocols.Count == 0) return result;

            var hosts = await ZeroconfResolver.ResolveAsync(
                protocols, scanTime: TimeSpan.FromSeconds(3), cancellationToken: ct);

            foreach (var host in hosts)
            {
                var services = host.Services.Keys.Select(Friendly).Where(s => s != "").Distinct().ToList();
                foreach (var ip in host.IPAddresses)
                {
                    if (!IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                        continue;
                    if (result.TryGetValue(ip, out var existing))
                        result[ip] = existing with { Services = existing.Services.Union(services).ToList() };
                    else
                        result[ip] = new MdnsInfo(host.DisplayName ?? "", services);
                }
            }
        }
        catch
        {
            // mDNS is a bonus. Blocked multicast or a closed firewall should not stop the scan.
        }
        return result;
    }

    // "_googlecast._tcp.local." -> "googlecast"
    static string Friendly(string service)
    {
        string s = service.Trim('.');
        int dot = s.IndexOf('.');
        if (dot > 0) s = s[..dot];
        return s.TrimStart('_');
    }
}
