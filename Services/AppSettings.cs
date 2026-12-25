using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace NetworkMonitoring.Services;

public sealed class AppSettings
{
    public bool KeepInTray { get; set; } = true;
    public bool NotifyNewDevices { get; set; } = true;
    public bool NotifyInternet { get; set; } = true;
    public bool NotifyWarnings { get; set; } = true;
    public bool TrayHintShown { get; set; }

    // The router's MAC address per network, to notice when it suddenly changes.
    public Dictionary<string, string> GatewayMacs { get; set; } = new();

    // Networks with at least one finished scan. Only there can a device be called new.
    // Null in settings files from before this was saved.
    public HashSet<string>? ScannedNetworks { get; set; }

    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkMonitoring");
    static readonly string FilePath = Path.Combine(Folder, "settings.json");

    public static AppSettings Load() => JsonFile.Read<AppSettings>(FilePath) ?? new();

    public void Save() => JsonFile.Write(FilePath, this);
}

public static class JsonFile
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    // Files that exist but could not be read. Saving would replace good data with an empty file.
    static readonly HashSet<string> unreadable = new();

    public static T? Read<T>(string path) where T : class
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
            }
            catch (JsonException ex)
            {
                // Keep the broken file next to the new one, so nothing is lost for good.
                ErrorLog.Write(ex);
                try { File.Move(path, path + ".bad", overwrite: true); }
                catch { lock (unreadable) unreadable.Add(path); }
                return null;
            }
            catch (Exception ex)
            {
                // Often a backup or antivirus program that has the file open for a moment.
                if (attempt < 5) { Thread.Sleep(100); continue; }
                ErrorLog.Write(ex);
                lock (unreadable) unreadable.Add(path);
                return null;
            }
        }
    }

    // Writes to a temporary file first, so a crash halfway never leaves a broken file behind.
    public static void Write<T>(string path, T value)
    {
        lock (unreadable) if (unreadable.Contains(path)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            // Not being able to save is annoying but should never crash the app.
            ErrorLog.Write(ex);
        }
    }
}

// Starts the app hidden in the tray when you sign in to Windows.
public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Where Windows keeps what the user turned off under Startup apps. An odd first byte means off.
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string Name = "NetworkMonitoring";

    static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
                // Only on if Windows would really start this copy of the app.
                return string.Equals(key?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase)
                    && !(approved?.GetValue(Name) is byte[] { Length: > 0 } state && state[0] % 2 == 1);
            }
            catch
            {
                return false;
            }
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
            {
                key.SetValue(Name, Command);
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
                approved?.DeleteValue(Name, false);
            }
            else key.DeleteValue(Name, false);
        }
        catch
        {
        }
    }
}
