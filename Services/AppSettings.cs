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

    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkMonitoring");
    static readonly string FilePath = Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch
        {
        }
        return new();
    }

    public void Save() => JsonFile.Write(FilePath, this);
}

public static class JsonFile
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static T? Read<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch
        {
            return null;
        }
    }

    // Writes to a temporary file first, so a crash halfway never leaves a broken file behind.
    public static void Write<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
        }
    }
}

// Starts the app hidden in the tray when you sign in to Windows.
public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "NetworkMonitoring";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(Name) is string;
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
            if (enabled) key.SetValue(Name, $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue(Name, false);
        }
        catch
        {
        }
    }
}
