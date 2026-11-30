using System.Net;
using System.Net.NetworkInformation;

namespace NetworkMonitoring.Core;

public static class IpUtil
{
    public static uint ToUInt(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    public static IPAddress FromUInt(uint v) =>
        new(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });

    public static int PrefixLength(IPAddress mask)
    {
        uint m = ToUInt(mask);
        int n = 0;
        while ((m & 0x80000000) != 0) { n++; m <<= 1; }
        return n;
    }

    // "AA:BB:CC:DD:EE:FF", or "" for a missing or empty address.
    public static string FormatMac(PhysicalAddress? mac)
    {
        if (mac == null) return "";
        var bytes = mac.GetAddressBytes();
        if (bytes.Length == 0 || bytes.All(b => b == 0)) return "";
        return string.Join(":", bytes.Select(b => b.ToString("X2")));
    }
}
