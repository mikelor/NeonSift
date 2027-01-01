namespace NeonSift.Presentation.Tests;

public sealed class MapWebTests
{
    [Theory]
    [InlineData(0, MapOpening.Gone)]
    [InlineData(1, MapOpening.Photo)]
    [InlineData(2, MapOpening.Web)]
    [InlineData(22, MapOpening.Web)]
    [InlineData(23, MapOpening.Strip)]
    [InlineData(40_000, MapOpening.Strip)]
    public void A_group_opens_by_how_many_photos_are_in_it(int count, MapOpening opening) => Assert.Equal(opening, MapWeb.Opening(count));

    [Theory]
    [InlineData(22, 23, true)]
    [InlineData(23, 22, true)]
    [InlineData(23, 1, true)]
    [InlineData(21, 22, false)]
    [InlineData(40, 23, false)]
    public void A_group_is_opened_the_other_way_when_it_gets_too_large_for_a_web_or_small_enough(int before, int now, bool crosses) =>
        Assert.Equal(crosses, MapWeb.Crosses(before, now));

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

    [Fact]
    public void Every_photo_has_a_place_of_its_own_and_none_is_over_another_or_over_the_group()
    {
        for (var count = 1; count <= MapWeb.Most; count++)
        {
            var places = MapWeb.Places(count);
            Assert.Equal(count, places.Count);
            List<(double X, double Y)> all = [(0, 0), .. places];
            for (var i = 0; i < all.Count; i++)
            {
                for (var j = i + 1; j < all.Count; j++)
                {
                    var apart = Math.Max(Math.Abs(all[i].X - all[j].X), Math.Abs(all[i].Y - all[j].Y));
                    Assert.True(apart >= MapWeb.PhotoSide + 2, $"{i} and {j} of {count} are {apart:F1} apart.");
                }
            }
        }
    }

    [Fact]
    public void All_of_it_is_within_its_reach_and_the_first_is_at_the_top()
    {
        for (var count = 1; count <= MapWeb.Most; count++)
        {
            var places = MapWeb.Places(count);
            Assert.All(places, at => Assert.True(Math.Max(Math.Abs(at.X), Math.Abs(at.Y)) + (MapWeb.PhotoSide / 2) <= MapWeb.Reach(count)));
            Assert.Equal(0, places[0].X, 6);
            Assert.True(places[0].Y < 0);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(MapWeb.Most + 1)]
    public void What_does_not_fit_in_a_web_has_no_places_in_one(int count) => Assert.Throws<ArgumentOutOfRangeException>(() => MapWeb.Places(count));
}
