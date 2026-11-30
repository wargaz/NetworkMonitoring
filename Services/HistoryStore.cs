using System.IO;

namespace NetworkMonitoring.Services;

public sealed class Session
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
}

// When each device was online, as a list of time spans per device, kept for 8 days in
// history.json. A separate "coverage" list per network records when the app was watching, so
// time the app was closed does not count as downtime.
public sealed class HistoryStore
{
    static readonly string FilePath = Path.Combine(AppSettings.Folder, "history.json");
    // Marks come every 30 seconds. A gap longer than this starts a new span.
    static readonly TimeSpan Gap = TimeSpan.FromSeconds(90);

    readonly Dictionary<string, List<Session>> data;

    public HistoryStore()
    {
        data = JsonFile.Read<Dictionary<string, List<Session>>>(FilePath) ?? new();
    }

    public static string CoverageKey(string networkId) => "coverage|" + networkId;

    public void Mark(string key, DateTime now)
    {
        if (!data.TryGetValue(key, out var list)) data[key] = list = new();
        if (list.Count > 0 && now - list[^1].End <= Gap && now >= list[^1].End)
            list[^1].End = now;
        else
            list.Add(new Session { Start = now, End = now });
    }

    public IReadOnlyList<Session> Get(string key) =>
        data.TryGetValue(key, out var list) ? list.Select(s => new Session { Start = s.Start, End = s.End }).ToList() : Array.Empty<Session>();

    public void Remove(string key) => data.Remove(key);

    public void Save()
    {
        var cutoff = DateTime.Now.AddDays(-8);
        foreach (var key in data.Keys.ToList())
        {
            data[key].RemoveAll(s => s.End < cutoff);
            if (data[key].Count == 0) data.Remove(key);
        }
        JsonFile.Write(FilePath, data);
    }

    // Share of the watched time in [from, to] that the device was online. Null when there is no data.
    public static double? Uptime(IReadOnlyList<Session> online, IReadOnlyList<Session> coverage, DateTime from, DateTime to)
    {
        double covered = Total(coverage, from, to);
        if (covered < 60) return null;
        return Math.Min(1, Total(online, from, to) / covered);
    }

    static double Total(IReadOnlyList<Session> sessions, DateTime from, DateTime to) =>
        sessions.Sum(s =>
        {
            var a = s.Start < from ? from : s.Start;
            var b = s.End > to ? to : s.End;
            return b > a ? (b - a).TotalSeconds : 0;
        });
}
