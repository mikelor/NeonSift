using System.Globalization;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

/// <summary>What the Albums screen says.</summary>
public sealed class AlbumsTextTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public AlbumsTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    private static AlbumInfo Album(string name, long photos) => new(1, name, photos, null, DateTimeOffset.UnixEpoch);

    private static AlbumChange Change(int changed, int unchanged = 0, int notFound = 0) => new(changed, unchanged, notFound, Album("Summer", 5));

    [Theory]
    [InlineData(0, "Summer, 0 photos")]
    [InlineData(1, "Summer, 1 photo")]
    [InlineData(12, "Summer, 12 photos")]
    public void An_album_is_read_out_with_how_many_photos_it_holds(long photos, string expected) =>
        Assert.Equal(expected, AlbumsText.Label(Album("Summer", photos)));

    [Theory]
    [InlineData("", "Give the album a name.")]
    [InlineData("   ", "Give the album a name.")]
    [InlineData(null, "Give the album a name.")]
    [InlineData("Two\nlines", "A name cannot have line breaks or tabs in it.")]
    public void A_name_that_will_not_do_is_said_before_the_engine_is_asked(string? name, string expected) =>
        Assert.Equal(expected, AlbumsText.NameProblem(name));

    [Fact]
    public void A_name_of_a_hundred_characters_is_fine_and_one_more_is_said_with_its_length()
    {
        Assert.Null(AlbumsText.NameProblem(new string('a', AlbumInfo.MaxNameLength)));
        Assert.Null(AlbumsText.NameProblem("  " + new string('a', AlbumInfo.MaxNameLength) + "  "));       // the spaces around it are dropped
        Assert.Equal("A name can be up to 100 characters. This one has 101.", AlbumsText.NameProblem(new string('a', AlbumInfo.MaxNameLength + 1)));
    }

    [Fact]
    public void A_name_another_album_has_is_said_with_the_name_and_anything_else_in_the_engines_words()
    {
        Assert.Equal("There is already an album called “Summer”. Choose another name.",
            AlbumsText.Refusal(new NeonSiftApiException(new ApiError("name_taken", "There is an album named \"summer\" already.")), " Summer "));
        Assert.Equal("Something else.", AlbumsText.Refusal(new NeonSiftApiException(new ApiError("invalid_name", "Something else.")), "x"));
    }

    [Theory]
    [InlineData(0, "Only the album is deleted. No photo and no file is touched.")]
    [InlineData(1, "Only the album is deleted. Its photo stays in your library, and its file stays where it is.")]
    [InlineData(1200, "Only the album is deleted. Its 1,200 photos stay in your library, and their files stay where they are.")]
    public void Deleting_says_that_the_photos_stay(long photos, string expected)
    {
        Assert.Equal(expected, AlbumsText.DeleteText(Album("Summer", photos)));
        Assert.Equal("Delete the album “Summer”?", AlbumsText.DeleteHeading(Album("Summer", photos)));
    }

    [Theory]
    [InlineData(3, 0, 0, "Added 3 photos to “Summer”.")]
    [InlineData(1, 0, 0, "Added 1 photo to “Summer”.")]
    [InlineData(3, 2, 0, "Added 3 photos to “Summer”. 2 were already in it.")]
    [InlineData(3, 1, 0, "Added 3 photos to “Summer”. 1 was already in it.")]
    [InlineData(0, 1, 0, "That photo is already in “Summer”.")]
    [InlineData(0, 4, 0, "Those photos are already in “Summer”.")]
    [InlineData(2, 0, 1, "Added 2 photos to “Summer”. 1 is no longer in the library.")]
    [InlineData(0, 0, 2, "Nothing was added to “Summer”. 2 are no longer in the library.")]
    [InlineData(1500, 0, 0, "Added 1,500 photos to “Summer”.")]
    public void Adding_says_what_went_in_and_what_did_not(int changed, int unchanged, int notFound, string expected)
    {
        Assert.Equal(expected, AlbumsText.Added(Change(changed, unchanged, notFound), "Summer"));
    }

    [Theory]
    [InlineData(1, 0, "Took 1 photo out of “Summer”. It is still in your library.")]
    [InlineData(4, 0, "Took 4 photos out of “Summer”. They are still in your library.")]
    [InlineData(0, 0, "Nothing was taken out of “Summer”.")]
    [InlineData(2, 1, "Took 2 photos out of “Summer”. They are still in your library. 1 is no longer in the library.")]
    public void Taking_out_says_that_the_photos_are_still_in_the_library(int changed, int notFound, string expected) =>
        Assert.Equal(expected, AlbumsText.Removed(Change(changed, notFound: notFound), "Summer"));

    [Fact]
    public void An_album_that_is_gone_is_said_to_be_gone_whatever_was_asked()
    {
        var gone = new AlbumChange(0, 0, 0, null);

        Assert.Equal(AlbumsText.Gone, AlbumsText.Added(gone, "Summer"));
        Assert.Equal(AlbumsText.Gone, AlbumsText.Removed(gone, "Summer"));
    }

    [Theory]
    [InlineData(1, "Take out of this album")]
    [InlineData(12, "Take 12 photos out of this album")]
    public void The_command_says_how_many_photos_it_is_for(int photos, string expected) =>
        Assert.Equal(expected, AlbumsText.RemoveCommand(photos));

    [Theory]
    [InlineData(1, "Add 1 photo to an album")]
    [InlineData(600, "Add 600 photos to an album")]
    public void The_question_which_album_says_how_many_photos(int photos, string expected) =>
        Assert.Equal(expected, AlbumsText.AddHeading(photos));

    [Fact]
    public void An_open_album_is_headed_by_its_name_and_by_what_of_it_is_shown_when_that_is_not_all()
    {
        Assert.Equal("Summer", AlbumsText.Heading("Summer", SearchQuery.None, []));
        Assert.Equal("Summer", AlbumsText.Heading("Summer", new SearchQuery(Filter: new PhotoFilter(Cameras: ["Maker Model 7"])), []));
        Assert.Equal("Summer: “beach”", AlbumsText.Heading("Summer", new SearchQuery("beach"), []));
    }

    [Fact]
    public void An_album_with_no_photos_says_how_to_add_some_and_sends_nobody_to_settings()
    {
        var plain = LibraryText.Note(SearchQuery.None, 0, null);
        Assert.NotNull(plain.Lead);     // outside an album: "Add a folder"

        var note = AlbumsText.Note(plain, SearchQuery.None, 0, searched: false);

        Assert.Equal(AlbumsText.EmptyHeading, note.Heading);
        Assert.Equal(AlbumsText.EmptyText, note.Text);
        Assert.Null(note.Lead);
        Assert.Equal(AlbumsText.EmptyTextViewing, AlbumsText.Note(plain, SearchQuery.None, 0, searched: false, viewing: true).Text);
    }

    [Fact]
    public void An_album_with_photos_and_filters_that_match_none_offers_to_clear_them_as_anywhere()
    {
        var query = new SearchQuery(Filter: new PhotoFilter(Cameras: ["Maker Model 7"]));
        var plain = LibraryText.Note(query, 0, null);

        Assert.Same(plain, AlbumsText.Note(plain, query, 0, searched: false));
        Assert.True(plain.OffersClearing);
    }

    [Fact]
    public void An_album_with_photos_says_what_any_list_says()
    {
        var plain = LibraryText.Note(SearchQuery.None, 12, null);

        Assert.Same(plain, AlbumsText.Note(plain, SearchQuery.None, 12, searched: false));
    }

    [Fact]
    public void An_album_with_no_photos_on_the_drive_chosen_says_so_and_offers_nothing_to_clear()
    {
        var query = new SearchQuery(Filter: new PhotoFilter(Volumes: [Guid.Parse("11111111-1111-1111-1111-111111111111")]));
        var plain = LibraryText.Note(query, 0, null);
        Assert.False(plain.OffersClearing);

        var note = AlbumsText.Note(plain, query, 0, searched: false);

        Assert.Equal("No photos here", note.Heading);
        Assert.Equal("This album holds no photos from this drive or folder.", note.Text);
        Assert.Null(note.Lead);
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "1 album")]
    [InlineData(2, "2 albums")]
    [InlineData(1200, "1,200 albums")]
    public void How_many_albums_there_are_is_said_beside_the_heading(int albums, string expected) =>
        Assert.Equal(expected, AlbumsText.Count(albums));

    [Theory]
    [InlineData(true, "", true)]
    [InlineData(false, "Summer", true)]
    [InlineData(false, "", false)]
    [InlineData(false, "   ", false)]
    [InlineData(false, null, false)]
    public void Add_can_be_chosen_once_an_album_is_picked_or_a_name_is_typed(bool albumChosen, string? typed, bool can) =>
        Assert.Equal(can, AlbumsText.CanAdd(albumChosen, typed));

    [Fact]
    public void What_was_done_to_an_album_is_said_with_its_name()
    {
        Assert.Equal("Made the album “Summer”. Select photos in Photos and choose Add to album.", AlbumsText.Made("Summer"));
        Assert.Equal("Rename “Summer”", AlbumsText.RenameHeading("Summer"));
        Assert.Equal("Renamed “Summer” to “Winter”.", AlbumsText.Renamed("Summer", "Winter"));
        Assert.Equal("The album “Summer” was deleted. Its photos are still in your library.", AlbumsText.Deleted("Summer"));
    }

    [Fact]
    public void A_failure_says_to_try_again_or_where_the_log_is()
    {
        Assert.Equal("The photos could not be added to the album. Try again.", AlbumsText.Failure(AlbumsText.AddFailed, null));
        Assert.Equal("The album could not be deleted. See the log.", AlbumsText.Failure(AlbumsText.DeleteFailed, "See the log."));
        Assert.Equal("That did not work. See the log.", AlbumsText.Failed("See the log."));
    }

    [Fact]
    public void The_box_for_a_new_name_is_labeled_by_whether_there_are_albums_to_choose_from()
    {
        Assert.Equal("Or a new album", AlbumsText.NewLabel(afterOthers: true));
        Assert.Equal("A new album", AlbumsText.NewLabel(afterOthers: false));
    }
}
