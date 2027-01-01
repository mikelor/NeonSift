namespace NeonSift.Presentation.Tests;

public sealed class MapChoiceTests
{
    private readonly Clock _clock = new();

    [Fact]
    public void A_group_is_opened_and_chosen_again_it_is_closed()
    {
        var choice = new MapChoice(_clock);

        Assert.Equal(MapChosen.Open, choice.Choose("a", open: null));
        _clock.Pass(MapChoice.Twice);
        Assert.Equal(MapChosen.Close, choice.Choose("a", open: "a"));
        _clock.Pass(MapChoice.Twice);
        Assert.Equal(MapChosen.Open, choice.Choose("a", open: null));
    }

    [Fact]
    public void The_second_click_of_two_does_not_close_what_the_first_opened()
    {
        var choice = new MapChoice(_clock);

        choice.Choose("a", open: null);
        _clock.Pass(TimeSpan.FromMilliseconds(200));
        Assert.Equal(MapChosen.Nothing, choice.Choose("a", open: "a"));
    }

    [Fact]
    public void Another_group_is_opened_however_soon()
    {
        var choice = new MapChoice(_clock);

        choice.Choose("a", open: null);
        Assert.Equal(MapChosen.Open, choice.Choose("b", open: "a"));
    }

    [Fact]
    public void In_the_strip_the_first_choice_points_out_and_the_second_opens()
    {
        Assert.False(MapChoice.Opens(0, pointedOut: null));
        Assert.False(MapChoice.Opens(4, pointedOut: 3));
        Assert.True(MapChoice.Opens(4, pointedOut: 4));
    }

    private sealed class Clock : TimeProvider
    {
        private long _now = 1;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now;

        public void Pass(TimeSpan time) => _now += time.Ticks;
    }
}
