using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class MapTextTests
{
    private static MapSetup Map(bool isOn = true, string? problem = null, bool own = false) => new(isOn, own ? "tiles.example.com" : "tile.openstreetmap.org", own, "credit", "https://example.com", 19, problem);

    [Theory]
    [InlineData("OpenStreetMap")]
    [InlineData("internet address")]
    [InlineData("the name NeonSift with a link to its project page")]
    [InlineData("which parts of the map")]
    [InlineData("where a photo was taken asks for the map around that place")]
    public void What_is_sent_and_to_whom_is_said_before_the_yes(string said) =>
        Assert.Contains(said, MapText.WhatIsSent(Map(isOn: false)), StringComparison.Ordinal);

    [Fact]
    public void A_server_the_person_chose_is_the_one_they_are_asked_about()
    {
        var asked = MapText.WhatIsSent(Map(isOn: false, own: true));
        Assert.Contains("tiles.example.com", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenStreetMap", asked, StringComparison.Ordinal);
        Assert.Contains("tiles.example.com", MapText.Trouble(Map(problem: MapProblem.Refused, own: true), missing: true), StringComparison.Ordinal);
    }

    [Fact]
    public void Trouble_is_named_only_while_the_map_is_on()
    {
        Assert.Null(MapText.Trouble(Map(problem: MapProblem.Unreachable), missing: false));      // all in view are ones that were kept
        Assert.Null(MapText.Trouble(Map(), missing: true));
        Assert.Null(MapText.Trouble(Map(isOn: false, MapProblem.Refused), missing: true));
        Assert.Contains("not giving them out", MapText.Trouble(Map(problem: MapProblem.Refused), missing: true), StringComparison.Ordinal);
        Assert.Contains("no answer from OpenStreetMap", MapText.Trouble(Map(problem: MapProblem.Unreachable), missing: true), StringComparison.Ordinal);
        Assert.NotNull(MapText.Trouble(Map(problem: "something newer than this app"), missing: true));
    }

    private static string Count(int placed, int unplaced, SearchResponse? found = null) =>
        MapText.Note(found is null ? SearchQuery.None : new SearchQuery("beach"), new MapGroups([], placed, unplaced), found).Count;

    private static SearchResponse Found(int hits, string? notDescribed = null) =>
        new([.. Enumerable.Range(1, hits).Select(id => new SearchHit(LibraryClient.Photo(id), 1))], 5000, 10, "test", NotDescribed: notDescribed);

    [Fact]
    public void How_many_have_no_position_is_said()
    {
        Assert.Equal("1 photo on the map.", Count(1, 0));
        Assert.Equal("20 photos on the map. 1 more has no position.", Count(20, 1));
        Assert.Equal("20 photos on the map. 8 more have no position.", Count(20, 8));
    }

    [Fact]
    public void A_search_says_that_it_shows_no_more_than_its_closest()
    {
        Assert.Equal("12 photos found, on the map. 3 more have no position.", Count(12, 3, Found(15)));
        Assert.Equal("100 photos found, on the map. 20 more have no position. A search shows at most 120.", Count(100, 20, Found(120)));
        Assert.Contains("What is in the pictures was not searched", Count(2, 0, Found(2, "no model")), StringComparison.Ordinal);
    }

    [Fact]
    public void With_no_marker_it_says_why()
    {
        var filtered = new SearchQuery(Filter: new PhotoFilter(Cameras: ["X100V"]));
        var none = MapText.Note(filtered, new MapGroups([], 0, 12), null);
        Assert.Equal(("12 photos, none with a position.", "None of these photos is on the map", true), (none.Count, none.Heading, none.OffersClearing));

        Assert.Equal("No photos match", MapText.Note(filtered, new MapGroups([], 0, 0), null).Heading);
        Assert.Equal("No photos yet", MapText.Note(SearchQuery.None, new MapGroups([], 0, 0), null).Heading);
        Assert.Contains("Nothing found", MapText.Note(new SearchQuery("unicorn"), new MapGroups([], 0, 0), Found(0)).Heading, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "1")]
    [InlineData(999, "999")]
    [InlineData(1000, "1K")]
    [InlineData(1999, "1.9K")]
    [InlineData(36_537, "36K")]
    [InlineData(999_999, "999K")]
    [InlineData(1_260_000, "1.2M")]
    public void A_marker_never_says_more_than_there_are(int count, string said) =>
        Assert.Equal(said.Replace(".", System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator, StringComparison.Ordinal), MapText.Short(count));

    [Fact]
    public void A_marker_has_a_name_that_can_be_read_out() =>
        Assert.Equal("3 photos near 33.86° south, 151.21° east", MapText.Marker(new MapGroup("1.0.0", 3, -33.861, 151.209, MapArea.World, 1, null)));

    [Fact]
    public void The_strip_says_how_many_photos_are_in_it()
    {
        Assert.Equal("1 photo here", MapText.Here(1));
        Assert.Equal("40 photos here", MapText.Here(40));
    }

    [Fact]
    public void The_strip_that_follows_says_what_is_in_view()
    {
        Assert.Equal("No photos in view", MapText.InView(0));
        Assert.Equal("1 photo in view", MapText.InView(1));
        Assert.Equal("40 photos in view", MapText.InView(40));
    }

    [Fact]
    public void Photos_of_the_map_in_the_grid_are_never_an_empty_library()
    {
        Assert.Equal(new GridNote("3 photos"), PlacePhotos.Note(3));
        Assert.Equal(MapText.GridEmptyHeading, PlacePhotos.Note(0).Heading);
        Assert.Equal("Photos near 33.86° south, 151.21° east", MapText.GridHeading(new MapGroup("1.0.0", 3, -33.861, 151.209, MapArea.World, 1, null)));
    }
}
