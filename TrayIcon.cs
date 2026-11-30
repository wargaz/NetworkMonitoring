using NetworkMonitoring.Models;
using Forms = System.Windows.Forms;

namespace NetworkMonitoring;

// The icon next to the clock. WPF has none of its own, so this borrows the one from Windows Forms.
sealed class TrayIcon : IDisposable
{
    readonly Forms.NotifyIcon icon;
    Device? balloonDevice;

    public event Action? OpenRequested;
    public event Action? ScanRequested;
    public event Action? ExitRequested;
    public event Action<Device?>? BalloonClicked;

    public TrayIcon()
    {
        var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/network_icon.ico")).Stream;
        var menu = new Forms.ContextMenuStrip();
        var open = menu.Items.Add("Open", null, (_, _) => OpenRequested?.Invoke());
        open.Font = new System.Drawing.Font(open.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add("Scan now", null, (_, _) => ScanRequested?.Invoke());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitRequested?.Invoke());

        icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
            Text = "Network Monitoring",
            ContextMenuStrip = menu,
            Visible = true,
        };
        icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke(); };
        icon.BalloonTipClicked += (_, _) => BalloonClicked?.Invoke(balloonDevice);
    }

    public string Text
    {
        set => icon.Text = value.Length > 127 ? value[..127] : value;
    }

    // Shows up as a Windows notification.
    public void Notify(string title, string text, Device? device)
    {
        balloonDevice = device;
        icon.ShowBalloonTip(6000, title, text, Forms.ToolTipIcon.None);
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
    }
}
