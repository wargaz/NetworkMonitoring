using System.Collections.ObjectModel;
using System.Net;
using System.Windows;
using NetworkMonitoring.Services;

namespace NetworkMonitoring;

public partial class TraceWindow : Window
{
    readonly IPAddress target;
    readonly ObservableCollection<Hop> hops = new();
    CancellationTokenSource? cts;

    TraceWindow(IPAddress target, string name)
    {
        InitializeComponent();
        this.target = target;
        Heading.Text = name == target.ToString() ? $"Route to {target}" : $"Route to {name}  ({target})";
        Hops.ItemsSource = hops;
        Loaded += (_, _) => _ = RunAsync();
        Closed += (_, _) => cts?.Cancel();
    }

    public static void Open(IPAddress target, string name)
    {
        var window = new TraceWindow(target, name);
        if (Application.Current.MainWindow is { IsVisible: true } main && main != window) window.Owner = main;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.Show();
    }

    async Task RunAsync()
    {
        cts?.Cancel();
        var local = cts = new CancellationTokenSource();
        hops.Clear();
        Busy.Visibility = Visibility.Visible;
        Again.IsEnabled = false;
        Status.Text = "Tracing…";
        try
        {
            await Traceroute.RunAsync(target, hops.Add, local.Token);
            if (local.IsCancellationRequested) return;
            bool reached = hops.Count > 0 && hops[^1].Address == target.ToString();
            Status.Text = reached
                ? $"Reached in {hops.Count} hop{(hops.Count == 1 ? "" : "s")}"
                : "Did not reach the target within 30 hops";
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (cts == local)
            {
                Busy.Visibility = Visibility.Collapsed;
                Again.IsEnabled = true;
            }
        }
    }

    void Again_Click(object sender, RoutedEventArgs e) => _ = RunAsync();
}
