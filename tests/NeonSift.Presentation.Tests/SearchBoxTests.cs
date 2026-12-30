using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class SearchBoxTests
{
    private static readonly Guid s_drive = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid s_other = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void A_pause_sends_new_words_as_typing_and_sends_nothing_when_they_are_the_same()
    {
        var shown = new SearchQuery("dog", Filter: new PhotoFilter(Cameras: ["X"]));

        var change = SearchBox.Typed(shown, "dog on a beach", paused: true)!;
        Assert.Equal("dog on a beach", change.Query.Text);
        Assert.Equal(shown.Filter, change.Query.Filter);        // the filters stay
        Assert.True(change.Typing);

        Assert.Null(SearchBox.Typed(shown, " dog ", paused: true));
    }

    [Fact]
    public void Escape_takes_the_words_and_the_photo_compared_with_and_keeps_the_filters()
    {
        var filter = new PhotoFilter(Volumes: [s_drive], Folder: "Trips", Cameras: ["X", "Y"]);

        var words = SearchBox.Escaped(new SearchQuery("dog", Filter: filter));
        Assert.Equal(string.Empty, words.Text);
        Assert.Same(filter, words.Filter);
        Assert.False(words.IsActive);

        var like = SearchBox.Escaped(new SearchQuery(SimilarTo: new LikePhoto(7), Filter: filter));
        Assert.Null(like.SimilarTo);
        Assert.Same(filter, like.Filter);

        Assert.Equal(SearchQuery.None, SearchBox.Escaped(new SearchQuery("dog")));     // with no filters, all photos
    }

    [Fact]
    public void Enter_on_the_same_words_runs_the_search_anew_and_leaving_the_box_does_not()
    {
        var shown = new SearchQuery("dog");

        var entered = SearchBox.Typed(shown, "dog", paused: false, enter: true)!;
        Assert.True(entered.Reruns);
        Assert.False(entered.Typing);

        var left = SearchBox.Typed(shown, "dog", paused: false)!;
        Assert.False(left.Reruns);                              // it only ends the stretch of typing
        Assert.False(left.Typing);

        // With nothing searched for there is nothing to run anew: the photos follow the library by themselves.
        Assert.False(SearchBox.Typed(SearchQuery.None, "", paused: false, enter: true)!.Reruns);
    }

    [Fact]
    public void Words_replace_a_photo_being_compared_with_and_an_empty_box_leaves_it()
    {
        var like = new SearchQuery(SimilarTo: new LikePhoto(7, "a.jpg"));

        Assert.Null(SearchBox.Typed(like, "  ", paused: true));

        var words = SearchBox.Typed(like, "cat", paused: true)!;
        Assert.Null(words.Query.SimilarTo);
        Assert.Equal("cat", words.Query.Text);
    }

    [Fact]
    public void The_box_takes_its_words_from_a_search_that_someone_else_changed()
    {
        var dog = new SearchQuery("dog");
        Assert.True(SearchBox.Follows(dog, new SearchQuery("cat"), typed: "dog"));             // Back
        Assert.True(SearchBox.Follows(dog, SearchQuery.None, typed: "dog"));                   // cleared
        Assert.True(SearchBox.Follows(SearchQuery.None, new SearchQuery(SimilarTo: new LikePhoto(7)), typed: "do"));   // find similar
        Assert.False(SearchBox.Follows(SearchQuery.None, dog, typed: "dog "));                 // it is what was typed
    }

    [Fact]
    public void The_box_keeps_what_is_being_typed_when_only_the_folder_or_a_filter_changes()
    {
        // Typing "dogs" ahead of the pause while a scan makes the tree choose another folder.
        var dog = new SearchQuery("dog");
        var elsewhere = dog with { Filter = new PhotoFilter(Volumes: [s_drive], Folder: "2024") };
        Assert.False(SearchBox.Follows(dog, elsewhere, typed: "dogs"));
    }

    [Fact]
    public void What_is_ticked_is_kept_in_the_order_of_the_list()
    {
        string[] offered = ["Canon", "Nikon", "Sony"];

        Assert.Equal(["Canon", "Sony"], SearchBox.Ticked(offered, ["Sony"], "Canon", on: true));
        Assert.Equal(["Sony"], SearchBox.Ticked(offered, ["Canon", "Sony"], "Canon", on: false));
        Assert.Equal(["Nikon"], SearchBox.Ticked(offered, ["Nikon"], "Nikon", on: true));      // ticked already
        Assert.Empty(SearchBox.Ticked(offered, ["Nikon"], "Nikon", on: false));
    }

    [Fact]
    public void A_folder_chosen_is_the_place_of_the_search_and_its_words_and_filters_stay()
    {
        var shown = new SearchQuery("dog", Filter: new PhotoFilter(Volumes: [s_other], Folder: "old", Cameras: ["X"]));
        var folder = new PhotoFilter(Volumes: [s_drive], Folder: @"2024\June");

        var there = SearchBox.InFolder(shown, folder)!;
        Assert.Equal("dog", there.Text);
        Assert.Equal([s_drive], there.Filter.Volumes);
        Assert.Equal(@"2024\June", there.Filter.Folder);
        Assert.Equal(["X"], there.Filter.Cameras);
    }

    [Fact]
    public void A_folder_the_search_is_in_already_is_no_new_search()
    {
        var shown = new SearchQuery("dog", Filter: new PhotoFilter(Volumes: [s_drive], Folder: "2024", Cameras: ["X"]));

        Assert.Null(SearchBox.InFolder(shown, new PhotoFilter(Volumes: [s_drive], Folder: "2024")));
        Assert.Null(SearchBox.InFolder(SearchQuery.None, PhotoFilter.None));                    // "All photos"
        Assert.True(SearchBox.IsSamePlace(new PhotoFilter(Volumes: [s_drive]), new PhotoFilter(Volumes: [s_drive], Folder: "")));
        Assert.False(SearchBox.IsSamePlace(new PhotoFilter(Volumes: [s_drive]), new PhotoFilter(Volumes: [s_other])));
    }

    [Fact]
    public void A_search_taken_up_in_a_folder_or_on_a_drive_does_not_start_the_tree_on_all_photos()
    {
        Assert.True(SearchBox.OpensOnAllPhotos(SearchQuery.None));
        Assert.True(SearchBox.OpensOnAllPhotos(new SearchQuery("dog", Filter: new PhotoFilter(Cameras: ["X"]))));      // narrowed, and still everywhere

        Assert.False(SearchBox.OpensOnAllPhotos(new SearchQuery(Filter: new PhotoFilter(Volumes: [s_drive], Folder: "2024"))));
        Assert.False(SearchBox.OpensOnAllPhotos(new SearchQuery("dog", Filter: new PhotoFilter(Volumes: [s_drive]))));
        Assert.False(SearchBox.OpensOnAllPhotos(new SearchQuery(Filter: new PhotoFilter(Volumes: [s_drive, s_other]))));  // two drives: no line of the tree is the place
    }
}
