using System.Net;
using System.Net.Sockets;

namespace NetworkMonitoring.Services;

public sealed record OpenPort(int Port, string Name)
{
    public bool IsWeb => Port is 80 or 443 or 3000 or 8080 or 8443 or 8000 or 8008 or 5000 or 32400;
    public string UrlFor(string ip) => (Port is 443 or 8443 ? "https" : "http") + "://" + ip + (Port is 80 or 443 ? "" : ":" + Port);
    public string Label => $"{Port}  ·  {Name}";
}

// Tries a TCP connection to the ports that say the most about what a device is.
public static class PortScanner
{
    static readonly (int Port, string Name)[] Common =
    {
        (21, "FTP"), (22, "SSH"), (23, "Telnet"), (25, "SMTP"), (53, "DNS"), (80, "HTTP"),
        (110, "POP3"), (135, "Windows RPC"), (139, "NetBIOS"), (143, "IMAP"), (443, "HTTPS"),
        (445, "SMB file sharing"), (548, "AFP (Mac file sharing)"), (554, "RTSP (camera stream)"),
        (631, "IPP (printer)"), (1883, "MQTT"), (1900, "UPnP"), (3000, "Web app"),
        (3306, "MySQL"), (3389, "Remote Desktop"), (5000, "Web / UPnP"), (5432, "PostgreSQL"),
        (5900, "VNC"), (7000, "AirPlay"), (8000, "HTTP alt"), (8008, "Chromecast"),
        (8009, "Chromecast"), (8080, "HTTP alt"), (8443, "HTTPS alt"), (8883, "MQTT (TLS)"),
        (9100, "Printer (raw)"), (32400, "Plex"), (49152, "UPnP"), (62078, "iPhone sync"),
    };

    public static async Task<List<OpenPort>> ScanAsync(IPAddress ip, CancellationToken ct)
    {
        var tasks = Common.Select(async p => await IsOpenAsync(ip, p.Port, ct) ? new OpenPort(p.Port, p.Name) : null);
        var results = await Task.WhenAll(tasks);
        return results.Where(r => r != null).Select(r => r!).OrderBy(r => r.Port).ToList();
    }

    static async Task<bool> IsOpenAsync(IPAddress ip, int port, CancellationToken ct)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(1200));
        try
        {
            await client.ConnectAsync(ip, port, timeout.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
