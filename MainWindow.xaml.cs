using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using NetworkMonitoring.Models;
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
        // With large display scaling the normal size can be bigger than the screen.
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        DataContext = vm;

        tray.OpenRequested += ShowFromTray;
        tray.ScanRequested += () => { if (vm.ScanCommand.CanExecute(null)) vm.ScanCommand.Execute(null); };
        tray.ExitRequested += ExitApp;
        tray.BalloonClicked += d => { ShowFromTray(); vm.Select(d); };

        vm.Notify += (title, text, device) => tray.Notify(title, text, device);
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.TrayText)) tray.Text = vm.TrayText; };
        tray.Text = vm.TrayText;

        Closing += Window_Closing;
        IsVisibleChanged += (_, _) => vm.WindowShown(IsVisible);
    }

    // The close button already hides the window in the tray, so minimize and maximize are removed.
    // ResizeMode can't be used for this, because it would also stop the window from being resized.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        const int GWL_STYLE = -16, WS_MINIMIZEBOX = 0x20000, WS_MAXIMIZEBOX = 0x10000;
        var handle = new WindowInteropHelper(this).Handle;
        SetWindowLong(handle, GWL_STYLE, GetWindowLong(handle, GWL_STYLE) & ~(WS_MINIMIZEBOX | WS_MAXIMIZEBOX));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetWindowLong(IntPtr window, int index, int value);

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
            Dispatcher.BeginInvoke(Services.Memory.Trim, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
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

    // The order the icons are offered in when you click the device's icon.
    static readonly DeviceKind[] IconChoices =
    [
        DeviceKind.Computer, DeviceKind.Laptop, DeviceKind.Phone, DeviceKind.Tablet,
        DeviceKind.Media, DeviceKind.Speaker, DeviceKind.GameConsole, DeviceKind.Printer,
        DeviceKind.Camera, DeviceKind.SmartHome, DeviceKind.Server, DeviceKind.Router,
        DeviceKind.AccessPoint, DeviceKind.Unknown,
    ];

    void DeviceIcon_Click(object sender, RoutedEventArgs e)
    {
        var device = vm.SelectedDevice;
        if (device == null) return;

        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var kind in IconChoices)
        {
            var item = new MenuItem
            {
                Header = Device.LabelFor(kind),
                Icon = new TextBlock { Text = Device.GlyphFor(kind), Style = (Style)FindResource("Icon"), FontSize = 16 },
                IsChecked = device.CustomKind == kind,
            };
            item.Click += (_, _) => vm.SetIcon(kind);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var auto = new MenuItem
        {
            Header = $"Automatic ({Device.LabelFor(device.GuessedKind)})",
            IsChecked = device.CustomKind == null,
        };
        auto.Click += (_, _) => vm.SetIcon(null);
        menu.Items.Add(auto);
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
