using System.IO;
using System.Text.Json;
using NetworkMonitoring.Models;

namespace NetworkMonitoring.Services;

public sealed class KnownDevice
{
    public string Key { get; set; } = "";
    public string NetworkId { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public string CustomName { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string MdnsName { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string UpnpName { get; set; } = "";
    public string Model { get; set; } = "";
    public string NetbiosName { get; set; } = "";
    public bool Watch { get; set; }
    public DeviceKind? Icon { get; set; }
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
}

// Remembers devices between runs (custom names, when they were first and last seen) in
// %APPDATA%\NetworkMonitoring\devices.json, so new devices can be told apart from known ones.
public static class DeviceStore
{
    static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkMonitoring");
    static readonly string FilePath = Path.Combine(Folder, "devices.json");
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static List<KnownDevice> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            return JsonSerializer.Deserialize<List<KnownDevice>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch
        {
            return new();
        }
    }

    public static void Save(IEnumerable<KnownDevice> devices)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(devices.ToList(), Options));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch
        {
            // Not being able to save names is annoying but should never crash the app.
        }
    }
}
