using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class PhotoSelectionTests
{
    private static AssetInfo Photo(long id) => LibraryClient.Photo(id);

    [Fact]
    public void Photos_apart_are_selected_and_unselected_one_at_a_time()
    {
        var selection = new PhotoSelection();
        var changes = 0;
        selection.Changed += () => changes++;

        selection.Toggle(Photo(50));
        selection.Toggle(Photo(90));
        selection.Toggle(Photo(60));
        Assert.Equal([50L, 60L, 90L], selection.Ids.Order());
        Assert.Equal(3, selection.Count);
        Assert.True(selection.IsSelected(60));
        Assert.False(selection.IsSelected(70));
        Assert.Equal(60, selection.Anchor);

        selection.Toggle(Photo(50));
        Assert.Equal([60L, 90L], selection.Ids.Order());
        Assert.Equal(50, selection.Anchor);         // unselecting a photo is also where the next stretch begins
        Assert.Equal(4, changes);
    }

    [Fact]
    public void A_selection_is_of_photos_and_not_of_the_places_they_were_in()
    {
        // Photo 60 was ticked. Then the library changed and another photo is there.
        var selection = new PhotoSelection();
        selection.Toggle(Photo(60));

        Assert.True(selection.IsSelected(Photo(60)));       // wherever it is shown now
        Assert.False(selection.IsSelected(Photo(61)));      // the photo that took its place
        Assert.False(selection.IsSelected(photo: null));    // a place whose photo has not arrived
        Assert.Equal(1, selection.Count);
    }

    [Fact]
    public void A_stretch_runs_from_the_photo_last_touched_and_replaces_the_rest_unless_kept()
    {
        var selection = new PhotoSelection();
        selection.Toggle(Photo(2));
        selection.Toggle(Photo(20));                    // the anchor
        Assert.Equal(20, selection.Begin(from: 99));
        selection.Extend([20, 21, 22, 23, 24]);
        Assert.Equal([20L, 21L, 22L, 23L, 24L], selection.Ids.Order());

        Assert.Equal(20, selection.Begin(from: 99));    // the other way, from the same anchor
        selection.Extend([17, 18, 19, 20]);
        Assert.Equal([17L, 18L, 19L, 20L], selection.Ids.Order());

        selection.Toggle(Photo(40));
        Assert.Equal(40, selection.Begin(from: 99));
        selection.Extend([40, 41, 42], keep: true);
        Assert.Equal(7, selection.Count);
        Assert.True(selection.IsSelected(18));
    }

    [Fact]
    public void With_nothing_touched_yet_a_stretch_begins_where_the_caller_says_and_stays_there()
    {
        var selection = new PhotoSelection();
        Assert.Equal(3, selection.Begin(from: 3));
        Assert.Equal(3, selection.Anchor);
        Assert.Equal(3, selection.Begin(from: 9));      // the anchor is set: the caller's photo is not asked again
    }

    [Fact]
    public void Every_command_gives_the_selection_another_version_and_looking_at_it_does_not()
    {
        var selection = new PhotoSelection();
        var seen = new List<int> { selection.Version };
        selection.Toggle(Photo(1));
        seen.Add(selection.Version);
        selection.Extend([1, 2]);
        seen.Add(selection.Version);
        selection.All(10);
        seen.Add(selection.Version);
        selection.Clear();
        seen.Add(selection.Version);
        selection.Clear();                              // nothing to clear, and still a command: it answers what was asked before it
        seen.Add(selection.Version);
        Assert.Equal(seen.Count, seen.Distinct().Count());

        _ = selection.Begin(from: 5);
        selection.Resize(12);
        _ = selection.Targets(on: null, most: 3);
        Assert.Equal(seen[^1], selection.Version);
    }

    [Fact]
    public void A_photo_selected_twice_over_is_counted_once_and_keeps_what_is_known_of_it()
    {
        var selection = new PhotoSelection();
        selection.Toggle(Photo(5));
        selection.Extend([4, 5, 6], keep: true);

        Assert.Equal(3, selection.Count);
        var targets = selection.Targets(on: null, most: 10);
        Assert.Equal(Photo(5), targets.Photos.Single(photo => photo.Id == 5).Photo);        // known since it was ticked
        Assert.Null(targets.Photos.Single(photo => photo.Id == 4).Photo);                   // only which photo it is
    }

    [Fact]
    public void All_of_a_hundred_thousand_is_a_word_and_not_a_list()
    {
        var selection = new PhotoSelection();
        var changes = 0;
        selection.Changed += () => changes++;

        selection.All(100_000);
        Assert.True(selection.IsAll);
        Assert.Equal(100_000, selection.Count);
        Assert.Empty(selection.Ids);
        Assert.True(selection.IsSelected(99_999));
        Assert.True(selection.IsSelected(photo: null));     // a place not fetched yet is one of all

        selection.Toggle(Photo(7));                  // taken out of all
        Assert.Equal(99_999, selection.Count);
        Assert.False(selection.IsSelected(7));
        Assert.Equal([7L], selection.Except);

        selection.Toggle(Photo(7));                  // and put back
        Assert.Equal(100_000, selection.Count);
        Assert.Empty(selection.Except);

        selection.Clear();
        selection.Clear();
        Assert.False(selection.IsAll);
        Assert.Equal(0, selection.Count);
        Assert.Null(selection.Anchor);
        Assert.Equal(4, changes);                           // the second clearing changed nothing
    }

    [Fact]
    public void All_follows_the_list_as_it_grows_and_shrinks_and_chosen_photos_do_not()
    {
        var all = new PhotoSelection();
        all.All(10);
        var changes = 0;
        all.Changed += () => changes++;
        all.Resize(12);                     // two photos were found: they are selected too
        Assert.Equal(12, all.Count);
        all.Resize(12);
        Assert.Equal(1, changes);
        all.Resize(0);                      // the folder was removed
        Assert.False(all.IsAll);
        Assert.Equal(0, all.Count);

        var some = new PhotoSelection();
        some.Toggle(Photo(1));
        some.Toggle(Photo(2));
        some.Resize(5000);
        Assert.Equal(2, some.Count);

        var none = new PhotoSelection();
        none.All(0);
        Assert.False(none.IsAll);
    }

    [Fact]
    public void A_stretch_with_Ctrl_puts_back_what_was_taken_out_of_all()
    {
        var selection = new PhotoSelection();
        selection.All(10);
        selection.Toggle(Photo(3));
        selection.Toggle(Photo(4));
        Assert.Equal(8, selection.Count);

        selection.Extend([3, 4, 5], keep: true);
        Assert.True(selection.IsAll);
        Assert.Equal(10, selection.Count);

        selection.Extend([3, 4, 5]);        // without Ctrl a stretch is the whole selection
        Assert.False(selection.IsAll);
        Assert.Equal(3, selection.Count);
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
        selection.Toggle(Photo(3));
        selection.Toggle(Photo(8));

        var beside = selection.Targets(Photo(5), most: 200);
        Assert.Equal([(5L, Photo(5))], beside.Photos);
        Assert.Equal((false, 1), (beside.FromTheStart, beside.Asked));

        var within = selection.Targets(Photo(8), most: 200);
        Assert.Equal([3L, 8L], within.Photos.Select(photo => photo.Id).Order());
        Assert.Equal(2, within.Asked);

        var first = selection.Targets(on: null, most: 1);
        Assert.Single(first.Photos);
        Assert.Equal(2, first.Asked);       // asked for both, though it takes one
    }

    [Fact]
    public void A_command_for_all_is_for_the_list_from_its_start()
    {
        var selection = new PhotoSelection();
        selection.All(500);
        selection.Toggle(Photo(1));

        var targets = selection.Targets(on: null, most: 200);
        Assert.True(targets.FromTheStart);
        Assert.Empty(targets.Photos);
        Assert.Equal(499, targets.Asked);

        // The one taken out is not selected, so a command asked on it is for it alone.
        Assert.Equal([(1L, Photo(1))], selection.Targets(Photo(1), most: 200).Photos);
    }

    [Fact]
    public void A_command_for_the_selection_is_for_nothing_when_nothing_is_selected()
    {
        var targets = new PhotoSelection().Targets(on: null, most: 200);
        Assert.Empty(targets.Photos);
        Assert.Equal((false, 0), (targets.FromTheStart, targets.Asked));
    }
}
