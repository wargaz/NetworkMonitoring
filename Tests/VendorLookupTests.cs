using System.Net.NetworkInformation;
using NetworkMonitoring.Services;

namespace NetworkMonitoring.Tests;

// Uses the list bundled in MacAddressVendorLookup 1.2.0, no network.
public class VendorLookupTests
{
    static string Find(params byte[] mac) => VendorLookup.Find(new PhysicalAddress(mac));

    [Fact]
    public void Missing_or_odd_addresses_give_an_empty_text()
    {
        Assert.Equal("", VendorLookup.Find(null));
        Assert.Equal("", VendorLookup.Find(PhysicalAddress.None));
        Assert.Equal("", Find(0xB8, 0x27, 0xEB, 0, 0, 0, 0, 1));
    }

    [Theory]
    [InlineData((byte)0x02)]
    [InlineData((byte)0xDA)]
    [InlineData((byte)0xFE)]
    public void Random_addresses_are_private(byte first) =>
        Assert.Equal("Private address", Find(first, 0x11, 0x22, 0x33, 0x44, 0x55));

    [Fact]
    public void Known_prefixes_give_the_manufacturer()
    {
        Assert.Equal("Raspberry Pi Foundation", Find(0xB8, 0x27, 0xEB, 1, 2, 3));
        Assert.Equal("Hewlett Packard", Find(0xF0, 0x92, 0x1C, 1, 2, 3));
    }

    [Fact]
    public void Asking_again_gives_the_same_answer() =>
        Assert.Equal(Find(0xB8, 0x27, 0xEB, 4, 5, 6), Find(0xB8, 0x27, 0xEB, 4, 5, 6));

    [Fact]
    public void Unlisted_prefix_gives_an_empty_text() =>
        Assert.Equal("", Find(0xFC, 0xFF, 0xFF, 1, 2, 3));
}
