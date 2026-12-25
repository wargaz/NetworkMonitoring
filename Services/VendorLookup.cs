using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using MacAddressVendorLookup;

namespace NetworkMonitoring.Services;

// Manufacturer from the first half of the MAC address, using the bundled Wireshark list.
// The list takes about 16 MB in memory, so it is only loaded for addresses not seen before,
// and freed again shortly after. The answers are kept.
public static class VendorLookup
{
    static readonly TimeSpan KeepLoaded = TimeSpan.FromSeconds(20);
    static readonly ConcurrentDictionary<PhysicalAddress, string> known = new();
    static readonly object gate = new();
    static readonly Timer release = new(_ => Release());
    static AddressMatcher? matcher;

    public static string Find(PhysicalAddress? mac)
    {
        if (mac == null) return "";
        var bytes = mac.GetAddressBytes();
        if (bytes.Length != 6) return "";
        // Phones and newer PCs use a random MAC per network. Those have no manufacturer.
        if ((bytes[0] & 0x02) != 0) return "Private address";
        if (known.TryGetValue(mac, out var name)) return name;
        try
        {
            lock (gate)
            {
                matcher ??= Load();
                release.Change(KeepLoaded, Timeout.InfiniteTimeSpan);
                return known[mac] = matcher.FindInfo(mac)?.Organization ?? "";
            }
        }
        catch
        {
            return "";
        }
    }

    // Saved devices already have a manufacturer. With those, the list is only loaded for new devices.
    public static void Remember(string mac, string vendor)
    {
        if (vendor != "" && PhysicalAddress.TryParse(mac.Replace(":", "-"), out var address)) known[address] = vendor;
    }

    static AddressMatcher Load()
    {
        var reader = new MacVendorBinaryReader();
        using (var stream = ManufBinResource.GetStream().GetAwaiter().GetResult())
            reader.Init(stream).GetAwaiter().GetResult();
        return new AddressMatcher(reader);
    }

    static void Release()
    {
        lock (gate) matcher = null;
        Memory.Trim();
    }
}
