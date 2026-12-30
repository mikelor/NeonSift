using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class StatusTextTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public StatusTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    [Fact]
    public void Only_a_running_scan_can_be_stopped_and_not_while_the_engine_is_away()
    {
        Assert.Equal(new StatusText("Scanning a volume", "12 files found", StatusTone.Busy, CanStop: true), StatusText.For(new Scanning("", 12), true));
        Assert.True(StatusText.For(new Processing(1, 1, 0, 9, 1, "none"), true).CanStop);
        Assert.Equal(new StatusText("Engine not reachable. Trying again…", "", StatusTone.Attention), StatusText.For(new Scanning("", 12), false));
        Assert.False(StatusText.For(new Paused("heat"), true).CanStop);
    }

    [Fact]
    public void A_quiet_library_says_how_much_of_it_is_ready()
    {
        Assert.Equal(new StatusText("Connecting to the engine…", "", StatusTone.Unknown), StatusText.For(null, true));
        Assert.Equal(new StatusText("No photos yet", "", StatusTone.Ready), StatusText.For(new Idle(0, 0, 0), true));
        Assert.Equal(new StatusText("2,000 photos", "all ready to search", StatusTone.Ready), StatusText.For(new Idle(2000, 2000, 2000), true));
        Assert.Equal("all with previews, 4 ready to search", StatusText.For(new Idle(10, 10, 4), true).Detail);
    }

    [Theory]
    [InlineData(null, "3 made searchable on cpu, 2.5 photos a second")]
    [InlineData("battery saver", "3 made searchable on cpu (waiting: battery saver is on), 2.5")]
    [InlineData("heat", "on cpu (slowed: the PC is warm), 2.5")]
    [InlineData("on battery", "on cpu (slowed: on battery), 2.5")]
    [InlineData("noise", "on cpu (slowed: noise), 2.5")]
    public void Slow_going_says_why(string? heldBack, string expected) =>
        Assert.Contains(expected, StatusText.For(new Processing(9, 9, 3, 6, 2.5, "cpu", heldBack), true).Detail, StringComparison.Ordinal);

    [Theory]
    [InlineData("battery saver", "Paused while battery saver is on")]
    [InlineData("heat", "Paused while the PC cools down")]
    [InlineData("noise", "Paused (noise)")]
    public void A_pause_says_why(string reason, string expected) => Assert.Equal(expected, StatusText.For(new Paused(reason), true).Headline);
}
