namespace NeonSift.Presentation.Tests;

public sealed class PhotoSelectionTests
{
    [Fact]
    public void Photos_apart_are_selected_and_unselected_one_at_a_time()
    {
        var selection = new PhotoSelection();
        var changes = 0;
        selection.Changed += () => changes++;

        selection.Toggle(5);
        selection.Toggle(9);
        selection.Toggle(6);
        Assert.Equal([(5, 6), (9, 9)], selection.Stretches);
        Assert.Equal(3, selection.Count);
        Assert.True(selection.IsSelected(6));
        Assert.False(selection.IsSelected(7));
        Assert.Equal(5, selection.First);

        selection.Toggle(5);
        Assert.Equal([(6, 6), (9, 9)], selection.Stretches);
        Assert.Equal([6, 9], selection.Indexes());
        Assert.Equal(4, changes);
    }

    [Fact]
    public void Unselecting_inside_a_stretch_leaves_both_sides_selected()
    {
        var selection = new PhotoSelection();
        selection.All(10);
        selection.Toggle(4);
        selection.Toggle(0);
        selection.Toggle(9);
        Assert.Equal([(1, 3), (5, 8)], selection.Stretches);
        Assert.Equal(7, selection.Count);
    }

    [Fact]
    public void A_stretch_runs_from_the_photo_last_touched_and_replaces_the_rest_unless_kept()
    {
        var selection = new PhotoSelection();
        selection.Toggle(2);
        selection.Toggle(20);                    // the anchor
        selection.ExtendTo(24, from: 0);
        Assert.Equal([(20, 24)], selection.Stretches);

        selection.ExtendTo(17, from: 0);         // the other way, from the same anchor
        Assert.Equal([(17, 20)], selection.Stretches);

        selection.Toggle(40);
        selection.ExtendTo(42, from: 0, keep: true);
        Assert.Equal([(17, 20), (40, 42)], selection.Stretches);
        Assert.Equal(7, selection.Count);
    }

    [Fact]
    public void With_nothing_touched_yet_a_stretch_begins_where_the_caller_says()
    {
        var selection = new PhotoSelection();
        selection.ExtendTo(8, from: 3);
        selection.ExtendTo(1, from: 99);         // the anchor stays where the first stretch began
        Assert.Equal([(1, 3)], selection.Stretches);
        Assert.Equal(3, selection.Anchor);
    }

    [Fact]
    public void Stretches_that_touch_or_overlap_become_one()
    {
        var selection = new PhotoSelection();
        selection.Toggle(10);
        selection.ExtendTo(12, from: 0);
        selection.Toggle(14);
        selection.ExtendTo(16, from: 0, keep: true);
        Assert.Equal([(10, 12), (14, 16)], selection.Stretches);

        selection.Toggle(13);                    // fills the gap
        Assert.Equal([(10, 16)], selection.Stretches);
        Assert.Equal(7, selection.Count);

        selection.Toggle(30);
        selection.ExtendTo(5, from: 0, keep: true);
        Assert.Equal([(5, 30)], selection.Stretches);
        Assert.Equal(26, selection.Count);
    }

    [Fact]
    public void All_of_a_hundred_thousand_is_one_stretch_and_clearing_says_so_once()
    {
        var selection = new PhotoSelection();
        var changes = 0;
        selection.Changed += () => changes++;

        selection.All(100_000);
        Assert.Equal(100_000, selection.Count);
        Assert.Single(selection.Stretches);
        Assert.True(selection.IsSelected(99_999));
        Assert.False(selection.IsSelected(100_000));
        Assert.Equal([0, 1, 2], selection.Indexes().Take(3));

        selection.Clear();
        selection.Clear();
        Assert.Equal(0, selection.Count);
        Assert.Null(selection.First);
        Assert.Null(selection.Anchor);
        Assert.Equal(2, changes);

        selection.All(0);
        Assert.Empty(selection.Stretches);
    }

    [Fact]
    public void Ctrl_and_Shift_together_add_a_stretch_from_the_photo_last_toggled()
    {
        var selection = new PhotoSelection();
        selection.Toggle(5);
        selection.ExtendTo(9, from: 0, keep: true);
        Assert.Equal([(5, 9)], selection.Stretches);
        Assert.Equal(5, selection.Anchor);                  // a stretch does not move where stretches begin

        selection.Toggle(20);                               // Ctrl+click elsewhere: stretches begin here now
        Assert.Equal(20, selection.Anchor);
        selection.ExtendTo(22, from: 0, keep: true);
        Assert.Equal([(5, 9), (20, 22)], selection.Stretches);
        Assert.Equal(8, selection.Count);
        Assert.Equal(20, selection.Anchor);

        selection.ExtendTo(18, from: 0, keep: true);        // the other way, and what was selected stays
        Assert.Equal([(5, 9), (18, 22)], selection.Stretches);
        Assert.Equal(20, selection.Anchor);
    }

    [Fact]
    public void A_click_opens_and_Ctrl_or_Shift_with_it_selects()
    {
        Assert.Equal(PhotoClick.Open, PhotoSelection.Click(ctrl: false, shift: false));
        Assert.Equal(PhotoClick.Toggle, PhotoSelection.Click(ctrl: true, shift: false));
        Assert.Equal(PhotoClick.Extend, PhotoSelection.Click(ctrl: false, shift: true));
        Assert.Equal(PhotoClick.ExtendKeeping, PhotoSelection.Click(ctrl: true, shift: true));
    }

    [Fact]
    public void A_command_is_for_the_photo_it_was_asked_on_unless_that_one_is_selected()
    {
        var selection = new PhotoSelection();
        selection.ExtendTo(9, from: 5);

        Assert.Equal([2], selection.Targets(at: 2, most: 200));                 // a right-click beside the selection
        Assert.Equal([5, 6, 7, 8, 9], selection.Targets(at: 7, most: 200));     // on it: all of it
        Assert.Equal([5, 6, 7, 8, 9], selection.Targets(at: null, most: 200));  // the buttons over the grid
        Assert.Equal([5, 6], selection.Targets(at: null, most: 2));             // no more than can be copied at once
    }

    [Fact]
    public void A_command_for_the_selection_is_for_nothing_when_nothing_is_selected()
    {
        var selection = new PhotoSelection();
        Assert.Empty(selection.Targets(at: null, most: 200));
        Assert.Equal([3], selection.Targets(at: 3, most: 200));

        // All of 100,000 selected: only as many as asked for are counted out.
        selection.All(100_000);
        Assert.Equal(200, selection.Targets(at: 50_000, most: 200).Count);
    }

    [Fact]
    public void Unselecting_a_photo_with_Ctrl_makes_it_where_the_next_stretch_begins()
    {
        var selection = new PhotoSelection();
        selection.ExtendTo(10, from: 2);
        selection.Toggle(6);                                // unselects it
        Assert.Equal([(2, 5), (7, 10)], selection.Stretches);
        Assert.Equal(6, selection.Anchor);

        selection.ExtendTo(8, from: 0, keep: true);
        Assert.Equal([(2, 10)], selection.Stretches);

        selection.ExtendTo(4, from: 0);                     // Shift alone: only the stretch
        Assert.Equal([(4, 6)], selection.Stretches);
        Assert.Equal(6, selection.Anchor);
    }
}
