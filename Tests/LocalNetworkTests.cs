using System.Net;
using NetworkMonitoring.Core;
using NetworkMonitoring.Services;

namespace NetworkMonitoring.Tests;

public class LocalNetworkTests
{
    static LocalNetwork Make(string ip, int prefix, string first = "192.168.1.1", string last = "192.168.1.254", string? gateway = null) => new()
    {
        AdapterName = "Test",
        Address = IPAddress.Parse(ip),
        PrefixLength = prefix,
        Gateway = gateway == null ? null : IPAddress.Parse(gateway),
        FirstHost = IpUtil.ToUInt(IPAddress.Parse(first)),
        LastHost = IpUtil.ToUInt(IPAddress.Parse(last)),
    };

    [Theory]
    [InlineData("192.168.1.77", 24, "192.168.1.0/24")]
    [InlineData("192.168.1.77", 26, "192.168.1.64/26")]
    [InlineData("172.16.5.200", 20, "172.16.0.0/20")]
    [InlineData("10.1.2.3", 8, "10.0.0.0/8")]
    [InlineData("10.1.2.3", 32, "10.1.2.3/32")]
    [InlineData("10.1.2.3", 0, "0.0.0.0/0")]
    public void Cidr_is_the_network_address(string ip, int prefix, string expected) =>
        Assert.Equal(expected, Make(ip, prefix).Cidr);

    [Fact]
    public void Id_includes_the_gateway_when_there_is_one()
    {
        Assert.Equal("192.168.1.0/24", Make("192.168.1.77", 24).Id);
        Assert.Equal("192.168.1.0/24 via 192.168.1.1", Make("192.168.1.77", 24, gateway: "192.168.1.1").Id);
    }

    [Fact]
    public void Id_is_the_same_when_the_computer_gets_a_new_address() =>
        Assert.Equal(Make("192.168.1.77", 24, gateway: "192.168.1.1").Id, Make("192.168.1.12", 24, gateway: "192.168.1.1").Id);

    [Fact]
    public void Hosts_lists_every_address_from_first_to_last()
    {
        var network = Make("192.168.1.77", 24);
        var hosts = network.Hosts().ToList();
        Assert.Equal(254, network.HostCount);
        Assert.Equal(254, hosts.Count);
        Assert.Equal(IPAddress.Parse("192.168.1.1"), hosts[0]);
        Assert.Equal(IPAddress.Parse("192.168.1.254"), hosts[^1]);
    }

    [Fact]
    public void Hosts_crosses_an_octet_boundary() =>
        Assert.Equal(new[] { "10.0.0.254", "10.0.0.255", "10.0.1.0", "10.0.1.1" },
            Make("10.0.0.5", 22, "10.0.0.254", "10.0.1.1").Hosts().Select(h => h.ToString()));

    [Fact]
    public void Hosts_stops_at_the_highest_address()
    {
        var network = Make("255.255.255.254", 30, "255.255.255.254", "255.255.255.255");
        // Take guards against an endless loop if the counter ever wraps around.
        Assert.Equal(2, network.Hosts().Take(10).Count());
        Assert.Equal(2, network.HostCount);
    }
}
