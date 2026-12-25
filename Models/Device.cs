using System.Collections.ObjectModel;
using System.Net;
using System.Net.NetworkInformation;
using NetworkMonitoring.Core;
using NetworkMonitoring.Services;

namespace NetworkMonitoring.Models;

// New kinds go at the end: devices.json stores the number.
public enum DeviceKind { Unknown, Router, Computer, Phone, Media, Printer, SmartHome, Server, Laptop, Tablet, Speaker, GameConsole, Camera, AccessPoint }

public sealed class Device : ObservableObject
{
    public const int HistoryLength = 60;

    readonly Queue<double> history = new();
    int pingsSent, pingsLost, failStreak;

    public Device(IPAddress ip) { address = ip; Ip = ip.ToString(); }

    IPAddress address;
    public IPAddress Address
    {
        get => address;
        set { if (Set(ref address, value)) { Ip = value.ToString(); OnPropertyChanged(nameof(Ip)); OnPropertyChanged(nameof(SortKey)); Refresh(); } }
    }
    public string Ip { get; private set; }
    public uint SortKey => IpUtil.ToUInt(address);

    PhysicalAddress? physical;
    public PhysicalAddress? Physical
    {
        get => physical;
        set { if (Set(ref physical, value)) { Mac = IpUtil.FormatMac(value); OnPropertyChanged(nameof(Mac)); OnPropertyChanged(nameof(Key)); } }
    }
    public string Mac { get; private set; } = "";

    // MAC is the stable identity. IP addresses move around with DHCP.
    public string Key => Mac != "" ? Mac : Ip;

    string vendor = "";
    public string Vendor { get => vendor; set { if (Set(ref vendor, value)) Refresh(); } }

    string hostname = "";
    public string Hostname { get => hostname; set { if (Set(ref hostname, value)) Refresh(); } }

    string mdnsName = "";
    public string MdnsName { get => mdnsName; set { if (Set(ref mdnsName, ServiceSuffix.Replace(value ?? "", ""))) Refresh(); } }
    // Some answers hold the full service name: "Kitchen lamp._matterc._udp.local." -> "Kitchen lamp".
    static readonly System.Text.RegularExpressions.Regex ServiceSuffix = new(
        @"\._[^.]+\._(tcp|udp)(\.local)?\.?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    IReadOnlyList<string> services = Array.Empty<string>();
    public IReadOnlyList<string> Services
    {
        get => services;
        set { if (Set(ref services, value)) { OnPropertyChanged(nameof(ServicesText)); Refresh(); } }
    }
    public string ServicesText => string.Join(", ", services);

    // Name and model from UPnP (TVs, routers, NAS boxes, consoles).
    string upnpName = "";
    public string UpnpName { get => upnpName; set { if (Set(ref upnpName, value)) Refresh(); } }

    string model = "";
    public string Model { get => model; set { if (Set(ref model, value)) Refresh(); } }

    // Computer name from NetBIOS (Windows PCs, Samba).
    string netbiosName = "";
    public string NetbiosName { get => netbiosName; set { if (Set(ref netbiosName, value)) Refresh(); } }

    // Notify when this device goes offline or comes back.
    bool watch;
    public bool Watch { get => watch; set => Set(ref watch, value); }

    string customName = "";
    public string CustomName { get => customName; set { if (Set(ref customName, value?.Trim() ?? "")) Refresh(); } }

    bool isSelf;
    public bool IsSelf { get => isSelf; set { if (Set(ref isSelf, value)) Refresh(); } }

    bool isGateway;
    public bool IsGateway { get => isGateway; set { if (Set(ref isGateway, value)) Refresh(); } }

    bool isNew;
    public bool IsNew { get => isNew; set => Set(ref isNew, value); }

    bool isOnline;
    public bool IsOnline { get => isOnline; set { if (Set(ref isOnline, value)) { OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(LatencyText)); } } }

    // Some devices only answer ARP. They are found by scans but cannot have their latency measured.
    bool respondsToPing;
    public bool RespondsToPing { get => respondsToPing; set { if (Set(ref respondsToPing, value)) OnPropertyChanged(nameof(LatencyText)); } }

    DateTime firstSeen = DateTime.Now, lastSeen = DateTime.Now;
    public DateTime FirstSeen { get => firstSeen; set => Set(ref firstSeen, value); }
    public DateTime LastSeen { get => lastSeen; set { if (Set(ref lastSeen, value)) OnPropertyChanged(nameof(StatusText)); } }

    public string NetworkId { get; set; } = "";

    // ---- Names and looks ----

    public string DisplayName
    {
        get
        {
            if (customName != "") return customName;
            if (isSelf) return "This computer";
            // Some devices announce a serial number or UUID as their name. Skip those.
            string host = hostname != "" ? ShortHost(hostname) : "";
            foreach (var name in new[] { mdnsName, upnpName, netbiosName, host })
                if (name != "" && !LooksLikeId(name)) return name;
            if (isGateway) return "Router";
            if (vendor != "" && vendor != "Private address") return ShortVendor(vendor) + " device";
            return "Unknown device";
        }
    }

    public string Subtitle
    {
        get
        {
            var parts = new List<string> { Ip };
            if (model != "") parts.Add(model);
            else if (vendor != "") parts.Add(vendor);
            return string.Join("  ·  ", parts);
        }
    }

    public DeviceKind Kind { get; private set; }
    public string Glyph => GlyphFor(Kind);

    // The icon the user picked, or null to guess it from names and services.
    DeviceKind? customKind;
    public DeviceKind? CustomKind
    {
        get => customKind;
        set { customKind = value; Refresh(); }
    }
    public DeviceKind GuessedKind => GuessKind();

    public static string GlyphFor(DeviceKind kind) => kind switch
    {
        DeviceKind.Router => "",
        DeviceKind.Computer => "",
        DeviceKind.Laptop => "",
        DeviceKind.Phone => "",
        DeviceKind.Tablet => "",
        DeviceKind.Media => "",
        DeviceKind.Speaker => "",
        DeviceKind.GameConsole => "",
        DeviceKind.Printer => "",
        DeviceKind.Camera => "",
        DeviceKind.SmartHome => "",
        DeviceKind.Server => "",
        DeviceKind.AccessPoint => "",
        _ => "",
    };

    public static string LabelFor(DeviceKind kind) => kind switch
    {
        DeviceKind.Router => "Router",
        DeviceKind.Computer => "Computer",
        DeviceKind.Laptop => "Laptop",
        DeviceKind.Phone => "Phone",
        DeviceKind.Tablet => "Tablet",
        DeviceKind.Media => "TV and media",
        DeviceKind.Speaker => "Speaker",
        DeviceKind.GameConsole => "Game console",
        DeviceKind.Printer => "Printer",
        DeviceKind.Camera => "Camera",
        DeviceKind.SmartHome => "Smart home",
        DeviceKind.Server => "Server or NAS",
        DeviceKind.AccessPoint => "Access point",
        _ => "Unknown",
    };

    void Refresh()
    {
        Kind = customKind ?? GuessKind();
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(CustomKind));
    }

    // Some devices announce a serial number instead of a name, e.g. "A124AF83A926A9A2-00000000A99A4227".
    static bool LooksLikeId(string name)
    {
        string bare = new(name.Where(c => c is not ('-' or '_' or ':' or '.')).ToArray());
        return bare.Length >= 12 && bare.All(Uri.IsHexDigit);
    }

    static string ShortHost(string host)
    {
        // "my-laptop.home.lan" -> "my-laptop". Keep full names that are only an IP-like string.
        int dot = host.IndexOf('.');
        return dot > 0 && !IPAddress.TryParse(host, out _) ? host[..dot] : host;
    }

    static readonly System.Text.RegularExpressions.Regex VendorSuffix = new(
        @"[\s,.]+(co|ltd|inc|corp|corporation|incorporated|limited|gmbh|llc|bv|b\.v|sa|ag|ab|as|oy|pte|plc|kk|" +
        @"trading|systems|technologies|technology|electronics|international|industries|industrial|ind|precision|communications|singapore)\.?$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // "Hon Hai Precision Ind. Co.,Ltd." -> "Hon Hai", "Google, Inc." -> "Google"
    static string ShortVendor(string v)
    {
        string s = v.Trim();
        for (int i = 0; i < 8; i++)
        {
            string next = VendorSuffix.Replace(s, "").TrimEnd(' ', ',', '.');
            if (next == s || next.Length < 2) break;
            s = next;
        }
        return s;
    }

    static readonly (DeviceKind Kind, string[] Words)[] Hints =
    {
        (DeviceKind.Printer, new[] { "printer", "ipp", "pdl-datastream", "brother", "canon", "epson", "kyocera", "lexmark", "xerox", "officejet", "laserjet" }),
        (DeviceKind.Media, new[] { "googlecast", "chromecast", "airplay", "raop", "roku", "bravia", "webos", "tizen", "sonos", "spotify", "appletv", "apple-tv", "shield", "firetv", "fire tv", " tv", "-tv", "television", "speaker", "homepod" }),
        (DeviceKind.Phone, new[] { "iphone", "ipad", "android", "galaxy", "pixel", "oneplus", "xiaomi", "redmi", "huawei", "phone", "apple-mobdev", "companion-link" }),
        (DeviceKind.SmartHome, new[] { "espressif", "esp32", "esp8266", "esp_", "tuya", "shelly", "philips lighting", "signify", "hue", "nest", "ring", "sonoff", "ewelink", "homekit", "hap", "matter", "wiz", "lifx", "ecobee", "tp-link smart", "kasa" }),
        (DeviceKind.Server, new[] { "raspberry", "synology", "qnap", "nas", "server", "unraid", "truenas", "proxmox", "home assistant", "homeassistant" }),
        (DeviceKind.Computer, new[] { "desktop", "laptop", "macbook", "imac", "mac-mini", "workstation", " pc", "-pc", "smb", "rdp", "device-info", "workgroup", "intel corporate", "dell", "lenovo", "asustek", "micro-star", "gigabyte" }),
    };

    DeviceKind GuessKind()
    {
        if (isSelf) return DeviceKind.Computer;
        if (isGateway) return DeviceKind.Router;
        string text = (" " + customName + " " + mdnsName + " " + upnpName + " " + model + " " + netbiosName + " " +
                       hostname + " " + vendor + " " + ServicesText + " ").ToLowerInvariant();
        foreach (var (kind, words) in Hints)
            if (words.Any(w => HasWord(text, w))) return kind;
        return DeviceKind.Unknown;
    }

    // Short words must stand alone: "nas" should match "my-nas" but not "jonas".
    static bool HasWord(string text, string word)
    {
        for (int i = text.IndexOf(word, StringComparison.Ordinal); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.Ordinal))
        {
            int end = i + word.Length;
            bool startsInside = char.IsLetter(word[0]) && i > 0 && char.IsLetter(text[i - 1]);
            bool endsInside = char.IsLetter(word[^1]) && end < text.Length && char.IsLetter(text[end]);
            if (word.Length > 4 || (!startsInside && !endsInside)) return true;
        }
        return false;
    }

    // ---- Latency ----

    long? latency;
    public long? LatencyMs { get => latency; private set { if (Set(ref latency, value)) OnPropertyChanged(nameof(LatencyText)); } }

    public string LatencyText =>
        !isOnline ? "" :
        !respondsToPing ? "no ping" :
        latency == null ? "timeout" :
        latency < 1 ? "<1 ms" : $"{latency} ms";

    IReadOnlyList<double> historyArray = Array.Empty<double>();
    // Recent latencies, oldest first. NaN marks a lost ping.
    public IReadOnlyList<double> History { get => historyArray; private set => Set(ref historyArray, value); }

    public string StatsText
    {
        get
        {
            var ok = history.Where(v => !double.IsNaN(v)).ToList();
            if (ok.Count == 0) return respondsToPing ? "No replies yet" : "Does not answer ping";
            return $"avg {ok.Average():0} ms  ·  min {ok.Min():0} ms  ·  max {ok.Max():0} ms";
        }
    }

    public string LossText => pingsSent == 0 ? "–" : $"{100.0 * pingsLost / pingsSent:0.#} %";

    public void AddSample(long? ms)
    {
        pingsSent++;
        if (ms == null) { pingsLost++; failStreak++; }
        else
        {
            failStreak = 0;
            RespondsToPing = true;
            IsOnline = true;
            LastSeen = DateTime.Now;
        }

        history.Enqueue(ms ?? double.NaN);
        while (history.Count > HistoryLength) history.Dequeue();
        History = history.ToArray();
        LatencyMs = ms;

        // A few lost pings in a row means the device has left (or gone to sleep).
        if (failStreak >= 4) IsOnline = false;

        OnPropertyChanged(nameof(StatsText));
        OnPropertyChanged(nameof(LossText));
    }

    // A scan found the device, but it did not answer ping. If it has stopped answering altogether,
    // stop measuring it. Otherwise the next lost ping would call it offline again after every scan.
    public void FoundWithoutPing()
    {
        if (failStreak < 4) return;
        failStreak = 0;
        RespondsToPing = false;
    }

    public string StatusText =>
        isOnline ? "Online" :
        $"Last seen {Ago(lastSeen)}";

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} h ago";
        if (d.TotalDays < 30) return $"{(int)d.TotalDays} days ago";
        return t.ToString("yyyy-MM-dd");
    }

    public void RefreshStatus() => OnPropertyChanged(nameof(StatusText));

    // ---- Ports ----

    public ObservableCollection<OpenPort> OpenPorts { get; } = new();

    bool isPortScanning;
    public bool IsPortScanning { get => isPortScanning; set => Set(ref isPortScanning, value); }

    string portStatus = "";
    public string PortStatus { get => portStatus; set => Set(ref portStatus, value); }

    string portWarning = "";
    public string PortWarning { get => portWarning; set => Set(ref portWarning, value); }

    // ---- Uptime history ----

    IReadOnlyList<Session> onlineSessions = Array.Empty<Session>();
    public IReadOnlyList<Session> OnlineSessions { get => onlineSessions; private set => Set(ref onlineSessions, value); }

    IReadOnlyList<Session> coverageSessions = Array.Empty<Session>();
    public IReadOnlyList<Session> CoverageSessions { get => coverageSessions; private set => Set(ref coverageSessions, value); }

    int historyVersion;
    public int HistoryVersion { get => historyVersion; private set => Set(ref historyVersion, value); }

    string uptimeDayText = "", uptimeWeekText = "";
    public string UptimeDayText { get => uptimeDayText; private set => Set(ref uptimeDayText, value); }
    public string UptimeWeekText { get => uptimeWeekText; private set => Set(ref uptimeWeekText, value); }

    public void SetHistory(IReadOnlyList<Session> online, IReadOnlyList<Session> coverage)
    {
        OnlineSessions = online;
        CoverageSessions = coverage;
        HistoryVersion++;
        var now = DateTime.Now;
        UptimeDayText = UptimeText(HistoryStore.Uptime(online, coverage, now.AddDays(-1), now));
        UptimeWeekText = UptimeText(HistoryStore.Uptime(online, coverage, now.AddDays(-7), now));
    }

    static string UptimeText(double? share) => share == null ? "No data yet" : $"{share.Value * 100:0.#} % online";

    // ---- Persistence ----

    public KnownDevice ToKnown() => new()
    {
        Key = Key, NetworkId = NetworkId, Ip = Ip, Mac = Mac, CustomName = customName,
        Hostname = hostname, MdnsName = mdnsName, Vendor = vendor, FirstSeen = firstSeen, LastSeen = lastSeen,
        UpnpName = upnpName, Model = model, NetbiosName = netbiosName, Watch = watch, Icon = customKind,
    };

    public static Device FromKnown(KnownDevice k)
    {
        var d = new Device(IPAddress.TryParse(k.Ip, out var ip) ? ip : IPAddress.Any)
        {
            NetworkId = k.NetworkId,
            CustomName = k.CustomName,
            Hostname = k.Hostname,
            MdnsName = k.MdnsName,
            Vendor = k.Vendor,
            UpnpName = k.UpnpName ?? "",
            Model = k.Model ?? "",
            NetbiosName = k.NetbiosName ?? "",
            Watch = k.Watch,
            CustomKind = k.Icon,
            FirstSeen = k.FirstSeen,
            LastSeen = k.LastSeen,
        };
        if (k.Mac != "" && PhysicalAddress.TryParse(k.Mac.Replace(":", "-"), out var mac)) d.Physical = mac;
        return d;
    }
}
