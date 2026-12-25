using System.Windows;
using System.Windows.Threading;
using NetworkMonitoring.Services;

namespace NetworkMonitoring;

public partial class App : Application
{
    Mutex? instance;
    EventWaitHandle? showSignal;
    MainWindow? window;

    protected override void OnStartup(StartupEventArgs e)
    {
        // A bug in one part of the window should not close the whole app. Log it and carry on.
        DispatcherUnhandledException += (_, args) => { ErrorLog.Write(args.Exception); args.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, args) => { ErrorLog.Write(args.Exception); args.SetObserved(); };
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

        try
        {
            window = new MainWindow();
            MainWindow = window;
            SessionEnding += (_, _) => window.ExitApp();

            var signal = showSignal;
            var listener = new Thread(() =>
            {
                while (signal.WaitOne()) Dispatcher.BeginInvoke(() => window.ShowFromTray());
            }) { IsBackground = true, Name = "Show signal" };
            listener.Start();

            bool startHidden = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
            if (!startHidden) window.Show();
            window.StartMonitoring();
        }
        catch (Exception ex)
        {
            // A half-started app would sit there invisibly and stop new copies from starting.
            ErrorLog.Write(ex);
            MessageBox.Show("Network Monitoring could not start.\n\n" + ex.Message, "Network Monitoring",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Environment.Exit(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
