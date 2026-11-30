using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NetworkMonitoring.ViewModels;

namespace NetworkMonitoring;

public partial class MainWindow : Window
{
    readonly MainViewModel vm = new();
    readonly TrayIcon tray = new();
    bool exiting;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = vm;

        tray.OpenRequested += ShowFromTray;
        tray.ScanRequested += () => { if (vm.ScanCommand.CanExecute(null)) vm.ScanCommand.Execute(null); };
        tray.ExitRequested += ExitApp;
        tray.BalloonClicked += d => { ShowFromTray(); vm.Select(d); };

        vm.Notify += (title, text, device) => tray.Notify(title, text, device);
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.TrayText)) tray.Text = vm.TrayText; };
        tray.Text = vm.TrayText;

        Closing += Window_Closing;
    }

    public void StartMonitoring() => vm.Start();

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void ExitApp()
    {
        if (exiting) return;
        exiting = true;
        vm.Stop();
        tray.Dispose();
        Close();
        Application.Current.Shutdown();
    }

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (exiting) return;
        if (vm.KeepInTray)
        {
            // Keep watching from the tray.
            e.Cancel = true;
            Hide();
            if (!vm.TrayHintShown)
            {
                vm.TrayHintShown = true;
                tray.Notify("Still watching your network", "Network Monitoring keeps running here. Right-click the icon to exit.", null);
            }
            return;
        }
        exiting = true;
        vm.Stop();
        tray.Dispose();
        Application.Current.Shutdown();
    }

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var menu = button.ContextMenu!;
        menu.DataContext = vm;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        vm.RefreshAutostart();
        menu.IsOpen = true;
    }

    void Watch_Click(object sender, RoutedEventArgs e) => vm.SaveWatch();

    void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && vm.SaveNameCommand.CanExecute(null)) vm.SaveNameCommand.Execute(null);
    }

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && vm.ScanCommand.CanExecute(null)) vm.ScanCommand.Execute(null);
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); }
    }
}
