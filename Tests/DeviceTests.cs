using System.Net;
using System.Net.NetworkInformation;
using NetworkMonitoring.Models;
using NetworkMonitoring.Services;

namespace NetworkMonitoring.Tests;

public class DeviceTests
{
    static Device Make() => new(IPAddress.Parse("192.168.1.20"));

    // ---- DisplayName ----

    [Fact]
    public void DisplayName_follows_the_priority_order()
    {
        var d = Make();
        Assert.Equal("Unknown device", d.DisplayName);
        d.Vendor = "Google, Inc.";
        Assert.Equal("Google device", d.DisplayName);
        d.IsGateway = true;
        Assert.Equal("Router", d.DisplayName);
        d.Hostname = "host.home.lan";
        Assert.Equal("host", d.DisplayName);
        d.NetbiosName = "NETBIOS";
        Assert.Equal("NETBIOS", d.DisplayName);
        d.UpnpName = "Upnp name";
        Assert.Equal("Upnp name", d.DisplayName);
        d.MdnsName = "Mdns name";
        Assert.Equal("Mdns name", d.DisplayName);
        d.IsSelf = true;
        Assert.Equal("This computer", d.DisplayName);
        d.CustomName = "  My name  ";
        Assert.Equal("My name", d.DisplayName);
        d.CustomName = "   ";
        Assert.Equal("This computer", d.DisplayName);
    }

    [Theory]
    [InlineData("A124AF83A926A9A2-00000000A99A4227")]
    [InlineData("aa:bb:cc:dd:ee:ff")]
    public void DisplayName_skips_serial_numbers(string id)
    {
        var d = Make();
        d.MdnsName = id;
        Assert.Equal("Unknown device", d.DisplayName);
        d.Hostname = "laptop.lan";
        Assert.Equal("laptop", d.DisplayName);
    }

    [Fact]
    public void DisplayName_ignores_a_private_address_vendor()
    {
        var d = Make();
        d.Vendor = "Private address";
        Assert.Equal("Unknown device", d.DisplayName);
    }

    [Theory]
    [InlineData("Hon Hai Precision Ind. Co.,Ltd.", "Hon Hai device")]
    [InlineData("Cisco Systems, Inc", "Cisco device")]
    [InlineData("Samsung Electronics Co.,Ltd", "Samsung device")]
    [InlineData("Raspberry Pi Foundation", "Raspberry Pi Foundation device")]
    public void DisplayName_shortens_the_vendor(string vendor, string expected)
    {
        var d = Make();
        d.Vendor = vendor;
        Assert.Equal(expected, d.DisplayName);
    }

    [Fact]
    public void DisplayName_keeps_a_hostname_that_is_an_ip()
    {
        var d = Make();
        d.Hostname = "10.0.0.5";
        Assert.Equal("10.0.0.5", d.DisplayName);
    }

    [Fact]
    public void DisplayName_shortens_a_hostname_that_starts_with_a_digit()
    {
        var d = Make();
        d.Hostname = "3d-printer.home.lan";
        Assert.Equal("3d-printer", d.DisplayName);
    }

    [Theory]
    [InlineData("73F0004D6C2BAD9B._matterc._udp.local.", "WiZ device")]
    [InlineData("Kitchen lamp._matterc._udp.local.", "Kitchen lamp")]
    [InlineData("nas.local", "nas.local")]
    public void DisplayName_leaves_out_the_service_part(string announced, string expected)
    {
        var d = Make();
        d.Vendor = "WiZ";
        d.MdnsName = announced;
        Assert.Equal(expected, d.DisplayName);
    }

    // ---- Online and offline ----

    [Fact]
    public void Four_lost_pings_mean_offline()
    {
        var d = Make();
        d.AddSample(5);
        for (int i = 0; i < 3; i++) d.AddSample(null);
        Assert.Equal(true, d.IsOnline);
        d.AddSample(null);
        Assert.Equal(false, d.IsOnline);
        Assert.Equal("", d.LatencyText);
    }

    // It used to go offline again right after every scan, with a notification each time.
    [Fact]
    public void A_device_that_stops_answering_ping_stays_online_after_a_scan()
    {
        var d = Make();
        d.AddSample(5);
        for (int i = 0; i < 4; i++) d.AddSample(null);
        d.FoundWithoutPing();
        d.IsOnline = true;
        Assert.Equal(false, d.RespondsToPing);
        Assert.Equal("no ping", d.LatencyText);
    }

    // ---- Icon guess ----

    [Theory]
    [InlineData("Office LaserJet", DeviceKind.Printer)]
    [InlineData("Living Room TV", DeviceKind.Media)]
    [InlineData("Android TV", DeviceKind.Media)] // media words win over phone words
    [InlineData("Annas-iPhone", DeviceKind.Phone)]
    [InlineData("shelly-plug", DeviceKind.SmartHome)]
    [InlineData("Synology", DeviceKind.Server)]
    [InlineData("DESKTOP-AB12CD", DeviceKind.Computer)]
    [InlineData("foo", DeviceKind.Unknown)]
    public void Kind_is_guessed_from_the_name(string name, DeviceKind expected)
    {
        var d = Make();
        d.MdnsName = name;
        Assert.Equal(expected, d.Kind);
    }

    [Fact]
    public void Kind_is_guessed_from_vendor_and_services()
    {
        var byVendor = Make();
        byVendor.Vendor = "Espressif Inc.";
        Assert.Equal(DeviceKind.SmartHome, byVendor.Kind);

        var byService = Make();
        byService.Services = new[] { "googlecast" };
        Assert.Equal(DeviceKind.Media, byService.Kind);
    }

    [Fact]
    public void Self_and_gateway_win_over_the_name()
    {
        var d = Make();
        d.MdnsName = "Office LaserJet";
        d.IsGateway = true;
        Assert.Equal(DeviceKind.Router, d.Kind);
        d.IsSelf = true;
        Assert.Equal(DeviceKind.Computer, d.Kind);
    }

    // Short hint words must not match in the middle of other words
    // ("ipp" in Philipp, "ring" in engineering, "nas" in Panasonic).
    [Theory]
    [InlineData("Philipps-iPhone", DeviceKind.Phone)]
    [InlineData("Engineering-PC", DeviceKind.Computer)]
    [InlineData("Panasonic", DeviceKind.Unknown)]
    [InlineData("jonas-pc", DeviceKind.Computer)]
    [InlineData("my-nas", DeviceKind.Server)]
    [InlineData("esp_A1B2C3", DeviceKind.SmartHome)]
    public void Kind_hints_do_not_match_inside_other_words(string name, DeviceKind expected)
    {
        var d = Make();
        d.MdnsName = name;
        Assert.Equal(expected, d.Kind);
    }

    [Fact]
    public void CustomKind_overrides_the_guess_until_cleared()
    {
        var d = Make();
        d.MdnsName = "Annas-iPhone";
        d.CustomKind = DeviceKind.Camera;
        Assert.Equal(DeviceKind.Camera, d.Kind);
        Assert.Equal(DeviceKind.Phone, d.GuessedKind);
        Assert.Equal(Device.GlyphFor(DeviceKind.Camera), d.Glyph);

        d.IsGateway = true;
        Assert.Equal(DeviceKind.Camera, d.Kind);

        d.CustomKind = null;
        Assert.Equal(DeviceKind.Router, d.Kind);
    }

    // ---- Saving and loading ----

    static KnownDevice Known() => new()
    {
        Key = "B8:27:EB:01:02:03",
        NetworkId = "192.168.1.0/24 via 192.168.1.1",
        Ip = "192.168.1.20",
        Mac = "B8:27:EB:01:02:03",
        CustomName = "My name",
        Hostname = "host.lan",
        MdnsName = "mdns",
        Vendor = "Raspberry Pi Foundation",
        UpnpName = "upnp",
        Model = "model",
        NetbiosName = "NETBIOS",
        Watch = true,
        Icon = DeviceKind.Tablet,
        FirstSeen = new DateTime(2026, 1, 2, 3, 4, 5),
        LastSeen = new DateTime(2026, 2, 3, 4, 5, 6),
    };

    [Fact]
    public void Known_device_survives_a_round_trip()
    {
        var d = Device.FromKnown(Known());
        Assert.Equal(DeviceKind.Tablet, d.Kind);
        Assert.False(d.IsOnline);
        Assert.Equivalent(Known(), d.ToKnown(), strict: true);
    }

    [Fact]
    public void Without_a_mac_the_ip_is_the_key()
    {
        var k = Known();
        k.Mac = "";
        k.Icon = null;
        var d = Device.FromKnown(k);
        Assert.Null(d.Physical);
        Assert.Equal("192.168.1.20", d.ToKnown().Key);
        Assert.Equal("", d.ToKnown().Mac);
        Assert.Null(d.ToKnown().Icon);
    }

    [Fact]
    public void FromKnown_copes_with_broken_or_older_data()
    {
        var k = Known();
        k.Ip = "not an ip";
        k.Mac = "not a mac";
        k.UpnpName = null!;
        k.Model = null!;
        k.NetbiosName = null!;
        var d = Device.FromKnown(k);
        Assert.Equal(IPAddress.Any, d.Address);
        Assert.Equal("", d.Mac);
        Assert.Equal("", d.UpnpName);
        Assert.Equal("", d.Model);
        Assert.Equal("", d.NetbiosName);
    }

    [Fact]
    public void Mac_is_the_key_when_known()
    {
        var d = Make();
        Assert.Equal("192.168.1.20", d.Key);
        d.Physical = new PhysicalAddress(new byte[] { 0xB8, 0x27, 0xEB, 1, 2, 3 });
        Assert.Equal("B8:27:EB:01:02:03", d.Key);
    }
}
