using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetworkMonitoring.Services;

// Asks the network's DNS server for a made-up name. Any answer, even "no such name", proves DNS
// works. A random name makes sure the answer is not served from the Windows cache.
public static class DnsProbe
{
    public static async Task<long?> QueryAsync(IPAddress server, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            ushort id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
            byte[] query = Build(id, $"nm{Random.Shared.Next():x}.google.com");

            var sw = Stopwatch.StartNew();
            await udp.SendAsync(query, new IPEndPoint(server, 53), ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(timeoutMs);
            while (true)
            {
                var answer = await udp.ReceiveAsync(timeout.Token);
                var b = answer.Buffer;
                if (b.Length < 12 || (b[0] << 8 | b[1]) != id) continue;
                // 0 is an answer and 3 is "no such name". Anything else means the server could not look it up.
                return (b[3] & 15) is 0 or 3 ? sw.ElapsedMilliseconds : null;
            }
        }
        catch
        {
            return null;
        }
    }

    static byte[] Build(ushort id, string name)
    {
        var bytes = new List<byte>
        {
            (byte)(id >> 8), (byte)id,
            0x01, 0x00, // standard query, recursion desired
            0x00, 0x01, // one question
            0, 0, 0, 0, 0, 0,
        };
        foreach (var label in name.Split('.'))
        {
            bytes.Add((byte)label.Length);
            bytes.AddRange(Encoding.ASCII.GetBytes(label));
        }
        bytes.Add(0);
        bytes.AddRange(new byte[] { 0x00, 0x01, 0x00, 0x01 }); // type A, class IN
        return bytes.ToArray();
    }
}
