using NetworkMonitoring.Services;

namespace NetworkMonitoring.Tests;

// Only the static function. A HistoryStore object would read the user's real history.json.
public class UptimeTests
{
    static readonly DateTime From = new(2026, 1, 1, 12, 0, 0);
    static readonly DateTime To = From.AddHours(1);

    static Session Span(double startMinute, double endMinute) =>
        new() { Start = From.AddMinutes(startMinute), End = From.AddMinutes(endMinute) };

    static double? Uptime(Session[] online, Session[] coverage) =>
        HistoryStore.Uptime(online, coverage, From, To);

    [Fact]
    public void No_coverage_gives_null() => Assert.Null(Uptime([Span(0, 60)], []));

    [Fact]
    public void Coverage_outside_the_window_gives_null() =>
        Assert.Null(Uptime([Span(0, 60)], [Span(-30, -10), Span(70, 90)]));

    [Fact]
    public void Needs_one_minute_of_coverage()
    {
        Assert.Null(Uptime([Span(0, 0.9)], [Span(0, 0.9)]));
        Assert.Equal(1.0, Uptime([Span(0, 1)], [Span(0, 1)]));
    }

    [Fact]
    public void Never_online_is_zero() => Assert.Equal(0.0, Uptime([], [Span(0, 60)]));

    [Fact]
    public void Time_the_app_was_closed_does_not_count_as_downtime() =>
        Assert.Equal(0.5, Uptime([Span(0, 10)], [Span(0, 20)])!.Value, 6);

    [Fact]
    public void Several_sessions_are_added_up() =>
        Assert.Equal(0.75, Uptime([Span(0, 15), Span(30, 45)], [Span(0, 20), Span(30, 50)])!.Value, 6);

    [Fact]
    public void Sessions_are_cut_to_the_window() =>
        Assert.Equal(0.25, Uptime([Span(-60, 15)], [Span(-60, 120)])!.Value, 6);

    [Fact]
    public void Never_above_one() => Assert.Equal(1.0, Uptime([Span(0, 30)], [Span(0, 20)]));
}
