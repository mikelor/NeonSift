namespace NeonSift.Presentation.Tests;

public sealed class MapWebTests
{
    private static readonly MapEdges s_edges = new(4, 4, 60, 28);

    /// <summary>For a group in the middle of a map of that size.</summary>
    private static MapWebLayout? In(double width, double height, int count) =>
        MapWeb.Fit(count, (across, down) => width >= (2 * across) + s_edges.Left + s_edges.Right && height >= (2 * down) + s_edges.Top + s_edges.Bottom);

    [Theory]
    [InlineData(0, MapOpening.Gone)]
    [InlineData(1, MapOpening.Photo)]
    [InlineData(2, MapOpening.Web)]
    [InlineData(22, MapOpening.Web)]
    [InlineData(23, MapOpening.Web)]
    [InlineData(40_000, MapOpening.Web)]
    public void A_group_opens_by_how_many_photos_are_in_it(int count, MapOpening opening) => Assert.Equal(opening, MapWeb.Opening(count));

    [Theory]
    [InlineData(1000, 700, 2, 2, 2, 0)]
    [InlineData(1000, 700, 22, 22, 22, 0)]          // just fits
    [InlineData(1000, 700, 23, 22, 21, 2)]          // one too many
    [InlineData(1000, 700, 37, 22, 21, 16)]
    [InlineData(1000, 700, 40_000, 22, 21, 39_979)]
    [InlineData(430, 440, 12, 12, 12, 0)]           // one ring
    [InlineData(360, 560, 8, 8, 8, 0)]              // a phone held upright
    [InlineData(360, 560, 9, 9, 9, 0)]              // rows have a place for the ninth, and a ring has not
    [InlineData(360, 560, 37, 20, 19, 18)]
    [InlineData(360, 330, 37, 8, 7, 30)]
    [InlineData(1000, 250, 37, 22, 21, 16)]         // a low window, in rows
    [InlineData(700, 200, 37, 8, 7, 30)]            // one row
    [InlineData(700, 200, 3, 3, 3, 0)]
    [InlineData(1700, 120, 37, 22, 21, 16)]         // one row of all
    [InlineData(280, 110, 37, 2, 1, 36)]            // the least there is
    public void As_many_photos_have_a_place_as_there_is_room_for_and_a_stack_has_the_others(double width, double height, int count, int places, int photos, int more)
    {
        var web = In(width, height, count);

        Assert.NotNull(web);
        Assert.Equal((places, photos, more), (web.Places.Count, web.Photos, web.More));
        Assert.Equal(count, web.Photos + web.More);
    }

    [Fact]
    public void A_larger_map_never_has_fewer_places()
    {
        const int step = 30;
        for (var width = 100; width <= 1100; width += step)
        {
            for (var height = 100; height <= 800; height += step)
            {
                var here = Places(width, height);
                Assert.True(Places(width + step, height) >= here && Places(width, height + step) >= here, $"{width} by {height} has {here}.");
            }
        }

        static int Places(int width, int height) => In(width, height, 37)?.Places.Count ?? 0;
    }

    [Theory]
    [InlineData(1000, 90)]
    [InlineData(70, 100)]
    public void Without_room_for_two_there_is_no_web(double width, double height) => Assert.Null(In(width, height, 5));

    [Fact]
    public void The_places_still_suit_a_group_that_got_another_photo_unless_it_needs_a_stack_now_or_no_longer()
    {
        var whole = In(1000, 700, 22)!;
        Assert.True(whole.Suits(22));
        Assert.False(whole.Suits(21));
        Assert.False(whole.Suits(23));

        var stacked = In(1000, 700, 37)!;
        Assert.True(stacked.Suits(38));
        Assert.True(stacked.Suits(23));
        Assert.False(stacked.Suits(22));        // each has a place of its own now
        Assert.Equal((21, 17), ((stacked with { Count = 38 }).Photos, (stacked with { Count = 38 }).More));
    }

    [Fact]
    public void Near_the_end_of_the_world_where_the_map_cannot_move_on_it_is_a_smaller_web()
    {
        var view = new MapViewport(new(0.5, 0.5), 2, 1000, 700).Held();
        var north = new MapPoint(0.5, 130 / view.WorldSize);        // 130 from the end of the world
        var brought = view;

        var web = MapWeb.Fit(37, (across, down) => (brought = view.Brought(north, across, down, s_edges)).Has(north, across, down, s_edges));

        Assert.NotNull(web);
        Assert.Equal(37, web.Photos + web.More);
        Assert.True(web.Down < 130);
        Assert.True(brought.Has(north, web.Across, web.Down, s_edges));
    }

    [Fact]
    public void A_web_stays_while_its_middle_is_in_view_and_the_zoom_is_the_same()
    {
        var view = new MapViewport(new(0.5, 0.5), 8, 1000, 700);
        var at = view.FromScreen(100, 100);

        Assert.True(MapWeb.Stays(view, at, 8));
        Assert.True(MapWeb.Stays(view.Dragged(-90, 0), at, 8));
        Assert.False(MapWeb.Stays(view.Dragged(-110, 0), at, 8));
        Assert.False(MapWeb.Stays(view.ZoomedAt(100, 100, 8.5), at, 8));
    }

    // One layout for each that there can be, from the widest map to the least.
    public static TheoryData<double, double> Maps => new() { { 1000, 700 }, { 430, 440 }, { 360, 560 }, { 360, 330 }, { 1000, 250 }, { 700, 200 }, { 250, 700 }, { 140, 400 }, { 280, 110 }, { 1700, 120 }, { 140, 1700 } };

    [Theory]
    [MemberData(nameof(Maps))]
    public void Every_photo_has_a_place_of_its_own_within_its_reach_and_none_is_over_another_or_over_the_group(double width, double height)
    {
        for (var count = 1; count <= MapWeb.Most + 1; count++)
        {
            var web = In(width, height, count)!;
            List<(double X, double Y)> all = [(0, 0), .. web.Places];
            for (var i = 0; i < all.Count; i++)
            {
                Assert.True(Math.Abs(all[i].X) + (MapWeb.PhotoSide / 2) <= web.Across && Math.Abs(all[i].Y) + (MapWeb.PhotoSide / 2) <= web.Down);
                for (var j = i + 1; j < all.Count; j++)
                {
                    var apart = Math.Max(Math.Abs(all[i].X - all[j].X), Math.Abs(all[i].Y - all[j].Y));
                    Assert.True(apart >= MapWeb.PhotoSide + 2, $"{i} and {j} of {count} are {apart:F1} apart.");
                }
            }
        }
    }

    [Fact]
    public void In_a_ring_the_first_is_at_the_top_and_in_rows_at_the_left_of_the_first()
    {
        for (var count = 1; count <= MapWeb.Most; count++)
        {
            var (x, y) = In(1000, 700, count)!.Places[0];
            Assert.Equal(0, x, 6);
            Assert.True(y < 0);
        }

        var rows = In(1000, 250, 37)!.Places;
        Assert.Equal(rows.OrderBy(at => at.Y).ThenBy(at => at.X), rows);
    }

    [Fact]
    public void What_the_stack_says()
    {
        Assert.Equal(("+16", "16 more photos. Open all 37 photos."), (MapText.More(16), MapText.MoreAloud(16, 37)));
        Assert.Equal("+39K", MapText.More(39_979));
    }
}
