using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace NetworkMonitoring;

public partial class App : Application
{
    static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkMonitoring", "error.log");

    Mutex? instance;
    EventWaitHandle? showSignal;
    MainWindow? window;

    protected override void OnStartup(StartupEventArgs e)
    {
        // A bug in one part of the window should not close the whole app. Log it and carry on.
        DispatcherUnhandledException += (_, args) => { Log(args.Exception); args.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, args) => { Log(args.Exception); args.SetObserved(); };
        base.OnStartup(e);
        CopyText.Register();

        // Only one copy runs. Starting it again brings the running one to the front.
        instance = new Mutex(true, @"Local\NetworkMonitoring.Instance", out bool first);
        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\NetworkMonitoring.Show");
        if (!first)
        {
            showSignal.Set();
            Shutdown();
            return;
        }

        window = new MainWindow();
        MainWindow = window;
        bool startHidden = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        if (!startHidden) window.Show();
        window.StartMonitoring();

        var signal = showSignal;
        var listener = new Thread(() =>
        {
            while (signal.WaitOne()) Dispatcher.BeginInvoke(() => window.ShowFromTray());
        }) { IsBackground = true, Name = "Show signal" };
        listener.Start();

        SessionEnding += (_, _) => window.ExitApp();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }

    static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
