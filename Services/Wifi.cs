using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace NetworkMonitoring.Services;

public sealed record WifiInfo(string Ssid, int Quality, int? Rssi, int Channel, string Band, string Standard, int RxMbps, int TxMbps);

// Reads the current Wi-Fi connection from the Windows WLAN service: network name, signal,
// channel, band, Wi-Fi generation and link speed.
public static class Wifi
{
    [DllImport("wlanapi.dll")]
    static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);

    [DllImport("wlanapi.dll")]
    static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opCode, IntPtr reserved,
        out int dataSize, out IntPtr data, IntPtr opcodeValueType);

    [DllImport("wlanapi.dll")]
    static extern int WlanGetNetworkBssList(IntPtr handle, ref Guid iface, IntPtr ssid, int bssType,
        bool securityEnabled, IntPtr reserved, out IntPtr bssList);

    [DllImport("wlanapi.dll")]
    static extern void WlanFreeMemory(IntPtr memory);

    const int OpCurrentConnection = 7;
    const int OpChannelNumber = 8;
    const int OpRssi = 0x10000102;
    const int Connected = 1;

    public static WifiInfo? Read(string interfaceId)
    {
        if (!Guid.TryParse(interfaceId, out var guid)) return null;
        IntPtr handle = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out handle) != 0) return null;

            if (WlanQueryInterface(handle, ref guid, OpCurrentConnection, IntPtr.Zero, out _, out var conn, IntPtr.Zero) != 0)
                return null;
            string ssid;
            int phy, quality, rx, tx;
            byte[] bssid = new byte[6];
            try
            {
                // WLAN_CONNECTION_ATTRIBUTES, read by offset: state, mode, profile name (256 wide chars),
                // then WLAN_ASSOCIATION_ATTRIBUTES from byte 520.
                if (Marshal.ReadInt32(conn, 0) != Connected) return null;
                const int assoc = 520;
                int ssidLength = Math.Clamp(Marshal.ReadInt32(conn, assoc), 0, 32);
                var ssidBytes = new byte[ssidLength];
                Marshal.Copy(conn + assoc + 4, ssidBytes, 0, ssidLength);
                ssid = Encoding.UTF8.GetString(ssidBytes);
                Marshal.Copy(conn + assoc + 40, bssid, 0, 6);
                phy = Marshal.ReadInt32(conn, assoc + 48);
                quality = Marshal.ReadInt32(conn, assoc + 56);
                rx = Marshal.ReadInt32(conn, assoc + 60) / 1000;
                tx = Marshal.ReadInt32(conn, assoc + 64) / 1000;
            }
            finally
            {
                WlanFreeMemory(conn);
            }

            int channel = QueryInt(handle, guid, OpChannelNumber) ?? 0;
            int? rssi = QueryInt(handle, guid, OpRssi);
            int? frequency = FrequencyKhz(handle, guid, bssid);

            string band = frequency switch
            {
                >= 5_925_000 => "6 GHz",
                >= 4_900_000 => "5 GHz",
                > 0 => "2.4 GHz",
                _ => channel is > 0 and <= 14 ? "2.4 GHz" : channel > 14 ? "5 GHz" : "",
            };

            return new WifiInfo(ssid, quality, rssi, channel, band, Standard(phy), rx, tx);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
        }
    }

    static int? QueryInt(IntPtr handle, Guid guid, int opCode)
    {
        if (WlanQueryInterface(handle, ref guid, opCode, IntPtr.Zero, out _, out var data, IntPtr.Zero) != 0) return null;
        try { return Marshal.ReadInt32(data); }
        finally { WlanFreeMemory(data); }
    }

    // The channel number alone can't tell 6 GHz from 2.4 GHz, so look up the access point's frequency.
    static int? FrequencyKhz(IntPtr handle, Guid guid, byte[] bssid)
    {
        if (WlanGetNetworkBssList(handle, ref guid, IntPtr.Zero, 1, false, IntPtr.Zero, out var list) != 0) return null;
        try
        {
            int count = Marshal.ReadInt32(list, 4);
            const int entrySize = 360;
            var mac = new byte[6];
            for (int i = 0; i < count; i++)
            {
                IntPtr entry = list + 8 + i * entrySize;
                Marshal.Copy(entry + 40, mac, 0, 6);
                if (mac.SequenceEqual(bssid)) return Marshal.ReadInt32(entry, 92);
            }
            return null;
        }
        finally
        {
            WlanFreeMemory(list);
        }
    }

    static string Standard(int phy) => phy switch
    {
        4 => "802.11a",
        5 => "802.11b",
        6 => "802.11g",
        7 => "Wi-Fi 4 (802.11n)",
        8 => "Wi-Fi 5 (802.11ac)",
        10 => "Wi-Fi 6 (802.11ax)",
        11 => "Wi-Fi 7 (802.11be)",
        _ => "",
    };

    public static string Speed(long bitsPerSecond) =>
        bitsPerSecond <= 0 ? "" :
        bitsPerSecond >= 1_000_000_000 ? $"{bitsPerSecond / 1e9:0.#} Gbps" :
        $"{bitsPerSecond / 1_000_000} Mbps";
}
