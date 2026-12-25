using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NetworkMonitoring.Core;
using NetworkMonitoring.Models;
using NetworkMonitoring.Services;

namespace NetworkMonitoring.ViewModels;

public sealed record Warning(string Title, string Detail);

public sealed class MainViewModel : ObservableObject
{
    static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(2);
    static readonly TimeSpan TrayPingInterval = TimeSpan.FromSeconds(5);
    static readonly TimeSpan RescanInterval = TimeSpan.FromMinutes(3);
    static readonly IPAddress InternetTarget = IPAddress.Parse("1.1.1.1");

    // Ports that are risky to leave open on a home network, with the reason.
    static readonly Dictionary<int, string> RiskyPorts = new()
    {
        [21] = "FTP sends passwords unencrypted",
        [23] = "Telnet sends passwords unencrypted",
        [3389] = "Remote Desktop is a common target for password guessing",
        [5900] = "VNC often has weak or no passwords",
        [3306] = "a MySQL database is reachable from the network",
        [5432] = "a PostgreSQL database is reachable from the network",
        [1883] = "MQTT without encryption lets anyone on the network read and send smart home messages",
    };

    readonly Dispatcher ui = Application.Current.Dispatcher;
    readonly Dictionary<string, KnownDevice> known; // NetworkId|Key -> device
    readonly AppSettings settings = AppSettings.Load();
    readonly HistoryStore history = new();
    readonly DispatcherTimer pingTimer, rescanTimer, clockTimer, messageTimer, internetTimer;
    CancellationTokenSource? scanCts;
    bool pinging;
    // Every device stopped answering at once: most likely this computer lost its own connection.
    bool linkLost;
    DateTime linkLostSince;
    // The network list is being rebuilt, or the app (not the user) is picking a network.
    bool refreshingNetworks, autoSelecting, pickedByUser;
    // New devices not announced yet. Kept between scans, so a stopped scan does not lose them.
    readonly List<Device> added = new();
    // Watched devices only notify once a full scan of this network has settled who is online.
    bool monitoringReady;
    int clockTicks;
    // Warnings the user has dismissed. They stay quiet until the app restarts.
    readonly HashSet<string> dismissed = new();
    // Limits how many pings are under way at once on networks with hundreds of devices.
    readonly SemaphoreSlim pingSlots = new(64);

    public ObservableCollection<LocalNetwork> Networks { get; } = new();
    public ObservableCollection<Device> Devices { get; } = new();
    public ListCollectionView DevicesView { get; }
    public ObservableCollection<Warning> Warnings { get; } = new();
    public InternetMonitor Internet { get; } = new();

    // Title, text, and the device it is about (if any).
    public event Action<string, string, Device?>? Notify;

    public RelayCommand ScanCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand PortScanCommand { get; }
    public RelayCommand OpenWebCommand { get; }
    public RelayCommand WakeCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand SaveNameCommand { get; }
    public RelayCommand ForgetCommand { get; }
    public RelayCommand DismissNewCommand { get; }
    public RelayCommand ShowNewCommand { get; }
    public RelayCommand DismissWarningsCommand { get; }
    public RelayCommand TraceCommand { get; }
    public RelayCommand TraceInternetCommand { get; }

    public MainViewModel()
    {
        known = DeviceStore.Load()
            .GroupBy(k => k.NetworkId + "|" + k.Key)
            .ToDictionary(g => g.Key, g => g.Last());
        settings.ScannedNetworks ??= known.Values.Select(k => k.NetworkId).ToHashSet();

        DevicesView = (ListCollectionView)CollectionViewSource.GetDefaultView(Devices);
        DevicesView.CustomSort = new DeviceOrder();
        DevicesView.Filter = Matches;
        DevicesView.IsLiveSorting = true;
        DevicesView.LiveSortingProperties.Add(nameof(Device.IsOnline));
        DevicesView.LiveSortingProperties.Add(nameof(Device.SortKey));
        DevicesView.IsLiveFiltering = true;
        DevicesView.LiveFilteringProperties.Add(nameof(Device.IsOnline));
        DevicesView.LiveFilteringProperties.Add(nameof(Device.DisplayName));
        DevicesView.LiveFilteringProperties.Add(nameof(Device.IsNew));

        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => SelectedNetwork != null && !IsScanning);
        CancelCommand = new RelayCommand(() => scanCts?.Cancel(), () => IsScanning);
        ExportCommand = new RelayCommand(Export, () => Devices.Count > 0);
        PortScanCommand = new RelayCommand(() => _ = PortScanAsync(), () => SelectedDevice is { IsPortScanning: false });
        OpenWebCommand = new RelayCommand(p => OpenWeb(p as OpenPort));
        WakeCommand = new RelayCommand(() => _ = WakeAsync(), () => SelectedDevice?.Physical != null && !SelectedDevice.IsSelf);
        CopyCommand = new RelayCommand(p => Copy(p as string));
        SaveNameCommand = new RelayCommand(SaveName, () => SelectedDevice != null);
        ForgetCommand = new RelayCommand(Forget, () => SelectedDevice is { IsOnline: false });
        DismissNewCommand = new RelayCommand(DismissNew);
        ShowNewCommand = new RelayCommand(() => { ShowOnlyNew = true; });
        DismissWarningsCommand = new RelayCommand(() =>
        {
            foreach (var w in Warnings) dismissed.Add(w.Detail);
            Warnings.Clear();
        });
        TraceCommand = new RelayCommand(
            () => { if (selectedDevice != null) TraceWindow.Open(selectedDevice.Address, selectedDevice.DisplayName); },
            () => SelectedDevice is { IsSelf: false });
        TraceInternetCommand = new RelayCommand(() => TraceWindow.Open(InternetTarget, "the internet"));

        pingTimer = new DispatcherTimer { Interval = TrayPingInterval };
        pingTimer.Tick += async (_, _) => await PingAllAsync();
        rescanTimer = new DispatcherTimer { Interval = RescanInterval };
        rescanTimer.Tick += (_, _) => { if (!IsScanning) _ = ScanAsync(quiet: true); };
        clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        clockTimer.Tick += (_, _) => ClockTick();
        messageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        messageTimer.Tick += (_, _) => { messageTimer.Stop(); Message = ""; };
        internetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        internetTimer.Tick += async (_, _) => await InternetTickAsync();

        Internet.Alert += (title, text) => { if (settings.NotifyInternet) Notify?.Invoke(title, text, null); };
        Internet.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(InternetMonitor.Title)) OnPropertyChanged(nameof(TrayText)); };
        Warnings.CollectionChanged += (_, _) => OnPropertyChanged(nameof(WarningCount));

        NetworkChange.NetworkAddressChanged += (_, _) => ui.BeginInvoke(RefreshNetworks);
    }

    public void Start()
    {
        foreach (var k in known.Values) VendorLookup.Remember(k.Mac, k.Vendor);
        RefreshNetworks();
        pingTimer.Start();
        rescanTimer.Start();
        clockTimer.Start();
        internetTimer.Start();
        _ = InternetTickAsync();
    }

    // Live latency needs quick pings, but only while somebody is looking.
    public void WindowShown(bool shown) => pingTimer.Interval = shown ? PingInterval : TrayPingInterval;

    public void Stop()
    {
        scanCts?.Cancel();
        pingTimer.Stop();
        rescanTimer.Stop();
        clockTimer.Stop();
        internetTimer.Stop();
        Internet.Stop();
        Save();
        history.Save();
        settings.Save();
    }

    // ---- Settings ----

    public bool KeepInTray
    {
        get => settings.KeepInTray;
        set { settings.KeepInTray = value; settings.Save(); OnPropertyChanged(); }
    }

    public bool StartWithWindows
    {
        get => Autostart.IsEnabled;
        set { Autostart.Set(value); OnPropertyChanged(); }
    }

    // Reads the autostart value fresh, in case it was changed outside the app.
    public void RefreshAutostart() => OnPropertyChanged(nameof(StartWithWindows));

    public bool NotifyNewDevices
    {
        get => settings.NotifyNewDevices;
        set { settings.NotifyNewDevices = value; settings.Save(); OnPropertyChanged(); }
    }

    public bool NotifyInternet
    {
        get => settings.NotifyInternet;
        set { settings.NotifyInternet = value; settings.Save(); OnPropertyChanged(); }
    }

    public bool NotifyWarnings
    {
        get => settings.NotifyWarnings;
        set { settings.NotifyWarnings = value; settings.Save(); OnPropertyChanged(); }
    }

    // Shown once, the first time the window hides to the tray.
    public bool TrayHintShown
    {
        get => settings.TrayHintShown;
        set { settings.TrayHintShown = value; settings.Save(); }
    }

    public string TrayText => $"Network Monitoring\n{OnlineCount} devices online  ·  Internet: {Internet.Title}";

    // ---- Networks ----

    LocalNetwork? selectedNetwork;
    public LocalNetwork? SelectedNetwork
    {
        get => selectedNetwork;
        set
        {
            // Emptying the list makes the drop-down report "nothing selected". That is not a choice.
            if (refreshingNetworks) return;
            if (value != null && value.Id == selectedNetwork?.Id)
            {
                selectedNetwork = value;
                Internet.Network = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(NetworkText));
                UpdateWifi();
                return;
            }
            Save();
            pickedByUser = !autoSelecting;
            if (!Set(ref selectedNetwork, value)) return;
            Internet.Network = value;
            monitoringReady = false;
            OnPropertyChanged(nameof(NetworkText));
            UpdateWifi();
            LoadKnownDevices();
            if (value != null) _ = ScanAsync();
        }
    }

    public string NetworkText => selectedNetwork == null ? "Not connected to a network" :
        $"{selectedNetwork.Cidr}  ·  {selectedNetwork.HostCount} addresses" +
        (selectedNetwork.Gateway != null ? $"  ·  router {selectedNetwork.Gateway}" : "");

    public bool HasNetworks => Networks.Count > 0;

    void RefreshNetworks()
    {
        var found = LocalNetworks.Detect();
        string? currentId = selectedNetwork?.Id;

        refreshingNetworks = true;
        Networks.Clear();
        foreach (var n in found) Networks.Add(n);
        refreshingNetworks = false;
        OnPropertyChanged(nameof(HasNetworks));

        // Stay on the current network, unless it was only a stand-in (a virtual adapter or one
        // without a router) until the real one came up. The list has the best network first.
        var best = found.FirstOrDefault();
        var current = found.FirstOrDefault(n => n.Id == currentId);
        bool standIn = current != null && !pickedByUser && (current.IsVirtual || current.Gateway == null);
        autoSelecting = true;
        SelectedNetwork = current == null || standIn ? best : current;
        autoSelecting = false;
    }

    void LoadKnownDevices()
    {
        scanCts?.Cancel();
        IsScanning = false;
        Progress = 0;
        ScanText = "";
        linkLost = false;
        added.Clear();
        foreach (var d in Devices) d.PropertyChanged -= DeviceChanged;
        Devices.Clear();
        SelectedDevice = null;
        ShowOnlyNew = false;
        if (selectedNetwork == null) { UpdateCounts(); return; }

        foreach (var k in known.Values.Where(k => k.NetworkId == selectedNetwork.Id))
        {
            var d = Device.FromKnown(k);
            d.IsGateway = selectedNetwork.Gateway != null && d.Address.Equals(selectedNetwork.Gateway);
            Add(d);
        }
        UpdateCounts();
    }

    // ---- Wi-Fi or cable ----

    string connectionTitle = "", connectionDetail = "", connectionExtra = "";
    public string ConnectionTitle { get => connectionTitle; set => Set(ref connectionTitle, value); }
    public string ConnectionDetail { get => connectionDetail; set => Set(ref connectionDetail, value); }
    public string ConnectionExtra { get => connectionExtra; set => Set(ref connectionExtra, value); }

    int signal = -1;
    // Wi-Fi signal quality 0–100, or -1 on a cable.
    public int Signal { get => signal; set { if (Set(ref signal, value)) OnPropertyChanged(nameof(IsWifi)); } }
    public bool IsWifi => signal >= 0;

    async void UpdateWifi()
    {
        var network = selectedNetwork;
        if (network == null)
        {
            ConnectionTitle = "Not connected";
            ConnectionDetail = ConnectionExtra = "";
            Signal = -1;
            return;
        }

        if (!network.IsWireless)
        {
            ConnectionTitle = "Wired";
            ConnectionDetail = network.AdapterName;
            ConnectionExtra = Wifi.Speed(CurrentSpeed(network)) is var s && s != "" ? $"Link speed {s}" : "";
            Signal = -1;
            return;
        }

        var info = await Task.Run(() => Wifi.Read(network.InterfaceId));
        if (selectedNetwork != network) return;
        if (info == null)
        {
            ConnectionTitle = "Wi-Fi";
            ConnectionDetail = network.AdapterName;
            ConnectionExtra = "";
            Signal = -1;
            return;
        }

        ConnectionTitle = info.Ssid == "" ? "Wi-Fi" : info.Ssid;
        var parts = new List<string> { $"Signal {info.Quality} %" + (info.Rssi is int r && r < 0 ? $" ({r} dBm)" : "") };
        if (info.Band != "") parts.Add(info.Band + (info.Channel > 0 ? $", channel {info.Channel}" : ""));
        ConnectionDetail = string.Join("  ·  ", parts);
        var extra = new List<string>();
        if (info.Standard != "") extra.Add(info.Standard);
        if (info.RxMbps > 0 || info.TxMbps > 0) extra.Add($"{Math.Max(info.RxMbps, info.TxMbps)} Mbps link");
        ConnectionExtra = string.Join("  ·  ", extra);
        Signal = info.Quality;
    }

    static long CurrentSpeed(LocalNetwork network)
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id == network.InterfaceId)?.Speed ?? network.Speed;
        }
        catch
        {
            return network.Speed;
        }
    }

    int internetTicks;
    async Task InternetTickAsync()
    {
        await Internet.CheckAsync();
        // Wi-Fi signal moves slowly. Every 15 seconds is plenty.
        if (internetTicks++ % 3 == 0) UpdateWifi();
    }

    // ---- Scanning ----

    bool isScanning;
    public bool IsScanning { get => isScanning; set { if (Set(ref isScanning, value)) CommandManager.InvalidateRequerySuggested(); } }

    double progress;
    public double Progress { get => progress; set => Set(ref progress, value); }

    string scanText = "";
    public string ScanText { get => scanText; set => Set(ref scanText, value); }

    async Task ScanAsync(bool quiet = false)
    {
        var network = selectedNetwork;
        if (network == null) return;

        scanCts?.Cancel();
        var cts = scanCts = new CancellationTokenSource();
        var ct = cts.Token;
        // A newer scan (or a network switch) makes this one stale. Stale scans must not touch the UI state.
        bool Stale() => ct.IsCancellationRequested || scanCts != cts || selectedNetwork?.Id != network.Id;
        // A stopped scan must also release the Scan button and the automatic rescans.
        bool Stopped()
        {
            if (!Stale()) return false;
            if (scanCts == cts) { IsScanning = false; ScanText = "Scan stopped"; }
            return true;
        }

        // Devices count as "new" only once this network has been scanned before.
        bool markNew = settings.ScannedNetworks!.Contains(network.Id) && known.Values.Any(k => k.NetworkId == network.Id);
        var started = DateTime.Now;
        var seen = new HashSet<Device>();

        IsScanning = !quiet;
        Progress = 0;
        ScanText = quiet ? ScanText : $"Scanning {network.HostCount} addresses…";

        var self = AddSelf(network);
        seen.Add(self);

        // The router's MAC address, asked directly before the scan, to check the scan's answers against.
        PhysicalAddress? gatewayMac = network.Gateway != null
            ? await Task.Run(() => Scanner.Arp(network.Gateway, network.Address))
            : null;
        if (Stopped()) return;
        CheckGatewayMac(network, gatewayMac);

        var mdns = NameResolver.MdnsAsync(ct);
        var upnp = Ssdp.DiscoverAsync(network.Address, ct);
        var progressReport = new Progress<double>(p => { if (!quiet) Progress = p; });

        try
        {
            await Scanner.ScanAsync(network, hit =>
            {
                string vendor = VendorLookup.Find(hit.Mac);
                ui.BeginInvoke(() =>
                {
                    if (Stale()) return;
                    var d = Found(network, hit, vendor, markNew, gatewayMac);
                    if (d != null) seen.Add(d);
                });
            }, progressReport, quiet ? 32 : 128, ct);
        }
        catch (OperationCanceledException)
        {
            if (scanCts == cts) { IsScanning = false; ScanText = "Scan stopped"; }
            return;
        }

        // Let the last queued hits land before deciding who is gone.
        await ui.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (Stopped()) return;

        // A scan that found nobody else says something about this computer, not about the devices.
        // Windows remembers addresses for a while, so right after a loss a scan can still "find" devices.
        bool wasLost = linkLost;
        if (seen.Count > 1 && (!wasLost || started - linkLostSince > TimeSpan.FromMinutes(1)))
        {
            linkLost = false;
            foreach (var d in Devices.Where(d => !seen.Contains(d) && d.IsOnline && (wasLost || d.LatencyMs == null)))
                d.IsOnline = false;
        }

        if (!quiet) ScanText = "Looking up names…";
        var names = await mdns;
        var upnpNames = await upnp;
        if (Stopped()) return;
        foreach (var d in Devices)
        {
            if (names.TryGetValue(d.Ip, out var info))
            {
                if (info.Name != "") d.MdnsName = info.Name;
                if (info.Services.Count > 0) d.Services = info.Services;
            }
        }

        foreach (var d in Devices)
        {
            if (!upnpNames.TryGetValue(d.Ip, out var info)) continue;
            if (info.FriendlyName != "") d.UpnpName = info.FriendlyName;
            string model = info.Model;
            if (info.Manufacturer != "" && !model.Contains(info.Manufacturer, StringComparison.OrdinalIgnoreCase))
                model = (info.Manufacturer + " " + model).Trim();
            if (model != "") d.Model = model;
        }

        var lookups = Devices.Where(d => d.IsOnline && !d.IsSelf).Select(async d =>
        {
            var dns = d.Hostname == "" ? NameResolver.ReverseDnsAsync(d.Address) : Task.FromResult("");
            // Computer names rarely change, so background scans only ask devices without one.
            var netbios = quiet && d.NetbiosName != "" ? Task.FromResult("") : NetBios.NameAsync(d.Address, ct);
            await Task.WhenAll(dns, netbios);
            if (dns.Result != "") d.Hostname = dns.Result;
            if (netbios.Result != "") d.NetbiosName = netbios.Result;
        });
        await Task.WhenAll(lookups);
        if (Stopped()) return;

        IsScanning = false;
        Progress = 1;
        ScanText = $"Last scan {DateTime.Now:HH:mm}";
        UpdateCounts();
        MarkHistory();
        Save();
        if (settings.ScannedNetworks.Add(network.Id)) settings.Save();

        if (added.Count > 0 && settings.NotifyNewDevices)
        {
            if (added.Count == 1)
                Notify?.Invoke("New device on your network", $"{added[0].DisplayName}  ({added[0].Ip})", added[0]);
            else
                Notify?.Invoke($"{added.Count} new devices on your network",
                    string.Join(", ", added.Take(4).Select(d => d.DisplayName)) + (added.Count > 4 ? " and more" : ""), null);
        }
        added.Clear();
        monitoringReady = true;
    }

    Device AddSelf(LocalNetwork network)
    {
        var self = Devices.FirstOrDefault(d => d.IsSelf)
            ?? Devices.FirstOrDefault(d => network.Mac != null && d.Physical?.Equals(network.Mac) == true);
        if (self == null)
        {
            self = new Device(network.Address) { NetworkId = network.Id };
            Add(self);
        }
        self.Address = network.Address;
        self.Physical = network.Mac;
        self.IsSelf = true;
        self.Hostname = Environment.MachineName;
        self.Vendor = VendorLookup.Find(network.Mac) is var v && v != "Private address" ? v : "";
        self.IsOnline = true;
        self.LastSeen = DateTime.Now;
        return self;
    }

    Device? Found(LocalNetwork network, ScanHit hit, string vendor, bool markNew, PhysicalAddress? gatewayMac)
    {
        string mac = IpUtil.FormatMac(hit.Mac);
        bool isGateway = network.Gateway != null && hit.Ip.Equals(network.Gateway);

        // Another address answering with the router's MAC. Keep it apart from the router itself.
        if (!isGateway && gatewayMac != null && hit.Mac != null && hit.Mac.Equals(gatewayMac))
        {
            AddWarning("Another address uses the router's MAC address",
                $"{hit.Ip} answers with the router's MAC address ({mac}). This is a typical sign of ARP spoofing, where another " +
                "device pretends to be the router to read your traffic. Some routers do it on purpose for a second address; if yours " +
                "doesn't, find the device and remove it from the network.");
            var twin = Devices.FirstOrDefault(d => d.Ip == hit.Ip.ToString() && d.Mac == "");
            if (twin == null) { twin = new Device(hit.Ip) { NetworkId = network.Id }; Add(twin); }
            twin.IsOnline = true;
            twin.LastSeen = DateTime.Now;
            if (hit.LatencyMs != null) twin.AddSample(hit.LatencyMs);
            return twin;
        }

        var device = (mac != "" ? Devices.FirstOrDefault(d => d.Mac == mac) : null)
            ?? Devices.FirstOrDefault(d => d.Ip == hit.Ip.ToString() && (d.Mac == "" || mac == ""));

        if (device == null)
        {
            device = new Device(hit.Ip) { NetworkId = network.Id, Physical = hit.Mac, IsNew = markNew };
            Add(device);
            if (markNew) added.Add(device);
        }

        device.Address = hit.Ip;
        if (hit.Mac != null) device.Physical = hit.Mac;
        if (vendor != "") device.Vendor = vendor;
        device.IsGateway = isGateway;
        if (hit.LatencyMs == null) device.FoundWithoutPing();
        device.IsOnline = true;
        device.LastSeen = DateTime.Now;
        if (hit.LatencyMs != null) device.AddSample(hit.LatencyMs);
        return device;
    }

    void CheckGatewayMac(LocalNetwork network, PhysicalAddress? mac)
    {
        if (mac == null) return;
        string now = IpUtil.FormatMac(mac);
        if (settings.GatewayMacs.TryGetValue(network.Id, out var before) && before != now)
        {
            AddWarning("The router's MAC address changed",
                $"The router at {network.Gateway} used to have MAC address {before}, now it is {now}. That is expected if you " +
                "replaced or reset the router. If you didn't, another device may be pretending to be the router (ARP spoofing).");
        }
        if (before != now)
        {
            settings.GatewayMacs[network.Id] = now;
            settings.Save();
        }
    }

    public int WarningCount => Warnings.Count;

    void AddWarning(string title, string detail)
    {
        if (dismissed.Contains(detail) || Warnings.Any(w => w.Detail == detail)) return;
        Warnings.Add(new Warning(title, detail));
        if (settings.NotifyWarnings) Notify?.Invoke(title, detail, null);
    }

    void Add(Device d)
    {
        d.PropertyChanged += DeviceChanged;
        Devices.Add(d);
        UpdateCounts();
    }

    void DeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Device.IsOnline) or nameof(Device.IsNew)) UpdateCounts();
        if (e.PropertyName == nameof(Device.IsOnline) && sender is Device { Watch: true } d && monitoringReady)
        {
            if (d.IsOnline) Notify?.Invoke($"{d.DisplayName} is back online", d.Ip, d);
            else Notify?.Invoke($"{d.DisplayName} went offline", $"Last seen {d.LastSeen:HH:mm}", d);
        }
    }

    // ---- Live latency ----

    async Task PingAllAsync()
    {
        if (pinging || selectedNetwork == null) return;
        pinging = true;
        try
        {
            // Online devices that answer ping get a sample every round. Offline ones are pinged too,
            // so they show up again as soon as they come back.
            var targets = Devices.Where(d => d.RespondsToPing || !d.IsOnline).ToList();
            var results = await Task.WhenAll(targets.Select(PingAsync));

            // When all devices go silent in the same round, this computer (or the router) is cut off.
            // Then nothing is known about the others, so don't call them offline.
            // It stays that way until somebody answers, or a scan shows that the connection works.
            var others = Enumerable.Range(0, targets.Count).Where(i => !targets[i].IsSelf).ToList();
            if (others.Any(i => results[i] != null)) linkLost = false;
            else if (!linkLost && others.Count(i => targets[i].IsOnline) >= 2)
            {
                linkLost = true;
                linkLostSince = DateTime.Now;
            }

            for (int i = 0; i < targets.Count; i++)
            {
                var d = targets[i];
                if (linkLost && !d.IsSelf && !d.IsGateway) continue;
                if (!d.IsOnline && results[i] != null && !await IsStillAsync(d)) continue;
                if (d.IsOnline || results[i] != null) d.AddSample(results[i]);
            }
        }
        finally
        {
            pinging = false;
        }
    }

    async Task<long?> PingAsync(Device d)
    {
        await pingSlots.WaitAsync();
        try { return await Scanner.PingAsync(d.Address, 1000); }
        finally { pingSlots.Release(); }
    }

    // The router may have given an offline device's address to another one. Check who answers.
    async Task<bool> IsStillAsync(Device d)
    {
        if (d.Physical == null || selectedNetwork is not { } network) return true;
        var mac = await Task.Run(() => Scanner.Arp(d.Address, network.Address));
        return mac == null || mac.Equals(d.Physical);
    }

    // ---- Uptime history ----

    void ClockTick()
    {
        foreach (var d in Devices) d.RefreshStatus();
        MarkHistory();
        // Write to disk every 5 minutes.
        if (++clockTicks % 10 == 0) history.Save();
    }

    void MarkHistory()
    {
        if (selectedNetwork == null || linkLost) return;
        var now = DateTime.Now;
        history.Mark(HistoryStore.CoverageKey(selectedNetwork.Id), now);
        foreach (var d in Devices.Where(d => d.IsOnline && d.Mac != ""))
            history.Mark(d.NetworkId + "|" + d.Key, now);
        if (selectedDevice != null) LoadHistory(selectedDevice);
    }

    void LoadHistory(Device d)
    {
        if (selectedNetwork == null) return;
        d.SetHistory(history.Get(d.NetworkId + "|" + d.Key), history.Get(HistoryStore.CoverageKey(selectedNetwork.Id)));
    }

    // ---- List, search and counts ----

    string search = "";
    public string Search { get => search; set { if (Set(ref search, value)) DevicesView.Refresh(); } }

    bool showOffline = true;
    public bool ShowOffline { get => showOffline; set { if (Set(ref showOffline, value)) DevicesView.Refresh(); } }

    bool showOnlyNew;
    public bool ShowOnlyNew { get => showOnlyNew; set { if (Set(ref showOnlyNew, value)) DevicesView.Refresh(); } }

    bool Matches(object o)
    {
        var d = (Device)o;
        if (showOnlyNew && !d.IsNew) return false;
        if (!showOffline && !d.IsOnline) return false;
        if (search == "") return true;
        return new[] { d.DisplayName, d.Ip, d.Mac, d.Vendor, d.Hostname, d.MdnsName, d.UpnpName, d.Model, d.NetbiosName, d.ServicesText }
            .Any(s => s.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    int onlineCount, totalCount, newCount;
    public int OnlineCount { get => onlineCount; set { if (Set(ref onlineCount, value)) OnPropertyChanged(nameof(TrayText)); } }
    public int TotalCount { get => totalCount; set => Set(ref totalCount, value); }
    public int NewCount { get => newCount; set { if (Set(ref newCount, value)) OnPropertyChanged(nameof(NewText)); } }

    public string NewText => newCount == 1 ? "1 new device joined the network" : $"{newCount} new devices joined the network";

    void UpdateCounts()
    {
        OnlineCount = Devices.Count(d => d.IsOnline);
        TotalCount = Devices.Count;
        NewCount = Devices.Count(d => d.IsNew);
        if (newCount == 0 && showOnlyNew) ShowOnlyNew = false;
    }

    void DismissNew()
    {
        foreach (var d in Devices) d.IsNew = false;
        ShowOnlyNew = false;
    }

    // ---- Selected device ----

    Device? selectedDevice;
    public Device? SelectedDevice
    {
        get => selectedDevice;
        set
        {
            if (!Set(ref selectedDevice, value)) return;
            EditName = value?.CustomName ?? "";
            OnPropertyChanged(nameof(HasSelection));
            // While only new devices are shown, clearing the mark would make the clicked one vanish.
            if (value is { IsNew: true } && !showOnlyNew) value.IsNew = false;
            if (value != null) LoadHistory(value);
        }
    }
    public bool HasSelection => selectedDevice != null;

    // Finds a device again from a notification, which may refer to an older object.
    public void Select(Device? d)
    {
        if (d == null) return;
        SelectedDevice = Devices.Contains(d) ? d : Devices.FirstOrDefault(x => x.Key == d.Key);
    }

    string editName = "";
    public string EditName { get => editName; set => Set(ref editName, value); }

    void SaveName()
    {
        if (selectedDevice == null) return;
        selectedDevice.CustomName = editName;
        EditName = selectedDevice.CustomName;
        Save();
        Show(editName == "" ? "Name cleared" : "Name saved");
    }

    public void SetIcon(DeviceKind? kind)
    {
        var d = selectedDevice;
        if (d == null) return;
        d.CustomKind = kind;
        Save();
    }

    // Saves right away when the watch box is ticked.
    public void SaveWatch()
    {
        Save();
        if (selectedDevice != null)
            Show(selectedDevice.Watch ? $"You'll be notified when {selectedDevice.DisplayName} goes offline or comes back" : "Stopped watching");
    }

    void Forget()
    {
        var d = selectedDevice;
        if (d == null || d.IsOnline) return;
        known.Remove(d.NetworkId + "|" + d.Key);
        history.Remove(d.NetworkId + "|" + d.Key);
        d.PropertyChanged -= DeviceChanged;
        Devices.Remove(d);
        SelectedDevice = null;
        UpdateCounts();
        Save();
    }

    async Task PortScanAsync()
    {
        var d = selectedDevice;
        if (d == null) return;
        d.IsPortScanning = true;
        d.PortStatus = "Checking common ports…";
        d.PortWarning = "";
        d.OpenPorts.Clear();
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var open = await PortScanner.ScanAsync(d.Address, CancellationToken.None);
            foreach (var p in open) d.OpenPorts.Add(p);
            d.PortStatus = open.Count == 0 ? "No common ports are open" : "";
            var risky = open.Where(p => RiskyPorts.ContainsKey(p.Port)).ToList();
            d.PortWarning = risky.Count == 0 ? "" :
                string.Join("\n", risky.Select(p => $"Port {p.Port} ({p.Name}): {RiskyPorts[p.Port]}.")) +
                "\nTurn it off if you don't use it, and never forward it to the internet in the router.";
        }
        finally
        {
            d.IsPortScanning = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    void OpenWeb(OpenPort? port)
    {
        if (port == null || selectedDevice == null) return;
        try { Process.Start(new ProcessStartInfo(port.UrlFor(selectedDevice.Ip)) { UseShellExecute = true }); }
        catch { Show("Could not open the browser"); }
    }

    async Task WakeAsync()
    {
        var d = selectedDevice;
        if (d?.Physical == null || selectedNetwork == null) return;
        try
        {
            await WakeOnLan.SendAsync(d.Physical, selectedNetwork);
            Show($"Wake-on-LAN packet sent to {d.DisplayName}");
        }
        catch
        {
            Show("Could not send the Wake-on-LAN packet");
        }
    }

    void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        CopyText.Copy(text);
    }

    // ---- Export and saving ----

    void Export()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "CSV file (*.csv)|*.csv",
            FileName = $"devices-{DateTime.Now:yyyy-MM-dd}.csv",
        };
        if (dialog.ShowDialog() != true) return;

        // Names come from other devices. A leading apostrophe keeps Excel from running one as a formula.
        static string Cell(string s) =>
            "\"" + (s.TrimStart() is { Length: > 0 } t && "=+-@".Contains(t[0]) ? "'" : "") + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine("Name,IP,MAC,Vendor,Model,Hostname,mDNS name,UPnP name,NetBIOS name,Services,Online,Latency (ms),Packet loss,First seen,Last seen");
        foreach (var d in Devices.OrderBy(d => d.SortKey))
        {
            sb.AppendLine(string.Join(",", new[]
            {
                Cell(d.DisplayName), Cell(d.Ip), Cell(d.Mac), Cell(d.Vendor), Cell(d.Model), Cell(d.Hostname), Cell(d.MdnsName),
                Cell(d.UpnpName), Cell(d.NetbiosName), Cell(d.ServicesText), d.IsOnline ? "yes" : "no", d.LatencyMs?.ToString() ?? "",
                Cell(d.LossText), Cell(d.FirstSeen.ToString("yyyy-MM-dd HH:mm")), Cell(d.LastSeen.ToString("yyyy-MM-dd HH:mm")),
            }));
        }
        try
        {
            File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(true));
            Show("Exported " + Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            Show("Export failed: " + ex.Message);
        }
    }

    void Save()
    {
        if (selectedNetwork == null) return;
        foreach (var d in Devices)
        {
            d.NetworkId = selectedNetwork.Id;
            // An IP-only key would mix up devices when DHCP hands the address to someone else.
            if (d.Mac == "") continue;
            known[d.NetworkId + "|" + d.Key] = d.ToKnown();
        }
        DeviceStore.Save(known.Values);
    }

    // ---- Short messages at the bottom of the window ----

    string message = "";
    public string Message { get => message; set => Set(ref message, value); }

    void Show(string text)
    {
        Message = text;
        messageTimer.Stop();
        messageTimer.Start();
    }

    // Online first, then by IP address.
    sealed class DeviceOrder : IComparer
    {
        public int Compare(object? x, object? y)
        {
            var a = (Device)x!;
            var b = (Device)y!;
            int c = b.IsOnline.CompareTo(a.IsOnline);
            return c != 0 ? c : a.SortKey.CompareTo(b.SortKey);
        }
    }
}
