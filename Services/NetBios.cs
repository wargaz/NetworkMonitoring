using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetworkMonitoring.Services;

// Windows PCs and Samba servers (many NAS boxes) answer a NetBIOS status query with their
// computer name, even when they ignore ping and have no DNS name.
public static class NetBios
{
    public static async Task<string> NameAsync(IPAddress ip, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            byte[] query = BuildQuery();
            await udp.SendAsync(query, new IPEndPoint(ip, 137), ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            var answer = await udp.ReceiveAsync(timeout.Token);
            return Parse(answer.Buffer);
        }
        catch
        {
            return "";
        }
    }

    static byte[] BuildQuery()
    {
        var q = new byte[50];
        q[0] = 0x13; q[1] = 0x37;       // transaction id
        q[5] = 1;                         // one question
        q[12] = 0x20;                     // name length: 32 encoded bytes
        q[13] = (byte)'C'; q[14] = (byte)'K'; // "*" encoded
        for (int i = 15; i < 45; i++) q[i] = (byte)'A'; // padding, encoded
        q[45] = 0;
        q[46] = 0x00; q[47] = 0x21;       // type NBSTAT
        q[48] = 0x00; q[49] = 0x01;       // class IN
        return q;
    }

    static string Parse(byte[] r)
    {
        if (r.Length < 57) return "";
        int count = r[56];
        for (int i = 0; i < count; i++)
        {
            int at = 57 + i * 18;
            if (at + 18 > r.Length) break;
            byte suffix = r[at + 15];
            bool group = (r[at + 16] & 0x80) != 0;
            // Suffix 0x00 and not a group name: the computer name itself.
            if (suffix == 0x00 && !group)
                return Encoding.ASCII.GetString(r, at, 15).Trim().TrimEnd('\0');
        }
        return "";
    }
}
