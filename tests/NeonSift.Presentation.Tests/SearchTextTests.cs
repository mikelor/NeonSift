using System.Globalization;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class SearchTextTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public SearchTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    private static SearchResponse Found(int hits, long searched, double ms = 45) =>
        new([.. Enumerable.Range(1, hits).Select(i => new SearchHit(LibraryClient.Photo(i, new DateTime(2026, 1, 1)), 0.5f))], searched, ms, "model");

    [Fact]
    public void A_search_says_how_many_photos_a_name_found_and_what_the_words_are_the_name_of()
    {
        var some = Found(12, 30000) with { Named = 3 };
        Assert.Equal("12 photos found among 30,000, closest first, in 45 ms. 3 were found by name.", SearchText.Summary(some));
        Assert.Equal("12 photos found among 30,000, closest first, in 45 ms. 1 was found by name.", SearchText.Summary(some with { Named = 1 }));
        Assert.Equal("12 photos found among 30,000, closest first, in 45 ms. All were found by name.", SearchText.Summary(some with { Named = 12 }));
        Assert.Equal("1 photo found among 30,000, in 45 ms. It was found by name.", SearchText.Summary(Found(1, 30000) with { Named = 1 }));

        Assert.Equal(
            "12 photos found among 30,000, closest first, in 45 ms. 3 were found by name. “Holiday” is a tag; its photos come first.",
            SearchText.Summary(some with { Names = [new SearchName(SearchName.Tag, "Holiday", 4)] }));
        Assert.EndsWith(
            " “Summer” is a tag and an album; its photos come first.",
            SearchText.Summary(some with { Names = [new SearchName(SearchName.Tag, "Summer", 4), new SearchName(SearchName.Album, "summer", 2)] }));
    }

    [Fact]
    public void When_only_names_could_be_searched_the_answer_says_so_and_where_to_look()
    {
        var names = Found(3, 0, 2) with { Named = 3, NotDescribed = "The search model is not installed." };

        Assert.Equal(
            "3 photos found by name, in 2 ms. What is in the pictures was not searched: Settings, Engine shows what that needs.",
            SearchText.Summary(names));
        Assert.StartsWith("1 photo found by name, in 2 ms. “Holiday” is an album; its photos come first. What is in the pictures", SearchText.Summary(
            Found(1, 0, 2) with { Named = 1, NotDescribed = "no model", Names = [new SearchName(SearchName.Album, "Holiday", 4)] }));
    }

    [Fact]
    public void A_photo_a_name_found_is_marked_and_read_out_as_such()
    {
        var photo = LibraryClient.Photo(1, new DateTime(2026, 1, 1));

        Assert.Equal("By name", SearchText.FoundByName.Text);
        Assert.Equal(PhotoText.Label(photo) + ", found by name", PhotoText.Label(photo, byName: true));
        Assert.Equal(PhotoText.Label(photo), PhotoText.Label(photo, byName: false));
    }

    [Fact]
    public void A_search_says_how_many_it_found_among_how_many_and_how_fast()
    {
        Assert.Equal("1 photo found among 30,000, in 45 ms", SearchText.Summary(Found(1, 30000)));
        Assert.Equal("12 photos found among 30,000, closest first, in 45 ms", SearchText.Summary(Found(12, 30000)));
        Assert.Equal("The 120 closest of 30,000 photos, closest first, in 1.5 s", SearchText.Summary(Found(SearchQuery.TopK, 30000, 1500)));
        Assert.Equal("1 ms", SearchText.Elapsed(Found(1, 1, 0.2)));
    }

    [Fact]
    public void Nothing_found_says_what_to_do_in_each_case()
    {
        var words = new SearchQuery("dog");
        var within = words with { Filter = new PhotoFilter(Cameras: ["X"]) };
        Assert.Equal("Nothing found for “dog”", SearchText.NothingFound(words));
        Assert.StartsWith("No photos are ready to search yet.", SearchText.NothingFoundAdvice(words, Found(0, 0)));
        Assert.Equal("None of the 5,000 searchable photos matches within the filters above.", SearchText.NothingFoundAdvice(within, Found(0, 5000)));
        Assert.StartsWith("None of the 5,000 searchable photos is close enough.", SearchText.NothingFoundAdvice(words, Found(0, 5000)));

        Assert.True(SearchText.OffersClearingFilters(within, Found(0, 5000)));
        Assert.False(SearchText.OffersClearingFilters(within, Found(0, 0)));        // nothing to find without them either
        Assert.False(SearchText.OffersClearingFilters(words, Found(0, 5000)));
    }

    [Theory]
    [InlineData("search_unavailable", "Search is not ready")]
    [InlineData("not_searchable", "This photo cannot be compared yet")]
    [InlineData("asset_not_found", "That photo is no longer in the catalog")]
    [InlineData("something_new", "This search could not be run")]
    public void A_refusal_has_a_heading(string code, string heading) =>
        Assert.Equal(heading, SearchText.RefusalHeading(new ApiError(code, "why")));

    [Fact]
    public void A_search_with_no_model_says_what_still_works_and_leads_to_the_engine_part()
    {
        var none = new ApiError("search_unavailable", "The search model is not installed.");
        Assert.Equal("The search model is not installed. Filters and folders work without it. Settings, Engine shows what search needs.", SearchText.RefusalText(none));
        Assert.Equal(new GridLead("See what the engine needs", SettingsPart.Engine), SearchText.RefusalLead(none));

        var other = new ApiError("not_searchable", "It has not been looked at yet.");
        Assert.Equal("It has not been looked at yet.", SearchText.RefusalText(other));
        Assert.Null(SearchText.RefusalLead(other));
    }

    [Fact]
    public void Filters_that_let_nothing_through_say_so_and_mention_dates_only_when_chosen()
    {
        Assert.Equal("Nothing in your library gets through all of the filters above.", SearchText.NoneMatch(new PhotoFilter(Cameras: ["X"])));
        Assert.EndsWith("Photos with no date recorded are left out while dates are chosen.", SearchText.NoneMatch(new PhotoFilter(CapturedFrom: new DateOnly(2026, 1, 1))));
    }

    [Fact]
    public void The_same_search_is_told_from_another()
    {
        var jpeg = new PhotoFilter(FileTypes: ["image/jpeg"]);
        Assert.True(new SearchQuery(" dog ").IsSameAs(new SearchQuery("dog")));
        Assert.False(new SearchQuery("dog").IsSameAs(new SearchQuery("dogs")));
        Assert.False(new SearchQuery("dog").IsSameAs(new SearchQuery("dog", Filter: jpeg)));
        Assert.True(new SearchQuery(SimilarTo: new LikePhoto(3)).IsSameAs(new SearchQuery(SimilarTo: new LikePhoto(3, "a.jpg"))));
        Assert.False(new SearchQuery(SimilarTo: new LikePhoto(3)).IsSameAs(new SearchQuery(SimilarTo: new LikePhoto(4))));
        Assert.False(new SearchQuery(SimilarTo: new LikePhoto(3)).IsSameAs(SearchQuery.None));

        // A date range typed backwards is the same range.
        var forwards = new PhotoFilter(CapturedFrom: new DateOnly(2026, 1, 1), CapturedTo: new DateOnly(2026, 2, 1));
        var backwards = new PhotoFilter(CapturedFrom: new DateOnly(2026, 2, 1), CapturedTo: new DateOnly(2026, 1, 1));
        Assert.True(new SearchQuery(Filter: forwards).IsSameAs(new SearchQuery(Filter: backwards)));
    }
}
