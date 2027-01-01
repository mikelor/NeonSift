using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class MapViewportTests
{
    private static MapViewport View(double latitude, double longitude, double zoom, double width = 1000, double height = 700) =>
        new(MapPoint.From(latitude, longitude), zoom, width, height);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(47.61, -122.33)]
    [InlineData(-33.86, 151.21)]
    [InlineData(85, 179.9)]
    public void A_place_is_the_same_place_on_the_way_back(double latitude, double longitude)
    {
        var point = MapPoint.From(latitude, longitude);

        Assert.Equal(latitude, point.Latitude, 6);
        Assert.Equal(longitude, point.Longitude, 6);
    }

    [Fact]
    public void The_poles_are_at_the_maps_edges()
    {
        Assert.Equal(0, MapPoint.From(90, 0).Y, 9);
        Assert.Equal(1, MapPoint.From(-90, 0).Y, 9);
    }

    [Theory]
    [InlineData(1000, 700, 2)]
    [InlineData(1600, 1024, 2)]
    [InlineData(2560, 1300, 3)]
    [InlineData(300, 200, 0)]
    public void It_opens_on_the_world_at_a_whole_zoom_with_no_band_above_or_below(double width, double height, int zoom)
    {
        var world = MapViewport.World(width, height);

        Assert.Equal(zoom, world.Zoom);
        Assert.InRange(world.North, 0, 1);
        Assert.InRange(world.South, 0, 1);
    }

    [Theory]
    [InlineData(1266, 433)]     // two messages over the map in a window of 1280 by 860
    [InlineData(1900, 620)]
    [InlineData(3400, 1200)]
    public void In_a_wide_and_low_window_no_place_is_there_three_times(double width, double height)
    {
        var world = MapViewport.World(width, height);

        Assert.InRange(world.Turns(MapPoint.From(47, 8), 20).Count(), 1, 2);
        Assert.InRange(world.ToScreen(MapPoint.From(64, -22)).Y, 0, height);        // Reykjavik
        Assert.InRange(world.ToScreen(MapPoint.From(-37, 175)).Y, 0, height);       // Auckland
    }

    [Fact]
    public void Zooming_keeps_the_place_under_the_mouse()
    {
        var view = View(47, 8, 6);
        var under = view.FromScreen(200, 150);

        var (x, y) = view.ZoomedAt(200, 150, 9).ToScreen(under);

        Assert.Equal(200, x, 3);
        Assert.Equal(150, y, 3);
    }

    [Fact]
    public void A_drag_cannot_pull_the_map_off_the_screen()
    {
        var view = View(0, 0, 3).Dragged(0, 100_000);

        Assert.Equal(0, view.North, 9);
    }

    [Fact]
    public void Tiles_cover_the_view_nearest_the_middle_first_and_repeat_around_the_world()
    {
        var view = View(0, 179, 3);

        var tiles = view.Tiles(3);

        Assert.Contains(tiles, tile => tile.X == 8);
        Assert.Equal(new MapTile(3, 0, 3), new MapTile(3, 8, 3).Wrapped);
        Assert.Equal(new MapTile(3, 7, 3), new MapTile(3, -1, 3).Wrapped);
        Assert.InRange(tiles[0].X, 7, 8);
        Assert.All(tiles, tile => Assert.InRange(tile.Y, 0, 7));
        Assert.Contains(tiles, tile => tile.X == (int)Math.Floor(view.West * 8));
        Assert.Contains(tiles, tile => tile.X == (int)Math.Floor(view.East * 8));
    }

    [Fact]
    public void A_photo_is_marked_in_every_copy_of_the_world_in_view()
    {
        var wide = new MapViewport(new(0.5, 0.5), 2, 2600, 1024);        // 2.5 worlds wide

        Assert.Equal([-1, 0, 1], wide.Turns(MapPoint.From(0, 0), room: 16).ToArray());
        Assert.Equal([-1, 0], wide.Turns(MapPoint.From(0, 170), room: 16).ToArray());
        Assert.Equal([1], View(0, 179, 6).Turns(MapPoint.From(0, -179), room: 16).ToArray());
        Assert.Empty(View(0, 0, 6).Turns(MapPoint.From(60, 0), room: 16));
    }

    [Fact]
    public void The_stretch_asked_for_still_holds_the_view_after_a_short_drag_and_not_after_a_long_one()
    {
        var view = View(47, 8, 6);
        var stretch = view.Stretch();

        Assert.True(stretch.Holds(view));
        Assert.True(stretch.Holds(view.Dragged(400, 200)));
        Assert.False(stretch.Holds(view.Dragged(600, 0)));
        Assert.False(stretch.Holds(view.ZoomedAt(500, 350, 7)));
        Assert.True(stretch.Holds(view.ZoomedAt(500, 350, 6.4)));
    }

    [Fact]
    public void The_stretch_is_asked_for_in_degrees_and_may_cross_the_date_line()
    {
        var area = View(0, 179, 6).Stretch().Area;

        Assert.True(area.West < 179);
        Assert.True(area.East > 180);
        Assert.True(area.South < 0 && area.North > 0);
    }

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(3840, 2160)]
    [InlineData(5120, 2880)]
    public void No_screen_asks_for_more_than_the_engine_gives(double width, double height)
    {
        foreach (var zoom in new[] { 4, 4.99, 12.99 })
        {
            var view = View(20, 10, zoom, width, height);
            var stretch = view.Stretch();
            var scale = (double)(MapViewport.PerTile << stretch.Zoom);

            Assert.True(stretch.Holds(view));
            // As the engine counts them: whole cells, with one more on each side.
            Assert.True((((stretch.East - stretch.West) * scale) + 4) * (((stretch.South - stretch.North) * scale) + 4) <= MapView.MaxCells);
        }
    }

    [Fact]
    public void A_closer_look_has_all_of_an_area_in_view_at_a_whole_zoom()
    {
        var area = new MapArea(7.5, 46.9, 9.5, 47.6);

        var view = View(0, 0, 2).Fitted(area);

        Assert.Equal(Math.Floor(view.Zoom), view.Zoom);
        Assert.True(view.West < MapPoint.From(0, 7.5).X && view.East > MapPoint.From(0, 9.5).X);
        Assert.True(view.North < MapPoint.From(47.6, 0).Y && view.South > MapPoint.From(46.9, 0).Y);
    }

    [Fact]
    public void A_closer_look_across_the_date_line_goes_the_short_way()
    {
        var view = View(0, 175, 3).Fitted(new MapArea(178, -18, -178, -16));

        Assert.Equal(180, view.Center.Longitude, 3);
        Assert.True(view.Zoom > 5);
    }

    [Fact]
    public void What_is_in_view_is_an_area_the_engine_takes()
    {
        var area = new MapViewport(MapPoint.From(47, 179), 6, 1000, 700).Area;
        Assert.True(area.East > 180);           // across the date line it runs on
        Assert.InRange(47, area.South, area.North);

        // The whole world, with the poles, which the map shows at its edges.
        var world = new MapViewport(new(0.5, 0.5), 0, 256, 256).Area;
        Assert.Equal(new MapArea(-180, -MapArea.MaxLatitude, 180, MapArea.MaxLatitude), world);
    }
}
