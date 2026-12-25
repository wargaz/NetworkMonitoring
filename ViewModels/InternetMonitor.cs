using System.IO;
using System.Net;
using NetworkMonitoring.Core;
using NetworkMonitoring.Services;

namespace NetworkMonitoring.ViewModels;

public enum InternetState { Checking, Good, Slow, DnsProblem, NoInternet, NoRouter, Offline }

public sealed class Outage
{
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }
    public string Cause { get; set; } = "";
}

// Checks every few seconds whether the internet works, and if not, where it breaks:
// at the router, at the internet provider, or only DNS (names don't resolve).
public sealed class InternetMonitor : ObservableObject
{
    const int HistoryLength = 60;
    static readonly IPAddress Cloudflare = IPAddress.Parse("1.1.1.1");
    static readonly IPAddress Google = IPAddress.Parse("8.8.8.8");
    static readonly string FilePath = Path.Combine(AppSettings.Folder, "outages.json");

    readonly Queue<double> history = new();
    readonly List<Outage> outages;
    int badStreak;
    DateTime lastCheck, settledAt;
    bool checking;
    // The router that has answered a ping. Some never do, and then silence means nothing.
    IPAddress? answeringRouter;

    public event Action<string, string>? Alert;

    public InternetMonitor()
    {
        outages = JsonFile.Read<List<Outage>>(FilePath) ?? new();
        // An outage still open from last time ended when the app stopped watching.
        foreach (var o in outages.Where(o => o.End == null)) o.End = o.Start;
        outages.RemoveAll(o => o.Start < DateTime.Now.AddDays(-30));
        UpdateOutageText();
    }

    public LocalNetwork? Network { get; set; }

    InternetState state = InternetState.Checking;
    public InternetState State
    {
        get => state;
        private set
        {
            if (!Set(ref state, value)) return;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Level));
        }
    }

    // 0 = fine, 1 = worth a look, 2 = broken.
    public int Level => state switch
    {
        InternetState.Good or InternetState.Checking => 0,
        InternetState.Slow => 1,
        _ => 2,
    };

    public string Title => state switch
    {
        InternetState.Checking => "Checking…",
        InternetState.Good => "Connected",
        InternetState.Slow => "Slow connection",
        InternetState.DnsProblem => "DNS problem",
        InternetState.NoInternet => "No internet",
        InternetState.NoRouter => "Router not answering",
        _ => "Not connected",
    };

    string detail = "";
    public string Detail { get => detail; private set => Set(ref detail, value); }

    IReadOnlyList<double> historyArray = Array.Empty<double>();
    public IReadOnlyList<double> History { get => historyArray; private set => Set(ref historyArray, value); }

    string outageText = "";
    public string OutageText { get => outageText; private set => Set(ref outageText, value); }

    string outageList = "";
    public string OutageList { get => outageList; private set => Set(ref outageList, value); }

    public bool IsDown => outages.Count > 0 && outages[^1].End == null;

    public async Task CheckAsync()
    {
        if (checking) return;
        checking = true;
        try
        {
            var now = DateTime.Now;
            // Right after start, sleep or hibernation the network needs a moment. Failed checks say
            // nothing about the line yet, and the time asleep is not part of an outage.
            if (now - lastCheck > TimeSpan.FromSeconds(30))
            {
                badStreak = 0;
                settledAt = now.AddSeconds(30);
                if (IsDown)
                {
                    outages[^1].End = lastCheck > outages[^1].Start ? lastCheck : outages[^1].Start;
                    Save();
                }
            }
            lastCheck = now;

            var network = Network;
            if (network == null)
            {
                Record(null, InternetState.Offline, "This computer is not connected to a network");
                return;
            }

            var gateway = network.Gateway;
            var routerPing = gateway != null ? Scanner.PingAsync(gateway, 1000) : Task.FromResult<long?>(null);
            var cloudflare = Scanner.PingAsync(Cloudflare, 1500);
            var google = Scanner.PingAsync(Google, 1500);
            var dnsServer = network.Dns ?? gateway;
            var dns = dnsServer != null ? DnsProbe.QueryAsync(dnsServer, 2000, CancellationToken.None) : Task.FromResult<long?>(null);
            await Task.WhenAll(routerPing, cloudflare, google, dns);

            long? router = routerPing.Result;
            long? internet = new[] { cloudflare.Result, google.Result }.Where(v => v != null).Min();

            if (router != null) answeringRouter = gateway;

            if (internet == null)
            {
                if (gateway != null && router == null && gateway.Equals(answeringRouter))
                    Record(null, InternetState.NoRouter, "The router does not answer. Check the cable or Wi-Fi, or restart the router.");
                else if (router == null)
                    Record(null, InternetState.NoInternet, "Nothing on the internet answers, and neither does a router. It can be the network here or the internet provider.");
                else
                    Record(null, InternetState.NoInternet, "The router answers, but nothing beyond it. Likely a problem at your internet provider.");
                return;
            }

            if (dnsServer != null && dns.Result == null)
            {
                Record(internet, InternetState.DnsProblem, $"The internet answers, but the DNS server {dnsServer} does not. Web addresses won't load.");
                return;
            }

            var parts = new List<string> { $"{internet} ms to the internet" };
            if (router != null) parts.Add($"{router} ms to the router");
            if (dns.Result != null) parts.Add($"DNS {dns.Result} ms");
            string text = string.Join("  ·  ", parts);

            double loss = Loss();
            if (internet > 150 || loss > 0.2)
                Record(internet, InternetState.Slow, (loss > 0.2 ? $"{loss:P0} of checks lost  ·  " : "") + text);
            else
                Record(internet, InternetState.Good, text);
        }
        finally
        {
            checking = false;
        }
    }

    // An outage still open when the app closes ends there, as nobody watches after that.
    public void Stop()
    {
        if (!IsDown) return;
        outages[^1].End = DateTime.Now;
        Save();
    }

    double Loss()
    {
        var recent = history.TakeLast(12).ToList();
        return recent.Count == 0 ? 0 : recent.Count(double.IsNaN) / (double)recent.Count;
    }

    void Record(long? ms, InternetState newState, string text)
    {
        // Without a network nothing was checked, so it does not count as a lost check.
        if (newState != InternetState.Offline) history.Enqueue(ms ?? double.NaN);
        while (history.Count > HistoryLength) history.Dequeue();
        History = history.ToArray();

        bool bad = newState is InternetState.NoInternet or InternetState.NoRouter or InternetState.DnsProblem;
        badStreak = bad ? badStreak + 1 : 0;

        // One failed check can be a lost packet. Two in a row (10 seconds) is an outage.
        if (bad && badStreak >= 2 && !IsDown && DateTime.Now >= settledAt)
        {
            outages.Add(new Outage { Start = DateTime.Now.AddSeconds(-5), Cause = Title_(newState) });
            Save();
            Alert?.Invoke("Internet is down", text);
        }
        else if (!bad && newState != InternetState.Offline && IsDown)
        {
            var o = outages[^1];
            o.End = DateTime.Now;
            Save();
            Alert?.Invoke("Internet is back", $"It was down for {Duration(o.End.Value - o.Start)} ({o.Cause.ToLowerInvariant()}).");
        }

        // Ignore a single blip in the card too, so it does not flicker.
        if (!bad || badStreak >= 2)
        {
            State = newState;
            Detail = text;
        }
        UpdateOutageText();
    }

    static string Title_(InternetState s) => s switch
    {
        InternetState.NoRouter => "Router not answering",
        InternetState.DnsProblem => "DNS problem",
        _ => "No internet",
    };

    void Save()
    {
        outages.RemoveAll(o => o.Start < DateTime.Now.AddDays(-30));
        JsonFile.Write(FilePath, outages);
    }

    void UpdateOutageText()
    {
        var since = DateTime.Now.AddHours(-24);
        var recent = outages.Where(o => (o.End ?? DateTime.Now) > since).ToList();
        if (IsDown)
            OutageText = $"Down since {outages[^1].Start:HH:mm}";
        else if (recent.Count == 0)
            OutageText = "No outages in the last 24 h";
        else
        {
            var last = recent[^1];
            OutageText = $"{recent.Count} outage{(recent.Count == 1 ? "" : "s")} in the last 24 h  ·  last at {last.Start:HH:mm}, lasted {Duration((last.End ?? DateTime.Now) - last.Start)}";
        }

        var list = outages.TakeLast(10).Reverse()
            .Select(o => $"{o.Start:yyyy-MM-dd HH:mm}   {Duration((o.End ?? DateTime.Now) - o.Start),-8}  {o.Cause}");
        OutageList = outages.Count == 0 ? "No outages recorded in the last 30 days" : "Latest outages\n" + string.Join("\n", list);
    }

    public static string Duration(TimeSpan t) =>
        t.TotalMinutes < 1 ? $"{Math.Max(1, (int)t.TotalSeconds)} s" :
        t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min" :
        $"{(int)t.TotalHours} h {t.Minutes} min";
}
