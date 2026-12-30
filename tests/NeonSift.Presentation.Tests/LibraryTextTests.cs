using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class LibraryTextTests : IDisposable
{
    private static readonly Guid s_volume = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public LibraryTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    private static SearchResponse Found(int hits, long searched) =>
        new([.. Enumerable.Range(1, hits).Select(i => new SearchHit(LibraryClient.Photo(i, new DateTime(2026, 1, 1)), 0.5f))], searched, 45, "model");

    [Fact]
    public void Photos_on_screen_say_how_many_and_nothing_takes_their_place()
    {
        Assert.Equal(new GridNote("1,200 photos"), LibraryText.Note(SearchQuery.None, 1200, found: null));

        var note = LibraryText.Note(new SearchQuery("dog"), 12, Found(12, 30000));
        Assert.Equal(SearchText.Summary(Found(12, 30000)), note.Count);
        Assert.Null(note.Heading);
    }

    [Fact]
    public void No_photos_at_all_no_photos_in_a_folder_and_none_matching_are_said_apart()
    {
        var none = LibraryText.Note(SearchQuery.None, 0, found: null);
        Assert.Equal("No photos yet", none.Heading);
        Assert.False(none.OffersClearing);
        Assert.Equal(new GridLead("Add a folder", SettingsPart.Folders), none.Lead);       // where there is something to do about it

        var folder = LibraryText.Note(new SearchQuery(Filter: new PhotoFilter(Volumes: [s_volume], Folder: "2024")), 0, found: null);
        Assert.Equal("No photos here", folder.Heading);
        Assert.False(folder.OffersClearing);                    // a folder is not a filter to clear
        Assert.Null(folder.Lead);

        var filtered = LibraryText.Note(new SearchQuery(Filter: new PhotoFilter(Volumes: [s_volume], Cameras: ["X"])), 0, found: null);
        Assert.Equal("No photos match", filtered.Heading);
        Assert.True(filtered.OffersClearing);
        Assert.Equal("0 photos", filtered.Count);
    }

    [Fact]
    public void A_search_that_found_nothing_says_so_and_offers_clearing_only_when_filters_may_be_why()
    {
        var words = new SearchQuery("dog");
        var within = words with { Filter = new PhotoFilter(Cameras: ["X"]) };

        var plain = LibraryText.Note(words, 0, Found(0, 5000));
        Assert.Equal(SearchText.NothingFound(words), plain.Heading);
        Assert.Equal(SearchText.NothingFoundAdvice(words, Found(0, 5000)), plain.Text);
        Assert.False(plain.OffersClearing);
        Assert.Equal("", plain.Count);

        Assert.True(LibraryText.Note(within, 0, Found(0, 5000)).OffersClearing);
    }

    [Fact]
    public void While_a_search_is_waited_for_the_count_says_so_whatever_the_library_does()
    {
        // The photos of the folder before are still on screen, and a scan changes how many there are.
        var note = LibraryText.Note(SearchQuery.None, 1201, found: null, searching: "Searching for “dog”…");
        Assert.Equal("Searching for “dog”…", note.Count);
        Assert.Null(note.Heading);
    }

    [Fact]
    public void Counts_are_worded_for_one_and_for_many()
    {
        Assert.Equal("1 photo", LibraryText.Photos(1));
        Assert.Equal("0 photos", LibraryText.Photos(0));
        Assert.Equal("100,000 photos", LibraryText.Photos(100_000));
        Assert.Equal("1,234 selected", LibraryText.Selected(1234));
    }

    [Theory]
    [InlineData("", "Pictures", true, "Pictures")]
    [InlineData("", "", true, "Unnamed volume")]
    [InlineData(@"2024\Trips", "Pictures", true, "Trips (Pictures)")]
    [InlineData(@"2024\Trips", "Card", false, "Trips (Card), not connected")]
    [InlineData("", "Card", false, "Card, not connected")]
    public void A_watched_folder_is_named_with_its_volume_and_says_when_its_drive_is_away(string path, string volume, bool online, string expected) =>
        Assert.Equal(expected, LibraryText.Root(new RootInfo(1, s_volume, volume, path, online)));

    [Fact]
    public void A_folder_of_the_tree_shows_the_photos_in_it_and_below()
    {
        var whole = LibraryText.In(new RootInfo(1, s_volume, "Pictures", "", true));
        Assert.Equal(new PhotoFilter([s_volume]), whole);

        var trips = LibraryText.In(new RootInfo(2, s_volume, "Pictures", @"2024\Trips", true));
        Assert.Equal(new PhotoFilter([s_volume], @"2024\Trips"), trips);
        Assert.Equal(new PhotoFilter([s_volume], @"2024\Trips\Rome"), LibraryText.Inside(trips, "Rome"));
        Assert.Equal(new PhotoFilter([s_volume], "2024"), LibraryText.Inside(whole, "2024"));
    }

    [Fact]
    public void A_file_is_found_where_its_volume_is_mounted_and_not_at_all_while_it_is_away()
    {
        var detail = new AssetDetail(LibraryClient.Photo(7), "Pictures", @"2024\Trips", 1000);
        var online = LibraryClient.Volume(online: true, DateTimeOffset.UtcNow);
        Assert.Equal(@"E:\2024\Trips\IMG_0007.jpg", LibraryText.PathOf(detail, [online]));
        Assert.Equal(@"E:\IMG_0007.jpg", LibraryText.PathOf(detail with { Folder = "" }, [online]));
        Assert.Null(LibraryText.PathOf(detail, [online with { IsOnline = false }]));
        Assert.Null(LibraryText.PathOf(detail, []));
    }

    [Fact]
    public void A_filters_place_is_found_in_the_tree_under_the_outermost_watched_folder()
    {
        var other = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var pictures = new RootInfo(1, s_volume, "Data", "Pictures", true);
        var trips = new RootInfo(2, s_volume, "Data", @"Pictures\Trips", true);
        var whole = new RootInfo(3, other, "Card", "", true);
        RootInfo[] roots = [trips, pictures, whole];

        var place = LibraryText.PlaceOf(new PhotoFilter([s_volume], @"Pictures\Trips\2024"), roots)!.Value;
        Assert.Same(pictures, place.Root);
        Assert.Equal(["Trips", "2024"], place.Inside);

        place = LibraryText.PlaceOf(new PhotoFilter([s_volume], "Pictures"), roots)!.Value;
        Assert.Same(pictures, place.Root);
        Assert.Empty(place.Inside);

        place = LibraryText.PlaceOf(new PhotoFilter([other], @"DCIM\100"), roots)!.Value;
        Assert.Same(whole, place.Root);
        Assert.Equal(["DCIM", "100"], place.Inside);
        Assert.Empty(LibraryText.PlaceOf(new PhotoFilter([other]), roots)!.Value.Inside);

        Assert.Null(LibraryText.PlaceOf(PhotoFilter.None, roots));                                  // every drive
        Assert.Null(LibraryText.PlaceOf(new PhotoFilter([s_volume, other]), roots));                // several
        Assert.Null(LibraryText.PlaceOf(new PhotoFilter([s_volume], "Picturesque"), roots));        // a name that only begins the same
        Assert.Null(LibraryText.PlaceOf(new PhotoFilter([s_volume]), roots));                       // the drive whole, which is not watched
    }

    [Fact]
    public void The_heading_names_the_search_or_the_place()
    {
        RootInfo[] roots = [new RootInfo(1, s_volume, "Data", "Pictures", true)];
        Assert.Equal("All photos", LibraryText.Heading(SearchQuery.None, roots));
        Assert.Equal("All photos", LibraryText.Heading(new SearchQuery(Filter: new PhotoFilter(Cameras: ["X"])), roots));
        Assert.Equal("2024", LibraryText.Heading(new SearchQuery(Filter: new PhotoFilter([s_volume], @"Pictures\Trips\2024")), roots));
        Assert.Equal("Data", LibraryText.Heading(new SearchQuery(Filter: new PhotoFilter([s_volume])), roots));
        Assert.Equal("“dog”", LibraryText.Heading(new SearchQuery("dog"), roots));
        Assert.Equal("Photos like a.jpg", LibraryText.Heading(new SearchQuery(SimilarTo: new LikePhoto(1, "a.jpg")), roots));
    }
}
