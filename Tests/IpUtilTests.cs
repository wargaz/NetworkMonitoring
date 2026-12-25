using System.Net;
using System.Net.NetworkInformation;
using NetworkMonitoring.Core;

namespace NetworkMonitoring.Tests;

public class IpUtilTests
{
    [Theory]
    [InlineData("0.0.0.0", 0u)]
    [InlineData("1.2.3.4", 0x01020304u)]
    [InlineData("192.168.1.10", 0xC0A8010Au)]
    [InlineData("255.255.255.255", 0xFFFFFFFFu)]
    public void Converts_both_ways(string ip, uint value)
    {
        Assert.Equal(value, IpUtil.ToUInt(IPAddress.Parse(ip)));
        Assert.Equal(IPAddress.Parse(ip), IpUtil.FromUInt(value));
    }

    [Theory]
    [InlineData("0.0.0.0", 0)]
    [InlineData("255.0.0.0", 8)]
    [InlineData("255.255.252.0", 22)]
    [InlineData("255.255.255.0", 24)]
    [InlineData("255.255.255.255", 32)]
    public void PrefixLength_counts_the_mask_bits(string mask, int expected) =>
        Assert.Equal(expected, IpUtil.PrefixLength(IPAddress.Parse(mask)));

    [Fact]
    public void FormatMac_uses_upper_case_and_colons() =>
        Assert.Equal("0A:1B:2C:3D:4E:0F",
            IpUtil.FormatMac(new PhysicalAddress(new byte[] { 0x0A, 0x1B, 0x2C, 0x3D, 0x4E, 0x0F })));

    [Fact]
    public void FormatMac_is_empty_for_a_missing_address()
    {
        Assert.Equal("", IpUtil.FormatMac(null));
        Assert.Equal("", IpUtil.FormatMac(PhysicalAddress.None));
        Assert.Equal("", IpUtil.FormatMac(new PhysicalAddress(new byte[6])));
    }
}
