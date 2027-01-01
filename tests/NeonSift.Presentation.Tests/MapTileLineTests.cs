namespace NeonSift.Presentation.Tests;

public sealed class MapTileLineTests
{
    private static readonly MapTile[] s_row = [.. Enumerable.Range(0, 8).Select(x => new MapTile(3, x, 2))];

    private readonly Clock _clock = new();

    [Fact]
    public void A_few_at_a_time_and_none_twice()
    {
        var line = new MapTileLine(_clock);

        Assert.Equal(s_row.Take(MapTileLine.AtOnce), line.Take(s_row, _ => false));
        Assert.Empty(line.Take(s_row, _ => false));
        line.Came(s_row[0]);
        Assert.Equal([s_row[6]], line.Take(s_row, tile => tile == s_row[0]));
    }

    [Fact]
    public void Copies_of_one_tile_are_asked_for_once() =>
        Assert.Equal([new MapTile(3, 1, 2)], new MapTileLine(_clock).Take([new(3, 1, 2), new(3, 9, 2), new(3, -7, 2)], _ => false));

    [Fact]
    public void One_that_failed_is_asked_for_again_later_and_later()
    {
        var line = new MapTileLine(_clock);
        var one = s_row[..1];
        foreach (var seconds in new[] { 1, 2, 4, 8, 15, 15 })
        {
            Assert.Equal(one, line.Take(one, _ => false));
            Assert.Null(line.NextTry(one));
            line.Failed(one[0]);
            Assert.Empty(line.Take(one, _ => false));
            Assert.Equal(TimeSpan.FromSeconds(seconds), line.NextTry(one));
            _clock.Now += TimeSpan.FromSeconds(seconds);
        }

        line.Take(one, _ => false);
        line.Came(one[0]);
        Assert.Null(line.NextTry(one));
    }

    [Fact]
    public void Nothing_is_asked_for_or_tried_again_while_nobody_sees_the_map()
    {
        var line = new MapTileLine(_clock);
        line.Take(s_row, _ => false);
        line.Failed(s_row[0]);          // its server does not answer
        line.IsWatched = false;         // the grid is over the map
        foreach (var tile in s_row[1..MapTileLine.AtOnce])
        {
            line.LeftOut(tile);         // on their way when it was covered
        }

        Assert.Null(line.NextTry(s_row));
        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.Empty(line.Take(s_row, _ => false));

        line.IsWatched = true;
        Assert.Equal(s_row.Take(MapTileLine.AtOnce), line.Take(s_row, _ => false));
    }

    [Fact]
    public void What_failed_and_was_left_behind_is_forgotten_after_a_while()
    {
        var line = new MapTileLine(_clock);
        foreach (var tile in s_row)
        {
            line.Take([tile], _ => false);
            line.Failed(tile);
        }

        Assert.Equal(s_row.Length, line.Remembered);

        _clock.Now += TimeSpan.FromMinutes(6);
        line.Take(s_row[..1], _ => false);
        line.Failed(s_row[0]);
        Assert.Equal(1, line.Remembered);
    }

    [Fact]
    public void One_nobody_waited_for_did_not_fail()
    {
        var line = new MapTileLine(_clock);
        line.Take(s_row[..1], _ => false);
        line.LeftOut(s_row[0]);

        Assert.Equal(s_row[..1], line.Take(s_row[..1], _ => false));
    }

    [Fact]
    public void Turned_on_again_what_failed_is_asked_for_at_once()
    {
        var line = new MapTileLine(_clock);
        line.Take(s_row[..1], _ => false);
        line.Failed(s_row[0]);
        line.Forget();

        Assert.Equal(s_row[..1], line.Take(s_row[..1], _ => false));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
