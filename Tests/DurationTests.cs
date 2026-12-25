using NetworkMonitoring.ViewModels;

namespace NetworkMonitoring.Tests;

// Only the static function. An InternetMonitor object would read the user's real outages.json.
public class DurationTests
{
    [Theory]
    [InlineData(0, "1 s")]
    [InlineData(5, "5 s")]
    [InlineData(59.9, "59 s")]
    [InlineData(60, "1 min")]
    [InlineData(3599, "59 min")]
    [InlineData(3600, "1 h 0 min")]
    [InlineData(5400, "1 h 30 min")]
    [InlineData(90000, "25 h 0 min")]
    public void Duration_is_short_text(double seconds, string expected) =>
        Assert.Equal(expected, InternetMonitor.Duration(TimeSpan.FromSeconds(seconds)));
}
