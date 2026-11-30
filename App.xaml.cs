using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace NetworkMonitoring;

public partial class App : Application
{
    static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkMonitoring", "error.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        // A bug in one part of the window should not close the whole app. Log it and carry on.
        DispatcherUnhandledException += (_, args) => { Log(args.Exception); args.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, args) => { Log(args.Exception); args.SetObserved(); };
        base.OnStartup(e);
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
