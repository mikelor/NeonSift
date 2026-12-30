using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class SearchQueryTests
{
    [Fact]
    public void Words_or_a_photo_make_a_search_and_filters_alone_do_not()
    {
        Assert.False(SearchQuery.None.IsActive);
        Assert.False(new SearchQuery("   ").IsActive);
        Assert.False(new SearchQuery(Filter: new PhotoFilter(CapturedFrom: new DateOnly(2024, 1, 1))).IsActive);
        Assert.True(new SearchQuery(Filter: new PhotoFilter(CapturedFrom: new DateOnly(2024, 1, 1))).HasFilters);
        Assert.True(new SearchQuery("dog").IsActive);
        Assert.True(new SearchQuery(SimilarTo: LikePhoto.Of(LibraryClient.Photo(7))).IsActive);
    }

    [Fact]
    public void The_request_carries_trimmed_words_or_the_photo_and_a_backwards_date_range_is_turned_round()
    {
        var volume = Guid.NewGuid();
        var words = new SearchQuery("  dog on a beach ", Filter: new PhotoFilter([volume], CapturedFrom: new DateOnly(2024, 12, 31), CapturedTo: new DateOnly(2024, 1, 1))).ToRequest();
        var like = new SearchQuery("ignored", SimilarTo: LikePhoto.Of(LibraryClient.Photo(7)), Filter: new PhotoFilter(CapturedFrom: new DateOnly(2020, 5, 5))).ToRequest();

        Assert.Equal(
            new SearchRequest("dog on a beach", TopK: SearchQuery.TopK, Filter: new PhotoFilter([volume], CapturedFrom: new DateOnly(2024, 1, 1), CapturedTo: new DateOnly(2024, 12, 31))),
            words);
        Assert.Equal(new SearchRequest(SimilarToAssetId: 7, TopK: SearchQuery.TopK, Filter: new PhotoFilter(CapturedFrom: new DateOnly(2020, 5, 5))), like);
        Assert.Equal("“dog”", new SearchQuery(" dog ").Describe());
        Assert.Equal("photos like IMG_0007.jpg", new SearchQuery(SimilarTo: LikePhoto.Of(LibraryClient.Photo(7))).Describe());
    }
}
