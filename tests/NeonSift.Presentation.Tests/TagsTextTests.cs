using System.Globalization;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

/// <summary>What is said about tags, and the requests putting one on photos or taking it off takes.</summary>
public sealed class TagsTextTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public TagsTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TagInfo[] s_all =
    [
        new(1, "Anna", 40), new(2, "beach", 1200), new(3, "Bergen", 3), new(4, "Hanna", 7), new(5, "sea", 90),
    ];

    [Fact]
    public void The_question_says_whose_tags_they_are_and_on_how_many_of_several_each_is()
    {
        Assert.Equal("Tags on this photo", TagsText.Heading(1));
        Assert.Equal("Tags on 1,200 photos", TagsText.Heading(1200));
        Assert.Equal("This photo has no tags yet.", TagsText.NoneOn(1));
        Assert.Equal("None of these photos has a tag yet.", TagsText.NoneOn(3));

        Assert.Equal("beach", TagsText.On(new TagInfo(2, "beach", 1), 1));
        Assert.Equal("beach, on all 12", TagsText.On(new TagInfo(2, "beach", 12), 12));
        Assert.Equal("beach, on 3 of 1,200", TagsText.On(new TagInfo(2, "beach", 3), 1200));
        Assert.Equal("Take “beach” off this photo", TagsText.TakeOff(s_all[1], 1));
        Assert.Equal("Take “beach” off these photos", TagsText.TakeOff(s_all[1], 5));
    }

    [Fact]
    public void Tags_there_are_are_offered_as_a_name_is_typed_but_not_one_every_photo_has()
    {
        // Nothing typed: the most used first.
        Assert.Equal(["beach", "sea", "Anna", "Hanna", "Bergen"], TagsText.Suggestions(s_all, [], "", 4));

        // Whatever the case, anywhere in the name, those that begin with it first.
        Assert.Equal(["Anna", "Hanna"], TagsText.Suggestions(s_all, [], " ann ", 4));
        Assert.Equal(["beach", "Bergen"], TagsText.Suggestions(s_all, [], "BE", 4));
        Assert.Empty(TagsText.Suggestions(s_all, [], "zebra", 4));

        // On every one of the photos already: not offered. On some of them: offered, for the rest.
        Assert.Equal(["Bergen"], TagsText.Suggestions(s_all, [new TagInfo(2, "beach", 4)], "be", 4));
        Assert.Equal(["beach", "Bergen"], TagsText.Suggestions(s_all, [new TagInfo(2, "beach", 3)], "be", 4));

        var many = Enumerable.Range(1, 30).Select(i => new TagInfo(i, $"trip {i:D2}", i)).ToArray();
        Assert.Equal(TagsText.MostSuggested, TagsText.Suggestions(many, [], "trip", 1).Count);
    }

    [Fact]
    public void A_name_that_will_not_do_is_said_before_the_engine_is_asked_and_the_engines_refusal_after()
    {
        Assert.Null(TagsText.NameProblem("  beach  "));
        Assert.Equal("Type a tag first.", TagsText.NameProblem("   "));
        Assert.Equal("Type a tag first.", TagsText.NameProblem(null));
        Assert.Equal("A tag can be up to 50 characters. This one has 51.", TagsText.NameProblem(new string('a', 51)));
        Assert.Equal("A tag cannot have line breaks or tabs in it.", TagsText.NameProblem("a\tb"));

        Assert.Equal("There is already a tag “Sea”. Choose another name.", TagsText.Refusal(new NeonSiftApiException(new ApiError("name_taken", "taken")), " Sea "));
        Assert.Equal("The engine said why.", TagsText.Refusal(new NeonSiftApiException(new ApiError("invalid_name", "The engine said why.")), "x"));
    }

    [Fact]
    public void What_came_of_putting_a_tag_on_or_taking_it_off_is_said_in_full()
    {
        var tag = new TagInfo(2, "beach", 9);
        Assert.Equal("Put “beach” on 1 photo.", TagsText.Added(new TagChange(1, 0, 0, tag), "beach"));
        Assert.Equal("Put “beach” on 1,200 photos. 3 had it already. 1 is no longer in the library.", TagsText.Added(new TagChange(1200, 3, 1, tag), "beach"));
        Assert.Equal("That photo already has “beach”.", TagsText.Added(new TagChange(0, 1, 0, tag), "beach"));
        Assert.Equal("Those photos already have “beach”.", TagsText.Added(new TagChange(0, 4, 0, tag), "beach"));
        Assert.Equal("“beach” was put on nothing. 2 are no longer in the library.", TagsText.Added(new TagChange(0, 0, 2, null), "beach"));

        Assert.Equal("Took “beach” off 1 photo.", TagsText.Removed(new TagChange(1, 0, 0, tag), "beach"));
        Assert.Equal("Took “beach” off 5 photos. It is on no photo now, so the tag is gone.", TagsText.Removed(new TagChange(5, 2, 0, null), "beach"));
        Assert.Equal("“beach” was on none of them.", TagsText.Removed(new TagChange(0, 5, 0, tag), "beach"));
    }

    [Fact]
    public void Renaming_and_removing_a_tag_everywhere_say_what_goes_and_what_stays()
    {
        Assert.Equal("beach, 1,200 photos", TagsText.Row(s_all[1]));
        Assert.Equal("Rename “beach”", TagsText.RenameOf(s_all[1]));
        Assert.Equal("Remove “beach”", TagsText.RemoveOf(s_all[1]));
        Assert.Equal("Renamed “beach” to “Beach days”.", TagsText.Renamed("beach", "Beach days"));
        Assert.Equal(
            "Remove “beach” from all 1,200 photos that have it? The photos stay in your library, and their files are not touched.",
            TagsText.RemoveQuestion(s_all[1]));
        Assert.Equal(
            "Remove “one” from the 1 photo that has it? The photo stays in your library, and its file is not touched.",
            TagsText.RemoveQuestion(new TagInfo(9, "one", 1)));
        Assert.Equal("The tag “beach” was removed. Its photos are still in your library.", TagsText.Deleted("beach"));
    }

    [Fact]
    public void A_photos_tags_are_one_of_its_facts_when_it_has_any()
    {
        var photo = LibraryClient.Photo(1, new DateTime(2026, 1, 1));
        var tagged = new AssetDetail(photo, "Trips", "2026", 100, [new TagInfo(2, "beach", 1), new TagInfo(5, "sea", 1)]);

        Assert.Contains(("Tags", "beach, sea"), PhotoText.Facts(photo, tagged));
        Assert.DoesNotContain(PhotoText.Facts(photo, tagged with { Tags = [] }), fact => fact.Name == "Tags");
        Assert.DoesNotContain(PhotoText.Facts(photo, tagged with { Tags = null }), fact => fact.Name == "Tags");      // an engine older than tags
        Assert.DoesNotContain(PhotoText.Facts(photo, null), fact => fact.Name == "Tags");
    }

    /// <summary>Counts what it is asked, a request at a time.</summary>
    private sealed class Tagging : FakeNeonSiftClient
    {
        public List<int> Asked { get; } = [];

        public int GoneAfter { get; init; } = int.MaxValue;

        public override Task<TagPhotosResult> TagAsync(string name, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default)
        {
            Asked.Add(assetIds.Count);
            return Task.FromResult(new TagPhotosResult(assetIds.Count - 1, 1, 0, new TagInfo(4, name.ToUpperInvariant(), Asked.Sum())));
        }

        public override Task<TagPhotosResult?> UntagAsync(long tagId, IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default)
        {
            Asked.Add(assetIds.Count);
            return Task.FromResult(Asked.Count > GoneAfter ? null : new TagPhotosResult(assetIds.Count, 0, 0, Asked.Count == GoneAfter ? null : new TagInfo(tagId, "t", 1)));
        }

        public override Task<IReadOnlyList<TagInfo>> GetTagsOfAsync(IReadOnlyList<long> assetIds, CancellationToken cancellationToken = default)
        {
            Asked.Add(assetIds.Count);
            return Task.FromResult<IReadOnlyList<TagInfo>>([new TagInfo(2, "sea", assetIds.Count), new TagInfo(1, "Beach", 1)]);
        }
    }

    [Fact]
    public void Photos_shown_for_a_tag_or_found_by_words_are_asked_for_again_when_tags_change()
    {
        // The photos of a chosen tag, browsed or searched.
        Assert.True(TagsText.Stale(new SearchQuery(Filter: new PhotoFilter(Tags: [4])), found: false));
        Assert.True(TagsText.Stale(new SearchQuery("beach", Filter: new PhotoFilter(Tags: [4])), found: true));

        // Words also find a tag by its name, with no tag chosen: taking it off the only photo it found must take the photo away.
        Assert.True(TagsText.Stale(new SearchQuery("lisbon"), found: true));
        Assert.True(TagsText.Stale(new SearchQuery("lisbon", Filter: new PhotoFilter(Cameras: ["Maker 7"])), found: true));

        // The library as it is, other filters, and photos like another: the same whatever their tags.
        Assert.False(TagsText.Stale(SearchQuery.None, found: false));
        Assert.False(TagsText.Stale(new SearchQuery(Filter: new PhotoFilter(Cameras: ["Maker 7"])), found: false));
        Assert.False(TagsText.Stale(new SearchQuery("lisbon"), found: false));     // the words are still being looked for: that answer is new anyway
        Assert.False(TagsText.Stale(new SearchQuery(SimilarTo: new LikePhoto(7, "a.jpg")), found: true));
    }

    [Fact]
    public async Task More_photos_than_one_request_takes_are_asked_in_several_and_what_came_of_them_is_added_up()
    {
        var ids = Enumerable.Range(1, TagPhotosRequest.MaxPhotos + 10).Select(i => (long)i).ToArray();

        var adding = new Tagging();
        var added = await TagPhotos.AddAsync(adding, "sea", ids, Token);
        Assert.Equal([TagPhotosRequest.MaxPhotos, 10], adding.Asked);
        Assert.Equal((ids.Length - 2, 2, 0), (added.Changed, added.Unchanged, added.NotFound));
        Assert.Equal("SEA", added.Tag?.Name);       // as the engine has it

        var listing = new Tagging();
        var on = await TagPhotos.OfAsync(listing, ids, Token);
        Assert.Equal([new TagInfo(1, "Beach", 2), new TagInfo(2, "sea", ids.Length)], on);     // by name, the counts added up

        var removing = new Tagging();
        var removed = await TagPhotos.RemoveAsync(removing, 4, ids, Token);
        Assert.Equal((ids.Length, 2), (removed!.Changed, removing.Asked.Count));
        Assert.NotNull(removed.Tag);
    }

    [Fact]
    public async Task A_tag_that_went_with_its_last_photo_is_not_asked_for_again_and_one_that_was_never_there_says_so()
    {
        var ids = Enumerable.Range(1, TagPhotosRequest.MaxPhotos + 10).Select(i => (long)i).ToArray();

        var last = new Tagging { GoneAfter = 1 };
        var removed = await TagPhotos.RemoveAsync(last, 4, ids, Token);
        Assert.Equal((TagPhotosRequest.MaxPhotos, 1), (removed!.Changed, last.Asked.Count));
        Assert.Null(removed.Tag);

        Assert.Null(await TagPhotos.RemoveAsync(new Tagging { GoneAfter = 0 }, 4, ids, Token));
        Assert.Equal(new TagChange(0, 0, 0, null), await TagPhotos.RemoveAsync(new Tagging(), 4, [], Token));
    }
}
