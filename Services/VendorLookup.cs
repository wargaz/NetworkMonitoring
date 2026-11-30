using System.Net.NetworkInformation;
using MacAddressVendorLookup;

namespace NetworkMonitoring.Services;

// Manufacturer from the first half of the MAC address, using the bundled Wireshark list.
public static class VendorLookup
{
    static readonly Lazy<AddressMatcher?> matcher = new(() =>
    {
        try
        {
            var reader = new MacVendorBinaryReader();
            using (var stream = ManufBinResource.GetStream().GetAwaiter().GetResult())
                reader.Init(stream).GetAwaiter().GetResult();
            return new AddressMatcher(reader);
        }
        catch
        {
            return null;
        }
    });

    public static string Find(PhysicalAddress? mac)
    {
        if (mac == null || matcher.Value == null) return "";
        var bytes = mac.GetAddressBytes();
        if (bytes.Length != 6) return "";
        // Phones and newer PCs use a random MAC per network. Those have no manufacturer.
        if ((bytes[0] & 0x02) != 0) return "Private address";
        try
        {
            return matcher.Value.FindInfo(mac)?.Organization ?? "";
        }
        catch
        {
            return "";
        }
    }

    // Warm up the list in the background so the first scan is not slowed down by it.
    public static void Preload() => Task.Run(() => _ = matcher.Value);
}
