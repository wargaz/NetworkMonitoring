using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NetworkMonitoring.Services;

public sealed record UpnpInfo(string FriendlyName, string Manufacturer, string Model);

// UPnP devices (TVs, routers, NAS boxes, game consoles, media players) answer an SSDP search with
// a link to a small XML file that holds their real name and model.
public static class Ssdp
{
    // No redirects: a device must not be able to send this computer to some other address.
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 256 * 1024 };

    // Key: IPv4 address as text.
    public static async Task<Dictionary<string, UpnpInfo>> DiscoverAsync(IPAddress local, CancellationToken ct)
    {
        var locations = new Dictionary<string, string>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0));
            var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            byte[] search = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: ssdp:all\r\n\r\n");

            // UDP can drop packets, so ask twice.
            await udp.SendAsync(search, target, ct);
            await Task.Delay(150, ct);
            await udp.SendAsync(search, target, ct);

            using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
            window.CancelAfter(TimeSpan.FromSeconds(3));
            while (true)
            {
                UdpReceiveResult answer;
                try { answer = await udp.ReceiveAsync(window.Token); }
                catch (OperationCanceledException) { break; }

                string ip = answer.RemoteEndPoint.Address.ToString();
                if (locations.ContainsKey(ip)) continue;
                string? location = Header(Encoding.ASCII.GetString(answer.Buffer), "LOCATION");
                // Only trust a description that lives on the device that answered.
                if (location != null && Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Host == ip)
                    locations[ip] = location;
            }
        }
        catch
        {
            // UPnP is a bonus, like mDNS.
        }

        var result = new Dictionary<string, UpnpInfo>();
        var fetches = locations.Select(async kv =>
        {
            var info = await DescribeAsync(kv.Value, ct);
            if (info != null) lock (result) result[kv.Key] = info;
        });
        await Task.WhenAll(fetches);
        return result;
    }

    static string? Header(string response, string name)
    {
        foreach (var line in response.Split("\r\n"))
        {
            int colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line[(colon + 1)..].Trim();
        }
        return null;
    }

    static async Task<UpnpInfo?> DescribeAsync(string url, CancellationToken ct)
    {
        try
        {
            string xml = await Http.GetStringAsync(url, ct);
            using var reader = XmlReader.Create(new System.IO.StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var doc = XDocument.Load(reader);
            var device = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "device");
            if (device == null) return null;
            string Get(string name)
            {
                string text = device.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
                return text.Length > 100 ? text[..100] : text;
            }
            var info = new UpnpInfo(Get("friendlyName"), Get("manufacturer"), Get("modelName"));
            return info.FriendlyName == "" && info.Model == "" ? null : info;
        }
        catch
        {
            return null;
        }
    }
}
