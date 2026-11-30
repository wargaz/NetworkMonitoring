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

public sealed class MainViewModel : ObservableObject
{
    static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(2);
    static readonly TimeSpan RescanInterval = TimeSpan.FromMinutes(3);

    readonly Dispatcher ui = Application.Current.Dispatcher;
    readonly Dictionary<string, KnownDevice> known; // NetworkId|Key -> device
    readonly DispatcherTimer pingTimer, rescanTimer, clockTimer, messageTimer;
    CancellationTokenSource? scanCts;
    bool pinging;

    public ObservableCollection<LocalNetwork> Networks { get; } = new();
    public ObservableCollection<Device> Devices { get; } = new();
    public ListCollectionView DevicesView { get; }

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

    public MainViewModel()
    {
        known = DeviceStore.Load()
            .GroupBy(k => k.NetworkId + "|" + k.Key)
            .ToDictionary(g => g.Key, g => g.Last());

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

        pingTimer = new DispatcherTimer { Interval = PingInterval };
        pingTimer.Tick += async (_, _) => await PingAllAsync();
        rescanTimer = new DispatcherTimer { Interval = RescanInterval };
        rescanTimer.Tick += (_, _) => { if (!IsScanning) _ = ScanAsync(quiet: true); };
        clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        clockTimer.Tick += (_, _) => { foreach (var d in Devices) d.RefreshStatus(); };
        messageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        messageTimer.Tick += (_, _) => { messageTimer.Stop(); Message = ""; };

        NetworkChange.NetworkAddressChanged += (_, _) => ui.BeginInvoke(RefreshNetworks);
    }

    public void Start()
    {
        VendorLookup.Preload();
        RefreshNetworks();
        pingTimer.Start();
        rescanTimer.Start();
        clockTimer.Start();
    }

    public void Stop()
    {
        scanCts?.Cancel();
        pingTimer.Stop();
        rescanTimer.Stop();
        Save();
    }

    // ---- Networks ----

    LocalNetwork? selectedNetwork;
    public LocalNetwork? SelectedNetwork
    {
        get => selectedNetwork;
        set
        {
            if (value != null && value.Id == selectedNetwork?.Id) { selectedNetwork = value; OnPropertyChanged(); OnPropertyChanged(nameof(NetworkText)); return; }
            Save();
            if (!Set(ref selectedNetwork, value)) return;
            OnPropertyChanged(nameof(NetworkText));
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

        Networks.Clear();
        foreach (var n in found) Networks.Add(n);
        OnPropertyChanged(nameof(HasNetworks));

        SelectedNetwork = found.FirstOrDefault(n => n.Id == currentId) ?? found.FirstOrDefault();
    }

    void LoadKnownDevices()
    {
        scanCts?.Cancel();
        IsScanning = false;
        Progress = 0;
        ScanText = "";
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
        bool Stale() => ct.IsCancellationRequested || scanCts != cts || selectedNetwork != network;

        // Devices count as "new" only once this network has been scanned before.
        bool markNew = known.Values.Any(k => k.NetworkId == network.Id);
        var seen = new HashSet<Device>();

        IsScanning = !quiet;
        Progress = 0;
        ScanText = quiet ? ScanText : $"Scanning {network.HostCount} addresses…";

        var self = AddSelf(network);
        seen.Add(self);

        var mdns = NameResolver.MdnsAsync(ct);
        var progressReport = new Progress<double>(p => { if (!quiet) Progress = p; });

        try
        {
            await Scanner.ScanAsync(network, hit =>
            {
                string vendor = VendorLookup.Find(hit.Mac);
                ui.BeginInvoke(() =>
                {
                    if (Stale()) return;
                    seen.Add(Found(network, hit, vendor, markNew));
                });
            }, progressReport, ct);
        }
        catch (OperationCanceledException)
        {
            if (scanCts == cts) { IsScanning = false; ScanText = "Scan stopped"; }
            return;
        }

        // Let the last queued hits land before deciding who is gone.
        await ui.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (Stale()) return;

        foreach (var d in Devices.Where(d => !seen.Contains(d) && d.IsOnline && d.LatencyMs == null))
            d.IsOnline = false;

        if (!quiet) ScanText = "Looking up names…";
        var names = await mdns;
        foreach (var d in Devices)
        {
            if (names.TryGetValue(d.Ip, out var info))
            {
                if (info.Name != "") d.MdnsName = info.Name;
                if (info.Services.Count > 0) d.Services = info.Services;
            }
        }

        var lookups = Devices.Where(d => d.IsOnline && d.Hostname == "" && !d.IsSelf)
            .Select(async d => { var name = await NameResolver.ReverseDnsAsync(d.Address); if (name != "") d.Hostname = name; });
        await Task.WhenAll(lookups);
        if (Stale()) return;

        IsScanning = false;
        Progress = 1;
        ScanText = $"Last scan {DateTime.Now:HH:mm}";
        UpdateCounts();
        Save();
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

    Device Found(LocalNetwork network, ScanHit hit, string vendor, bool markNew)
    {
        string mac = IpUtil.FormatMac(hit.Mac);
        var device = (mac != "" ? Devices.FirstOrDefault(d => d.Mac == mac) : null)
            ?? Devices.FirstOrDefault(d => d.Ip == hit.Ip.ToString() && (d.Mac == "" || mac == ""));

        if (device == null)
        {
            device = new Device(hit.Ip) { NetworkId = network.Id, Physical = hit.Mac, IsNew = markNew };
            Add(device);
        }

        device.Address = hit.Ip;
        if (hit.Mac != null) device.Physical = hit.Mac;
        if (vendor != "") device.Vendor = vendor;
        device.IsGateway = network.Gateway != null && hit.Ip.Equals(network.Gateway);
        device.IsOnline = true;
        device.LastSeen = DateTime.Now;
        if (hit.LatencyMs != null) device.AddSample(hit.LatencyMs);
        return device;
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
            var results = await Task.WhenAll(targets.Select(d => Scanner.PingAsync(d.Address, 1000)));
            for (int i = 0; i < targets.Count; i++)
            {
                var d = targets[i];
                if (d.IsOnline || results[i] != null) d.AddSample(results[i]);
            }
        }
        finally
        {
            pinging = false;
        }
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
        return new[] { d.DisplayName, d.Ip, d.Mac, d.Vendor, d.Hostname, d.MdnsName, d.ServicesText }
            .Any(s => s.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    int onlineCount, totalCount, newCount;
    public int OnlineCount { get => onlineCount; set => Set(ref onlineCount, value); }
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
            if (value is { IsNew: true }) value.IsNew = false;
        }
    }
    public bool HasSelection => selectedDevice != null;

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

    void Forget()
    {
        var d = selectedDevice;
        if (d == null || d.IsOnline) return;
        known.Remove(d.NetworkId + "|" + d.Key);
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
        d.OpenPorts.Clear();
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var open = await PortScanner.ScanAsync(d.Address, CancellationToken.None);
            foreach (var p in open) d.OpenPorts.Add(p);
            d.PortStatus = open.Count == 0 ? "No common ports are open" : "";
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
        try { Clipboard.SetText(text); Show($"Copied {text}"); }
        catch { Show("Could not copy to the clipboard"); }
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

        static string Cell(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine("Name,IP,MAC,Vendor,Hostname,mDNS name,Services,Online,Latency (ms),Packet loss,First seen,Last seen");
        foreach (var d in Devices.OrderBy(d => d.SortKey))
        {
            sb.AppendLine(string.Join(",", new[]
            {
                Cell(d.DisplayName), Cell(d.Ip), Cell(d.Mac), Cell(d.Vendor), Cell(d.Hostname), Cell(d.MdnsName),
                Cell(d.ServicesText), d.IsOnline ? "yes" : "no", d.LatencyMs?.ToString() ?? "", Cell(d.LossText),
                Cell(d.FirstSeen.ToString("yyyy-MM-dd HH:mm")), Cell(d.LastSeen.ToString("yyyy-MM-dd HH:mm")),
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
