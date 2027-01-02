using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class MapMotionTests
{
    private static readonly TimeSpan s_frame = TimeSpan.FromMilliseconds(16);

    private static MapMotion Motion(bool animates = true)
    {
        var motion = new MapMotion(animates);
        motion.Size(1000, 700);
        return motion;
    }

    /// <summary>Lets time pass until it rests, and says which levels' pictures were wanted on the way.</summary>
    private static List<int> Run(MapMotion motion)
    {
        var wanted = new List<int>();
        for (var frames = 0; motion.Advance(s_frame); frames++)
        {
            Assert.True(frames < 500, "It never came to rest.");
            if (motion.WantsPictures)
            {
                wanted.Add(motion.View.Level);
            }
        }

        wanted.Add(motion.View.Level);
        return [.. wanted.Distinct()];
    }

    [Fact]
    public void It_opens_on_the_world_and_is_still()
    {
        var motion = Motion();

        Assert.Equal(2, motion.View.Zoom);
        Assert.False(motion.IsMoving);
        Assert.True(motion.WantsPictures);
    }

    [Fact]
    public void A_zoom_asks_for_no_pictures_of_the_levels_it_passes()
    {
        var motion = Motion();
        motion.ZoomBy(6);

        Assert.False(motion.WantsPictures);
        Assert.Equal([8], Run(motion));
        Assert.Equal(8, motion.View.Zoom);
    }

    [Fact]
    public void Nor_does_a_pinch_which_comes_to_rest_at_a_whole_zoom_once_the_fingers_are_off()
    {
        var motion = Motion();
        motion.Hold();
        for (var i = 0; i < 40; i++)
        {
            motion.Drag(1, 1);
            motion.Pinch(1.07, 300, 300);
            Assert.False(motion.WantsPictures);
            Assert.False(motion.Advance(s_frame));      // held: nothing moves by itself
        }

        Assert.NotEqual(Math.Round(motion.View.Zoom), motion.View.Zoom);
        var level = motion.View.Level;
        motion.Release();

        Assert.Equal([level], Run(motion));
        Assert.Equal(level, motion.View.Zoom);
    }

    [Fact]
    public void A_pinch_on_a_touchpad_rests_once_it_has_been_still_for_a_moment()
    {
        var motion = Motion();
        motion.Pinch(2.5, 300, 300);

        Assert.True(motion.Advance(MapMotion.Still - s_frame));
        Assert.False(motion.WantsPictures);
        Run(motion);

        Assert.Equal(3, motion.View.Zoom);
        Assert.True(motion.WantsPictures);
    }

    [Fact]
    public void A_drag_that_breaks_off_a_zoom_still_shows_pictures_and_rests_at_a_whole_zoom()
    {
        var motion = Motion();
        motion.ZoomBy(3);
        motion.Advance(TimeSpan.FromMilliseconds(40));
        motion.Hold();
        motion.Drag(5, 0);

        Assert.True(motion.WantsPictures);
        motion.Release();
        Run(motion);
        Assert.Equal(Math.Round(motion.View.Zoom), motion.View.Zoom);
    }

    [Fact]
    public void Zooming_again_before_it_rests_goes_on_from_where_it_was_going()
    {
        var motion = Motion();
        motion.ZoomBy(1);
        motion.Advance(s_frame);
        motion.ZoomBy(1);
        Run(motion);

        Assert.Equal(4, motion.View.Zoom);
    }

    [Fact]
    public void A_notch_of_the_wheel_is_a_zoom_and_smaller_turns_add_up()
    {
        var motion = Motion(animates: false);
        motion.Turn(1, 500, 350);
        Assert.Equal(3, motion.View.Zoom);

        motion.Turn(0.25, 500, 350);
        motion.Turn(0.25, 500, 350);
        motion.Turn(0.25, 500, 350);
        Assert.Equal(3, motion.View.Zoom);
        motion.Turn(0.25, 500, 350);
        Assert.Equal(4, motion.View.Zoom);

        motion.Turn(0.75, 500, 350);
        motion.Turn(-0.5, 500, 350);        // the other way: what was added up is forgotten
        Assert.Equal(4, motion.View.Zoom);
        motion.Turn(-0.5, 500, 350);
        Assert.Equal(3, motion.View.Zoom);
    }

    [Fact]
    public void It_goes_no_farther_than_the_world_and_no_closer_than_there_are_pictures()
    {
        var motion = Motion(animates: false);
        motion.ZoomBy(-5);
        Assert.Equal(2, motion.View.Zoom);

        motion.Limit(12);
        motion.ZoomBy(30);
        Assert.Equal(12, motion.View.Zoom);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_closer_look_ends_with_all_of_the_group_in_the_middle(bool animates)
    {
        var motion = Motion(animates);

        Assert.True(motion.Closer(new MapArea(7.5, 46.9, 9.5, 47.6)));
        Run(motion);

        Assert.Equal(8.5, motion.View.Center.Longitude, 3);
        Assert.InRange(motion.View.Center.Latitude, 47.2, 47.3);
        Assert.Equal(Math.Round(motion.View.Zoom), motion.View.Zoom);
    }

    [Fact]
    public void A_group_that_fits_already_is_still_gone_closer_to()
    {
        var motion = Motion(animates: false);
        Assert.True(motion.Closer(new MapArea(-100, -40, 100, 40)));

        Assert.Equal(3, motion.View.Zoom);
    }

    [Fact]
    public void Photos_at_one_spot_and_the_closest_zoom_are_no_closer()
    {
        var motion = Motion(animates: false);
        Assert.False(motion.Closer(new MapArea(8, 47, 8, 47)));
        Assert.Equal(2, motion.View.Zoom);

        Assert.True(motion.Closer(new MapArea(8, 47, 8.00001, 47.00001)));
        Assert.Equal(19, motion.View.Zoom);
        Assert.False(motion.Closer(new MapArea(8, 47, 8.00001, 47.00001)));
    }

    [Fact]
    public void Whether_it_can_go_closer_is_known_before_it_does()
    {
        var motion = Motion(animates: false);
        Assert.False(motion.CanGoCloser(new MapArea(8, 47, 8, 47)));

        // Photos around one house: one group still at the closest zoom there is.
        var house = new MapArea(8, 47, 8.0001, 47.0001);
        Assert.True(motion.CanGoCloser(house));
        Assert.Equal(2, motion.View.Zoom);
        motion.Closer(house);
        Assert.Equal(19, motion.View.Zoom);
        Assert.False(motion.CanGoCloser(house));
        motion.ZoomBy(-1);
        Assert.True(motion.CanGoCloser(house));
    }

    [Fact]
    public void A_place_is_brought_into_view_with_room_around_it_and_moved_no_farther()
    {
        var motion = Motion(animates: false);
        motion.ZoomBy(6);
        var edges = new MapEdges(8, 50, 64, 28);
        var before = motion.View;

        Assert.True(motion.Bring(before.FromScreen(500, 300), 146, edges, wholly: true));
        Assert.Equal(before, motion.View);      // it was in view

        var at = before.FromScreen(990, 5);
        Assert.True(motion.Bring(at, 146, edges, wholly: true));
        var (x, y) = motion.View.ToScreen(at);
        Assert.Equal((1000 - 64 - 146, 50 + 146), (Math.Round(x, 3), Math.Round(y, 3)));
        Assert.Equal(before.Zoom, motion.View.Zoom);
    }

    [Fact]
    public void Where_there_is_not_the_room_the_map_stays_or_goes_as_near_as_it_can()
    {
        var motion = Motion(animates: false);
        motion.ZoomBy(6);
        var before = motion.View;
        var at = before.FromScreen(900, 600);

        Assert.False(motion.Bring(at, 400, default, wholly: true));
        Assert.Equal(before, motion.View);

        // The world ends before this place could be in the middle.
        var pole = new MapPoint(0.5, 0.0001);
        Assert.False(motion.Bring(pole, 100, default, wholly: true));
        Assert.Equal(before, motion.View);
        Assert.False(motion.Bring(pole, 100, default, wholly: false));
        Assert.Equal(0, motion.View.North, 9);
    }

    [Fact]
    public void A_zoom_on_its_way_is_over_when_a_place_is_brought_into_view()
    {
        var motion = Motion();
        motion.ZoomBy(3);
        motion.Advance(s_frame);

        Assert.True(motion.Bring(motion.View.Center, 100, default, wholly: true));
        Assert.Equal(5, motion.View.Zoom);
        Assert.False(motion.IsMoving);

        motion.Pinch(1.3, 500, 350);
        Assert.True(motion.Bring(motion.View.Center, 100, default, wholly: true));
        Assert.Equal(5, motion.View.Zoom);
        Assert.False(motion.IsMoving);
    }

    [Fact]
    public void A_larger_window_keeps_the_place_and_a_whole_zoom()
    {
        var motion = Motion(animates: false);
        motion.Closer(new MapArea(7.5, 46.9, 9.5, 47.6));
        var before = motion.View;
        motion.Size(1400, 900);

        Assert.Equal(before.Center, motion.View.Center);
        Assert.Equal(before.Zoom, motion.View.Zoom);
    }

    [Fact]
    public void It_opens_where_the_map_before_was()
    {
        var motion = new MapMotion(animates: true);
        motion.OpenAt(MapPoint.From(47, 8), 11);
        motion.Size(1000, 700);

        Assert.Equal(11, motion.View.Zoom);
        Assert.Equal(8, motion.View.Center.Longitude, 6);
    }

    [Fact]
    public void It_goes_to_a_place_at_once_and_a_zoom_on_its_way_is_given_up()
    {
        var motion = new MapMotion(animates: true);
        motion.Size(1000, 700);
        motion.ZoomBy(3);
        var at = MapPoint.From(47.4, 8.5);
        motion.GoTo(at, MapMotion.Around);

        Assert.False(motion.IsMoving);
        Assert.Equal(MapMotion.Around, motion.View.Zoom);
        Assert.Equal(at, motion.View.Center);

        motion.Limit(10);
        motion.GoTo(at, MapMotion.Around);
        Assert.Equal(10, motion.View.Zoom);         // as close as there are pictures
    }

    [Fact]
    public void A_map_with_no_size_yet_opens_at_the_place_it_was_sent_to()
    {
        var motion = new MapMotion(animates: false);
        motion.GoTo(MapPoint.From(47.4, 8.5), MapMotion.Around);
        motion.Size(1000, 700);

        Assert.Equal(MapMotion.Around, motion.View.Zoom);
        Assert.Equal(47.4, motion.View.Center.Latitude, 6);
    }
}
