using System.IO;
using System.Net.Sockets;

namespace NetworkMonitoring.Services;

// Errors go to %APPDATA%\NetworkMonitoring\error.log. When it reaches 1 MB it becomes error.old.log.
public static class ErrorLog
{
    static readonly string FilePath = Path.Combine(AppSettings.Folder, "error.log");
    static readonly object gate = new();

    public static void Write(Exception ex)
    {
        if (IsNoise(ex)) return;
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(AppSettings.Folder);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 1024 * 1024)
                    File.Move(FilePath, Path.ChangeExtension(FilePath, ".old.log"), overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {ex}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch
        {
        }
    }

    // The mDNS library closes its sockets while they still wait for answers. That is harmless.
    public static bool IsNoise(Exception ex) =>
        ex is AggregateException all && all.Flatten().InnerExceptions is { Count: > 0 } inner &&
        inner.All(e => e is SocketException { SocketErrorCode: SocketError.OperationAborted } or ObjectDisposedException);
}
