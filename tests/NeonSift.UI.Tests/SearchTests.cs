using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI.Components;
using NeonSift.UI.Pages;
using NeonSift.UI.Services;

namespace NeonSift.UI.Tests;

public sealed class SearchBarTests : UiTestContext
{
    private static readonly TimeSpan s_pause = TimeSpan.FromMilliseconds(40);

    private List<SearchChange> _changes = [];

    private (IRenderedComponent<SearchBar> Bar, List<SearchQuery> Sent) RenderBar(SearchQuery? query = null)
    {
        var sent = new List<SearchQuery>();
        _changes = [];
        IRenderedComponent<SearchBar> bar = null!;
        bar = Render<SearchBar>(parameters => parameters
            .Add(p => p.Query, query ?? SearchQuery.None)
            .Add(p => p.Pause, s_pause)
            .Add(p => p.QueryChanged, change =>
            {
                _changes.Add(change);
                sent.Add(change.Query);
                bar.Render(again => again.Add(p => p.Query, change.Query));
            }));
        return (bar, sent);
    }

    [Fact]
    public void Typing_sends_one_search_once_the_typing_stops()
    {
        var (bar, sent) = RenderBar();
        var box = bar.Find("input[type=search]");

        box.Input("d");
        box.Input("do");
        box.Input("dog");
        Assert.Empty(sent);                                   // still within the pause

        bar.WaitForAssertion(() => Assert.Equal(["dog"], sent.Select(q => q.Text)));
        Assert.Equal("dog", bar.Find("input[type=search]").GetAttribute("value"));
    }

    [Fact]
    public async Task Enter_sends_at_once_and_the_pause_does_not_send_it_again()
    {
        var (bar, sent) = RenderBar();
        var box = bar.Find("input[type=search]");

        box.Input("red car");
        box.KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal(["red car"], sent.Select(q => q.Text));

        await Task.Delay(s_pause * 4, Xunit.TestContext.Current.CancellationToken);
        Assert.Single(sent);
    }

    [Fact]
    public void Escape_and_the_button_go_back_to_all_photos()
    {
        var (bar, sent) = RenderBar(new SearchQuery("dog", Filter: new PhotoFilter(CapturedFrom: new DateOnly(2024, 1, 1))));

        bar.Find("input[type=search]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Equal(SearchQuery.None, sent[^1]);
        Assert.Empty(bar.FindAll(".ns-chip"));
        Assert.Empty(bar.FindAll(".ns-show-all"));

        bar.Render(parameters => parameters.Add(p => p.Query, new SearchQuery("cat")));
        bar.Find(".ns-show-all").Click();
        Assert.Equal(SearchQuery.None, sent[^1]);
    }

    private static readonly Guid s_pictures = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid s_card = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

    private void TwoVolumes()
    {
        Library.Volumes.Add(new VolumeInfo(s_pictures, "Pictures", "NTFS", false, true, @"E:\", DateTimeOffset.UtcNow));
        Library.Volumes.Add(new VolumeInfo(s_card, "", "exFAT", true, false, @"F:\", DateTimeOffset.UtcNow));
    }

    private static string[] Choices(IRenderedComponent<SearchBar> bar, string list) =>
        [.. bar.FindAll($"{list} label").Select(choice => choice.TextContent.Trim())];

    private static string Says(IRenderedComponent<SearchBar> bar, string list) => bar.Find($"{list} button").GetAttribute("aria-label")!;

    private static string[] Options(IRenderedComponent<SearchBar> bar, string select) =>
        [.. bar.FindAll($"{select} option").Select(option => option.TextContent.Trim())];

    [Fact]
    public void Filters_are_offered_with_no_search_and_each_change_is_sent()
    {
        TwoVolumes();
        var (bar, sent) = RenderBar();
        Assert.Empty(bar.FindAll(".ns-filters select"));                  // folded away, so the photos have the room
        Assert.Equal("false", bar.Find(".ns-filters-toggle").GetAttribute("aria-expanded"));

        bar.Find(".ns-filters-toggle").Click();
        bar.WaitForAssertion(() => Assert.Equal(["Maker Model 7", "Other 1"], Choices(bar, ".ns-filter-camera")));
        Assert.Equal("true", bar.Find(".ns-filters-toggle").GetAttribute("aria-expanded"));
        Assert.Equal(["Pictures", "Unnamed volume (not connected)"], Choices(bar, ".ns-filter-volume"));
        Assert.Equal(["RAW, any kind", "JPEG", "RAW (CR3)"], Choices(bar, ".ns-filter-type"));
        Assert.Equal(["On: every volume", "Camera: any camera", "File type: any type"], [Says(bar, ".ns-filter-volume"), Says(bar, ".ns-filter-camera"), Says(bar, ".ns-filter-type")]);

        bar.FindAll(".ns-filters input[type=date]")[0].Change("2024-06-01");
        bar.FindAll(".ns-filters input[type=date]")[1].Change("2024-06-30");
        bar.Find($"input[value='{s_card}']").Change(true);
        bar.Find("input[value='Other 1']").Change(true);
        bar.Find("input[value=raw]").Change(true);
        var all = new PhotoFilter([s_card], null, ["Other 1"], ["raw"], new DateOnly(2024, 6, 1), new DateOnly(2024, 6, 30));
        Assert.Equal(new SearchQuery(Filter: all), sent[^1]);
        Assert.Equal(5, sent.Count);

        // A date field emptied, and a box no longer ticked, take the filter off.
        bar.FindAll(".ns-filters input[type=date]")[0].Change(string.Empty);
        bar.Find($"input[value='{s_card}']").Change(false);
        Assert.Equal(new SearchQuery(Filter: all with { Volumes = [], CapturedFrom = null }), sent[^1]);
    }

    [Fact]
    public void Several_can_be_chosen_of_one_filter_and_each_is_shown_and_taken_off_by_itself()
    {
        TwoVolumes();
        var (bar, sent) = RenderBar(new SearchQuery(Filter: new PhotoFilter([s_pictures], @"Photos\2024")));
        bar.Find(".ns-filters-toggle").Click();
        bar.WaitForAssertion(() => Assert.NotEmpty(bar.FindAll("input[value='Other 1']")));

        // Ticked last to first; kept in the order of the list, so the same choices are one address.
        bar.Find("input[value='Other 1']").Change(true);
        bar.Find("input[value='Maker Model 7']").Change(true);
        Assert.Equal(["Maker Model 7", "Other 1"], sent[^1].Filter.Cameras);
        Assert.Equal("Camera: 2 cameras", Says(bar, ".ns-filter-camera"));
        Assert.Equal(@"Photos\2024", sent[^1].Filter.Folder);

        // A folder is on one volume, so with a second it is let go.
        bar.Find($"input[value='{s_card}']").Change(true);
        Assert.Equal(new PhotoFilter([s_pictures, s_card], null, ["Maker Model 7", "Other 1"]), sent[^1].Filter);
        Assert.Equal(["On Pictures", "On Unnamed volume", "Maker Model 7", "Other 1"], bar.FindAll(".ns-chip span:first-child").Select(chip => chip.TextContent));

        bar.FindAll(".ns-chip")[0].Click();
        bar.FindAll(".ns-chip")[1].Click();
        Assert.Equal(new PhotoFilter([s_card], null, ["Other 1"]), sent[^1].Filter);
        Assert.False(bar.Find("input[value='Maker Model 7']").HasAttribute("checked"));
        Assert.True(bar.Find("input[value='Other 1']").HasAttribute("checked"));
    }

    [Fact]
    public void Tags_put_on_photos_on_the_pc_narrow_them_here_and_are_named_among_the_filters_in_use()
    {
        Library.Tags.AddRange([new TagInfo(4, "beach", 12), new TagInfo(9, "Sea", 1)]);
        var (bar, sent) = RenderBar();
        bar.Find(".ns-filters-toggle").Click();
        bar.WaitForAssertion(() => Assert.Equal(["beach, 12 photos", "Sea, 1 photo"], Choices(bar, ".ns-filter-tag")));
        Assert.Equal("Tag: any tag", Says(bar, ".ns-filter-tag"));

        bar.Find("input[value='9']").Change(true);
        bar.Find("input[value='4']").Change(true);
        Assert.Equal([4L, 9L], sent[^1].Filter.Tags);
        Assert.Equal("Tag: 2 tags", Says(bar, ".ns-filter-tag"));
        Assert.Equal(["Tagged beach", "Tagged Sea"], bar.FindAll(".ns-chip span:first-child").Select(chip => chip.TextContent));

        bar.FindAll(".ns-chip")[0].Click();
        Assert.Equal(new PhotoFilter(Tags: [9]), sent[^1].Filter);

        // Nothing here adds a tag, renames one or removes one.
        Assert.DoesNotContain("Rename", bar.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bookmark_with_a_tag_names_it_at_once_and_one_removed_since_can_still_be_taken_off()
    {
        Library.Tags.Add(new TagInfo(4, "beach", 12));
        var (bar, sent) = RenderBar(new SearchQuery(Filter: new PhotoFilter(Tags: [4, 77])));

        bar.WaitForAssertion(() => Assert.Equal(["Tagged beach", "Tagged one no longer there"], bar.FindAll(".ns-chip span:first-child").Select(chip => chip.TextContent)));
        bar.Find(".ns-filters-toggle").Click();
        bar.WaitForAssertion(() => Assert.Equal(["one no longer there", "beach, 12 photos"], Choices(bar, ".ns-filter-tag")));

        bar.FindAll(".ns-chip")[1].Click();
        Assert.Equal(new PhotoFilter(Tags: [4]), sent[^1].Filter);
    }

    [Fact]
    public void Two_tags_in_the_address_read_alike_until_the_engine_names_them_and_nothing_breaks()
    {
        // A page opened or reloaded with two tags chosen: both chips say the same until the tags are listed.
        var held = new TaskCompletionSource();
        Library.TagsHeld = held.Task;
        Library.Tags.AddRange([new TagInfo(4, "beach", 12), new TagInfo(9, "Sea", 1)]);
        var (bar, _) = RenderBar(new SearchQuery(Filter: new PhotoFilter(Tags: [4, 9])));
        Assert.Equal(["Tagged one chosen", "Tagged one chosen"], bar.FindAll(".ns-chip span:first-child").Select(chip => chip.TextContent));

        held.SetResult();
        bar.WaitForAssertion(() => Assert.Equal(["Tagged beach", "Tagged Sea"], bar.FindAll(".ns-chip span:first-child").Select(chip => chip.TextContent)));
    }

    [Fact]
    public void Two_tags_that_are_gone_read_alike_and_each_filter_can_still_be_taken_off()
    {
        Library.Tags.Add(new TagInfo(4, "beach", 12));
        var (bar, sent) = RenderBar(new SearchQuery(Filter: new PhotoFilter(Cameras: ["Maker 7"], Tags: [4, 77, 78])));
        bar.WaitForAssertion(() => Assert.Equal(
            ["Maker 7", "Tagged beach", "Tagged one no longer there", "Tagged one no longer there"], bar.FindAll(".ns-chip span:first-child").Select(chip => chip.TextContent)));

        bar.FindAll(".ns-chip")[0].Click();
        Assert.Equal(new PhotoFilter(Tags: [4, 77, 78]), sent[^1].Filter);
        bar.FindAll(".ns-chip")[1].Click();
        Assert.Equal(new PhotoFilter(Tags: [4, 78]), sent[^1].Filter);
        Assert.Equal(["Tagged beach", "Tagged one no longer there"], bar.FindAll(".ns-chip span:first-child").Select(chip => chip.TextContent));
    }

    [Fact]
    public void When_the_tags_cannot_be_listed_two_chosen_stay_unnamed_and_another_filter_still_comes_off()
    {
        Library.TagsFailure = new HttpRequestException("Not Found", null, System.Net.HttpStatusCode.NotFound);
        var (bar, sent) = RenderBar(new SearchQuery(Filter: new PhotoFilter(Cameras: ["Maker 7"], Tags: [4, 9])));

        bar.FindAll(".ns-chip")[0].Click();
        Assert.Equal(new PhotoFilter(Tags: [4, 9]), sent[^1].Filter);
        Assert.Equal(["Tagged one chosen", "Tagged one chosen"], bar.FindAll(".ns-chip span:first-child").Select(chip => chip.TextContent));
    }

    [Fact]
    public void An_engine_with_no_tags_to_list_offers_no_tag_filter_and_every_other_filter_still()
    {
        TwoVolumes();
        Library.TagsFailure = new HttpRequestException("Not Found", null, System.Net.HttpStatusCode.NotFound);
        var (bar, _) = RenderBar();

        bar.Find(".ns-filters-toggle").Click();
        bar.WaitForAssertion(() => Assert.Equal(["Maker Model 7", "Other 1"], Choices(bar, ".ns-filter-camera")));
        Assert.Empty(bar.FindAll(".ns-filter-tag"));
    }

    [Fact]
    public void What_was_removed_leaves_the_keyboard_on_the_filters_button()
    {
        var (bar, _) = RenderBar(new SearchQuery("dog", Filter: new PhotoFilter(Cameras: ["a", "b"])));

        bar.FindAll(".ns-chip")[0].Click();
        JSInterop.VerifyFocusAsyncInvoke(1);
        bar.Find(".ns-show-all").Click();
        JSInterop.VerifyFocusAsyncInvoke(2);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.NotFound)]
    [InlineData(System.Net.HttpStatusCode.Forbidden)]        // what a paired phone is told of anything not on its list
    public void An_engine_too_old_to_filter_is_named_and_no_filter_is_offered(System.Net.HttpStatusCode answer)
    {
        Library.ChoicesFailure = new HttpRequestException("no such thing", null, answer);
        var (bar, _) = RenderBar();

        bar.Find(".ns-filters-toggle").Click();

        bar.WaitForAssertion(() => Assert.Contains("older version that cannot filter", bar.Find(".ns-filters").TextContent, StringComparison.Ordinal));
        Assert.Empty(bar.FindAll(".ns-filters input"));
    }

    [Fact]
    public void Each_filter_in_use_is_shown_and_can_be_taken_off_by_itself()
    {
        TwoVolumes();
        var filter = new PhotoFilter([s_pictures], @"Photos\2024\Trip", ["Other 1"], ["raw:cr3"], new DateOnly(2024, 6, 1));
        var (bar, sent) = RenderBar(new SearchQuery("dog", Filter: filter));

        bar.WaitForAssertion(() => Assert.Equal(
            ["From 1 Jun 2024", "In Trip", "Other 1", "RAW (CR3)"], bar.FindAll(".ns-chip span:first-child").Select(chip => chip.TextContent)));
        Assert.Equal(@"Remove filter: Photos\2024\Trip on Pictures", bar.FindAll(".ns-chip")[1].GetAttribute("aria-label"));

        bar.FindAll(".ns-chip")[1].Click();
        Assert.Equal(new SearchQuery("dog", Filter: filter with { Volumes = [], Folder = null }), sent[^1]);
        bar.FindAll(".ns-chip")[1].Click();
        Assert.Equal(new SearchQuery("dog", Filter: new PhotoFilter(FileTypes: ["raw:cr3"], CapturedFrom: new DateOnly(2024, 6, 1))), sent[^1]);
    }

    [Fact]
    public void The_folder_filter_is_walked_down_and_back_up_from_the_watched_folder()
    {
        Library.Volumes.Add(LibraryClient.Volume(true, DateTimeOffset.UtcNow));
        var volume = Library.Volumes[0].VolumeId;
        Library.Roots.Add(LibraryClient.Root(1, @"Users\me\Photos"));
        Library.Subfolders[@"Users\me\Photos"] = ["2023", "2024"];
        Library.Subfolders[@"Users\me\Photos\2024"] = ["Trip"];
        var (bar, sent) = RenderBar();
        bar.Find(".ns-filters-toggle").Click();
        bar.WaitForAssertion(() => Assert.Equal(["any folder", @"Users\me\Photos (Pictures)"], Options(bar, ".ns-filter-folder")));
        Assert.Empty(bar.FindAll(".ns-filter-volume"));                   // one volume is nothing to choose

        bar.Find(".ns-filter-folder").Change($@"{volume}|Users\me\Photos");
        Assert.Equal(new PhotoFilter([volume], @"Users\me\Photos"), sent[^1].Filter);
        bar.WaitForAssertion(() => Assert.Equal(["any folder", "Photos", "2023", "2024"], Options(bar, ".ns-filter-folder")));

        bar.Find(".ns-filter-folder").Change($@"{volume}|Users\me\Photos\2024");
        bar.WaitForAssertion(() => Assert.Equal(["any folder", "Photos", "2024", "Trip"], Options(bar, ".ns-filter-folder")));
        Assert.Equal($@"{volume}|Users\me\Photos\2024", bar.Find(".ns-filter-folder").GetAttribute("value"));

        bar.Find(".ns-filter-folder").Change(string.Empty);
        Assert.Equal(PhotoFilter.None, sent[^1].Filter);
    }

    [Fact]
    public void Typing_is_one_stretch_until_enter_or_leaving_the_box()
    {
        var (bar, _) = RenderBar();
        bar.Find("input[type=search]").Input("dog");
        bar.WaitForAssertion(() => Assert.Equal([true], _changes.Select(change => change.Typing)));

        bar.Find("input[type=search]").Blur();
        bar.WaitForAssertion(() => Assert.Equal([new SearchChange(new SearchQuery("dog"), true), new SearchChange(new SearchQuery("dog"))], _changes.ToArray()));
    }

    [Fact]
    public void A_photo_being_compared_against_is_shown_and_words_take_its_place()
    {
        var photo = LibraryClient.Photo(7);
        var (bar, sent) = RenderBar(new SearchQuery(SimilarTo: LikePhoto.Of(photo), Filter: new PhotoFilter(CapturedTo: new DateOnly(2024, 6, 30))));

        Assert.Contains("Like IMG_0007.jpg", bar.Find(".ns-like").TextContent, StringComparison.Ordinal);
        Assert.Equal($"thumbs/{7:x32}_grid", bar.Find(".ns-like img").GetAttribute("src"));

        var box = bar.Find("input[type=search]");
        box.Input("boats");
        box.KeyDown(new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal(new SearchQuery("boats", Filter: new PhotoFilter(CapturedTo: new DateOnly(2024, 6, 30))), sent[^1]);     // the filter stays, the photo goes
        Assert.Empty(bar.FindAll(".ns-like"));
    }

    [Fact]
    public void The_box_follows_a_search_started_elsewhere()
    {
        var (bar, _) = RenderBar(new SearchQuery("dog"));
        Assert.Equal("dog", bar.Find("input[type=search]").GetAttribute("value"));

        bar.Render(parameters => parameters.Add(p => p.Query, new SearchQuery(SimilarTo: LikePhoto.Of(LibraryClient.Photo(3)))));

        Assert.Equal(string.Empty, bar.Find("input[type=search]").GetAttribute("value"));
    }
}

public sealed class SearchResultsTests : UiTestContext
{
    public SearchResultsTests()
    {
        for (var i = 1; i <= 5; i++)
        {
            Library.Assets.Add(LibraryClient.Photo(i, new DateTime(2026, 6, i, 10, 0, 0)));
        }
    }

    private IRenderedComponent<SearchResults> RenderResults(SearchQuery query, Action<AssetInfo>? onFindSimilar = null) =>
        Render<SearchResults>(parameters =>
        {
            parameters.Add(p => p.Query, query);
            if (onFindSimilar is not null)
            {
                parameters.Add(p => p.OnFindSimilar, onFindSimilar);
            }
        });

    [Fact]
    public void Hits_are_shown_closest_first_with_how_many_and_how_long()
    {
        var results = RenderResults(new SearchQuery(" dog "));

        results.WaitForAssertion(() => Assert.Equal(5, results.FindAll(".ns-found-grid .ns-cell").Count));
        Assert.Equal(new SearchRequest("dog", TopK: SearchQuery.TopK), Assert.Single(Library.Searches));
        Assert.Equal("5 photos found among 5, closest first, in 12 ms", results.Find(".ns-found-count").TextContent.Trim());
        Assert.Equal($"thumbs/{1:x32}_grid", results.FindAll(".ns-found-grid img")[0].GetAttribute("src"));
        Assert.Equal(["0", "1", "2", "3", "4"], results.FindAll(".ns-cell").Select(cell => cell.GetAttribute("data-index")));
    }

    [Fact]
    public void Photos_that_became_searchable_since_are_offered_and_what_is_shown_stays_until_the_person_searches_again()
    {
        Library.Statuses.Writer.TryWrite(new Processing(100, 100, 5, 95, 20, "cpu"));
        var results = RenderResults(new SearchQuery("dog"));
        results.WaitForAssertion(() => Assert.Equal(5, results.FindAll(".ns-cell").Count));
        Assert.Empty(results.FindAll(".ns-search-again"));

        Library.Assets.Add(LibraryClient.Photo(6, new DateTime(2026, 6, 6, 10, 0, 0)));
        Library.Statuses.Writer.TryWrite(new Processing(100, 100, 5, 95, 20, "cpu"));
        Library.Statuses.Writer.TryWrite(new Processing(100, 100, 80, 20, 20, "cpu"));
        results.WaitForAssertion(() => Assert.Equal("More photos can be searched now.", results.Find(".ns-found-more").TextContent));
        Assert.Equal(5, results.FindAll(".ns-cell").Count);
        Assert.Single(Library.Searches);

        results.Find(".ns-search-again").Click();
        results.WaitForAssertion(() => Assert.Equal(6, results.FindAll(".ns-cell").Count));
        Assert.Empty(results.FindAll(".ns-search-again"));

        // Typing does not wait for the newest photos; asking for them does. The keyboard goes on to the first photo.
        Assert.Equal([false, true], Library.Searches.Select(search => search.UpToDate));
        results.WaitForAssertion(() => Assert.Contains(JSInterop.Invocations, call => call.Identifier == "focusCell" && Equals(call.Arguments[1], 0)));
    }

    [Fact]
    public void An_answer_that_lacks_photos_ready_before_it_is_offered_again_with_the_answer()
    {
        Library.OnSearch = (request, _) => Task.FromResult(new SearchResponse(
            [new SearchHit(LibraryClient.Photo(1), 0.9f)], request.UpToDate ? 10_300 : 10_000, 1, "m", IsBehind: !request.UpToDate));
        Library.Statuses.Writer.TryWrite(new Idle(10_300, 10_300, 10_300));
        var results = RenderResults(new SearchQuery("dog"));

        // No other status comes after this one.
        results.WaitForAssertion(() => Assert.Single(results.FindAll(".ns-search-again")));
        results.Find(".ns-search-again").Click();
        results.WaitForAssertion(() => Assert.Empty(results.FindAll(".ns-search-again")));
    }

    [Fact]
    public void A_search_that_found_nothing_is_offered_again_too()
    {
        Library.OnSearch = (_, _) => Task.FromResult(new SearchResponse([], 0, 1, "m"));
        Library.Statuses.Writer.TryWrite(new Processing(100, 100, 0, 100, 20, "cpu"));
        var results = RenderResults(new SearchQuery("dog"));
        results.WaitForAssertion(() => Assert.Contains("No photos are ready to search yet", results.Markup, StringComparison.Ordinal));

        Library.Statuses.Writer.TryWrite(new Idle(100, 100, 100));
        results.WaitForAssertion(() => Assert.Single(results.FindAll(".ns-search-again")));
    }

    [Fact]
    public void A_photo_a_name_found_is_marked_and_the_count_says_how_many_were()
    {
        Library.OnSearch = (_, _) => Task.FromResult(new SearchResponse(
            [.. Library.Assets.Select((asset, i) => new SearchHit(asset, i < 2 ? 0f : 0.4f, ByName: i < 2))], 5, 12.4, "test-model (1)",
            [new SearchName(SearchName.Tag, "Holiday", 4)], Named: 2));

        var results = RenderResults(new SearchQuery("holiday"));

        results.WaitForAssertion(() => Assert.Equal(5, results.FindAll(".ns-found-grid .ns-cell").Count));
        Assert.Equal(
            "5 photos found among 5, closest first, in 12 ms. 2 were found by name. “Holiday” is a tag; its photos come first.",
            results.Find(".ns-found-count").TextContent.Trim());
        Assert.Equal(["By name", "By name"], results.FindAll(".ns-mark-named").Select(mark => mark.TextContent));
        var cells = results.FindAll(".ns-cell");
        Assert.EndsWith(", found by name", cells[0].GetAttribute("aria-label"), StringComparison.Ordinal);
        Assert.StartsWith(Library.Assets[0].FileName + ": Found by a name", cells[0].GetAttribute("title"), StringComparison.Ordinal);
        Assert.DoesNotContain("found by name", cells[2].GetAttribute("aria-label"), StringComparison.Ordinal);
    }

    [Fact]
    public void When_only_names_could_be_searched_the_count_says_so()
    {
        Library.OnSearch = (_, _) => Task.FromResult(new SearchResponse(
            [new SearchHit(Library.Assets[0], 0f, ByName: true)], 0, 2, "", Named: 1, NotDescribed: "The search model is not installed."));

        var results = RenderResults(new SearchQuery("img_0001"));

        results.WaitForAssertion(() => Assert.StartsWith("1 photo found by name, in 2 ms. What is in the pictures was not searched", results.Find(".ns-found-count").TextContent.Trim(), StringComparison.Ordinal));
    }

    [Fact]
    public void A_full_page_of_hits_says_they_are_the_closest_not_all_there_are()
    {
        Library.OnSearch = (request, _) => Task.FromResult(new SearchResponse(
            [.. Enumerable.Range(1, request.TopK).Select(i => new SearchHit(LibraryClient.Photo(i), 0.5f))], 98_765, 1840, "m"));

        var results = RenderResults(new SearchQuery("dog"));

        results.WaitForAssertion(() => Assert.Equal(
            "The 120 closest of 98,765 photos, closest first, in 1.8 s", results.Find(".ns-found-count").TextContent.Trim()));
    }

    [Fact]
    public void A_hit_opens_in_the_viewer_which_steps_through_the_hits_and_not_the_catalog()
    {
        Library.OnSearch = (_, _) => Task.FromResult(new SearchResponse(
            [new SearchHit(Library.Assets[4], 0.9f), new SearchHit(Library.Assets[1], 0.8f)], 5, 3, "m"));
        var results = RenderResults(new SearchQuery("dog"));
        results.WaitForAssertion(() => Assert.Equal(2, results.FindAll(".ns-cell").Count));

        results.FindAll(".ns-cell")[0].Click();
        results.WaitForAssertion(() => Assert.Equal("IMG_0005.jpg", results.Find(".ns-viewer h2").TextContent));
        Assert.Contains("1 of 2 found", results.Find(".ns-position").TextContent, StringComparison.Ordinal);
        Assert.Empty(Library.Pages);                           // the catalog is not paged through for a hit

        results.Find("[role=dialog]").KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        results.WaitForAssertion(() => Assert.Equal("IMG_0002.jpg", results.Find(".ns-viewer h2").TextContent));
        Assert.True(results.Find(".ns-step-next").HasAttribute("disabled"));

        results.Find("[role=dialog]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(results.FindAll(".ns-viewer"));
    }

    [Fact]
    public void Find_similar_in_the_viewer_hands_the_photo_up_and_a_new_search_closes_the_viewer()
    {
        AssetInfo? asked = null;
        var results = RenderResults(new SearchQuery("dog"), photo => asked = photo);
        results.WaitForAssertion(() => Assert.Equal(5, results.FindAll(".ns-cell").Count));
        results.FindAll(".ns-cell")[2].Click();
        results.WaitForAssertion(() => Assert.Equal("IMG_0003.jpg", results.Find(".ns-viewer h2").TextContent));

        results.Find(".ns-find-similar").Click();
        Assert.Equal(Library.Assets[2], asked);

        results.Render(parameters => parameters.Add(p => p.Query, new SearchQuery(SimilarTo: LikePhoto.Of(asked!))));
        results.WaitForAssertion(() => Assert.Equal(4, results.FindAll(".ns-cell").Count));
        Assert.Empty(results.FindAll(".ns-viewer"));
        Assert.Equal(new SearchRequest(SimilarToAssetId: 3, TopK: SearchQuery.TopK), Library.Searches[^1]);
        Assert.DoesNotContain("IMG_0003.jpg", results.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_search_overtaken_by_the_next_is_canceled_and_its_late_answer_is_not_shown()
    {
        var slow = new TaskCompletionSource<SearchResponse>();
        CancellationToken slowToken = default;
        Library.OnSearch = (request, token) =>
        {
            if (request.Text == "do")
            {
                slowToken = token;
                return slow.Task;
            }

            return Task.FromResult(new SearchResponse([new SearchHit(Library.Assets[0], 0.9f)], 5, 2, "m"));
        };

        var results = RenderResults(new SearchQuery("do"));
        Assert.Contains("Searching for “do”", results.Markup, StringComparison.Ordinal);

        results.Render(parameters => parameters.Add(p => p.Query, new SearchQuery("dog")));
        results.WaitForAssertion(() => Assert.Single(results.FindAll(".ns-cell")));
        Assert.True(slowToken.IsCancellationRequested);

        slow.SetResult(new SearchResponse([.. Library.Assets.Select(a => new SearchHit(a, 0.1f))], 5, 900, "m"));
        results.Render();
        Assert.Single(results.FindAll(".ns-cell"));
        Assert.Contains("1 photo found among 5", results.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_late_refusal_or_failure_of_an_overtaken_search_does_not_replace_the_newer_results(bool refused)
    {
        var slow = new TaskCompletionSource<SearchResponse>();
        Library.OnSearch = (request, _) => request.Text == "do"
            ? slow.Task
            : Task.FromResult(new SearchResponse([new SearchHit(Library.Assets[0], 0.9f)], 5, 2, "m"));

        var results = RenderResults(new SearchQuery("do"));
        results.Render(parameters => parameters.Add(p => p.Query, new SearchQuery("dog")));
        results.WaitForAssertion(() => Assert.Single(results.FindAll(".ns-cell")));

        // The engine had already answered the first search when the cancellation reached it.
        slow.SetException(refused
            ? new NeonSiftApiException(new ApiError("search_unavailable", "The model is not installed."))
            : new HttpRequestException("connection reset"));
        results.Render();

        Assert.Single(results.FindAll(".ns-cell"));
        Assert.DoesNotContain("not installed", results.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("connection reset", results.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("search_unavailable", "The model siglip2 is not installed: text_encoder.onnx is missing.", "Search is not ready", true)]
    [InlineData("not_searchable", "This photo is not ready to search yet.", "This photo cannot be compared yet", false)]
    [InlineData("asset_not_found", "There is no such photo.", "That photo is no longer in the catalog", false)]
    [InlineData("invalid_query", "The date range ends before it starts.", "This search could not be run", false)]
    public void A_search_the_engine_refuses_says_why_in_the_engines_words(string code, string message, string heading, bool pointsAtEngine)
    {
        Library.OnSearch = (_, _) => Task.FromException<SearchResponse>(new NeonSiftApiException(new ApiError(code, message)));

        var results = RenderResults(new SearchQuery("dog"));

        results.WaitForAssertion(() => Assert.Equal(heading, results.Find(".ns-empty h2").TextContent));
        Assert.Contains(message, results.Markup, StringComparison.Ordinal);
        Assert.Equal(pointsAtEngine ? ["engine"] : [], results.FindAll(".ns-empty a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void An_engine_that_does_not_answer_is_said_with_a_way_to_try_again()
    {
        Library.OnSearch = (_, _) => Task.FromException<SearchResponse>(new HttpRequestException("connection refused"));
        var results = RenderResults(new SearchQuery("dog"));
        results.WaitForAssertion(() => Assert.Contains("The engine is not answering", results.Markup, StringComparison.Ordinal));

        Library.OnSearch = null;
        results.Find("button").Click();

        results.WaitForAssertion(() => Assert.Equal(5, results.FindAll(".ns-cell").Count));
        Assert.Equal(2, Library.Searches.Count);
    }

    [Fact]
    public void Nothing_found_says_what_would_help()
    {
        long searched = 0;
        Library.OnSearch = (_, _) => Task.FromResult(new SearchResponse([], searched, 4, "m"));

        var results = RenderResults(new SearchQuery("dog"));
        results.WaitForAssertion(() => Assert.Contains("No photos are ready to search yet", results.Markup, StringComparison.Ordinal));
        Assert.Equal("Nothing found for “dog”", results.Find("h2").TextContent);

        searched = 1200;
        results.Render(parameters => parameters.Add(p => p.Query, new SearchQuery("purple elephant")));
        results.WaitForAssertion(() => Assert.Contains("None of the 1,200 searchable photos is close enough", results.Markup, StringComparison.Ordinal));

        results.Render(parameters => parameters.Add(p => p.Query, new SearchQuery("purple elephant", Filter: new PhotoFilter(CapturedFrom: new DateOnly(1999, 1, 1)))));
        results.WaitForAssertion(() => Assert.Contains("matches within the filters above", results.Markup, StringComparison.Ordinal));
        Assert.Equal("Clear the filters", results.Find(".ns-empty button").TextContent);
    }
}

public sealed class HomeSearchTests : UiTestContext
{
    public HomeSearchTests()
    {
        for (var i = 1; i <= 4; i++)
        {
            Library.Assets.Add(LibraryClient.Photo(i, new DateTime(2026, 6, i, 10, 0, 0)));
        }
    }

    [Fact]
    public void Searching_replaces_the_contact_sheet_with_what_was_found_and_clearing_brings_it_back()
    {
        var home = Render<Home>();
        Assert.Single(home.FindAll(".ns-grid"));
        Assert.Empty(home.FindAll(".ns-found"));

        var box = home.Find("input[type=search]");
        box.Input("dog");
        box.KeyDown(new KeyboardEventArgs { Key = "Enter" });

        home.WaitForAssertion(() => Assert.Equal(4, home.FindAll(".ns-found-grid .ns-cell").Count));
        Assert.Empty(home.FindAll(".ns-grid"));

        home.Find(".ns-show-all").Click();
        Assert.Single(home.FindAll(".ns-grid"));
        Assert.Empty(home.FindAll(".ns-found"));
        Assert.Equal(string.Empty, home.Find("input[type=search]").GetAttribute("value"));
    }

    [Fact]
    public void Find_similar_from_a_hit_searches_for_look_alikes_and_keeps_the_filters()
    {
        var home = Render<Home>();
        var box = home.Find("input[type=search]");
        box.Input("dog");
        box.KeyDown(new KeyboardEventArgs { Key = "Enter" });
        home.WaitForAssertion(() => Assert.Equal(4, home.FindAll(".ns-found-grid .ns-cell").Count));
        home.Find(".ns-filters-toggle").Click();
        home.FindAll(".ns-filters input[type=date]")[0].Change("2026-01-01");
        home.WaitForAssertion(() => Assert.Equal(2, Library.Searches.Count));

        home.FindAll(".ns-found-grid .ns-cell")[1].Click();
        home.WaitForAssertion(() => Assert.Equal("IMG_0002.jpg", home.Find(".ns-viewer h2").TextContent));
        home.Find(".ns-find-similar").Click();

        home.WaitForAssertion(() => Assert.Equal(3, home.FindAll(".ns-found-grid .ns-cell").Count));
        Assert.Equal(
            new SearchRequest(SimilarToAssetId: 2, TopK: SearchQuery.TopK, Filter: new PhotoFilter(CapturedFrom: new DateOnly(2026, 1, 1))), Library.Searches[^1]);
        Assert.Contains("Like IMG_0002.jpg", home.Find(".ns-like").TextContent, StringComparison.Ordinal);
        Assert.Empty(home.FindAll(".ns-viewer"));
    }

    [Fact]
    public void A_photo_that_is_not_searchable_yet_is_not_offered_for_find_similar()
    {
        // Found by an engine that has since been told otherwise, or shown from the grid: either
        // way the button is only there when the photo can be compared.
        Library.Assets[0] = LibraryClient.Photo(1, new DateTime(2026, 6, 1, 10, 0, 0), searchable: false);
        var home = Render<Home>();
        var box = home.Find("input[type=search]");
        box.Input("dog");
        box.KeyDown(new KeyboardEventArgs { Key = "Enter" });
        home.WaitForAssertion(() => Assert.Equal(4, home.FindAll(".ns-found-grid .ns-cell").Count));

        home.FindAll(".ns-found-grid .ns-cell")[0].Click();
        home.WaitForAssertion(() => Assert.Equal("IMG_0001.jpg", home.Find(".ns-viewer h2").TextContent));
        Assert.Empty(home.FindAll(".ns-find-similar"));

        home.Find(".ns-step-next").Click();
        home.WaitForAssertion(() => Assert.Equal("IMG_0002.jpg", home.Find(".ns-viewer h2").TextContent));
        Assert.Single(home.FindAll(".ns-find-similar"));
    }

    private BunitNavigationManager Navigation => (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

    private string Address => Navigation.Uri[Navigation.BaseUri.Length..];

    [Fact]
    public void The_library_is_narrowed_with_no_search_and_says_how_many_and_what_when_nothing_is_left()
    {
        Library.Assets.Add(LibraryClient.Photo(9, new DateTime(2020, 1, 1)) with { CameraModel = "Other 1" });
        var home = Render<Home>();
        Assert.Empty(home.FindAll(".ns-found-count"));

        home.Find(".ns-filters-toggle").Click();
        home.WaitForAssertion(() => Assert.NotEmpty(home.FindAll(".ns-filter-camera")));
        home.Find("input[value='Other 1']").Change(true);

        home.WaitForAssertion(() => Assert.Equal("1 photo", home.Find(".ns-found-count").TextContent));
        Assert.Equal(new PhotoFilter(Cameras: ["Other 1"]), Library.LastFilter);
        Assert.Empty(Library.Searches);
        Assert.Equal("?camera=Other%201", Address);

        home.FindAll(".ns-filters input[type=date]")[0].Change("2026-01-01");
        home.WaitForAssertion(() => Assert.Equal("No photos match", home.Find(".ns-empty h2").TextContent));
        Assert.Contains("no date recorded", home.Find(".ns-empty").TextContent, StringComparison.Ordinal);
        home.Find(".ns-empty button").Click();

        home.WaitForAssertion(() => Assert.Empty(home.FindAll(".ns-empty")));
        Assert.Empty(home.FindAll(".ns-chip"));
        Assert.Equal("", Address);
    }

    [Fact]
    public void A_bookmark_opens_its_search_with_its_filters_and_back_returns_to_the_one_before()
    {
        Navigation.NavigateTo("?q=dog&camera=Other%201");
        var home = Render<Home>();
        home.WaitForAssertion(() => Assert.Equal(new SearchRequest("dog", TopK: SearchQuery.TopK, Filter: new PhotoFilter(Cameras: ["Other 1"])), Assert.Single(Library.Searches)));
        Assert.Equal("dog", home.Find("input[type=search]").GetAttribute("value"));
        Assert.Equal("Other 1", home.Find(".ns-chip span").TextContent);

        // What the browser does for Back and Forward: the address changes with nobody here asking.
        Navigation.NavigateTo("?q=cat");
        home.WaitForAssertion(() => Assert.Equal("cat", Library.Searches[^1].Text));
        Assert.Equal("cat", home.Find("input[type=search]").GetAttribute("value"));

        Navigation.NavigateTo("");
        home.WaitForAssertion(() => Assert.Single(home.FindAll(".ns-grid")));
        Assert.Equal(2, Library.Searches.Count);

        // Leaving for another screen, whose address has a query of its own, is not a search.
        Navigation.NavigateTo("about?q=dog");
        Assert.Equal(2, Library.Searches.Count);
    }

    [Fact]
    public void A_bookmark_of_photos_like_one_asks_which_it_is_and_searches_once()
    {
        Library.Details[2] = new AssetDetail(Library.Assets[1], "Pictures", "", 1);
        Navigation.NavigateTo("?like=2");
        var home = Render<Home>();

        home.WaitForAssertion(() => Assert.Contains("Like IMG_0002.jpg", home.Find(".ns-like").TextContent, StringComparison.Ordinal));
        Assert.Equal(new SearchRequest(SimilarToAssetId: 2, TopK: SearchQuery.TopK), Assert.Single(Library.Searches));
    }

    [Fact]
    public void One_stretch_of_typing_is_one_step_back_and_the_next_is_another()
    {
        var home = Render<Home>();
        void Type(string text)
        {
            home.Find("input[type=search]").Input(text);
            home.WaitForAssertion(() => Assert.Equal(text, SearchAddress.Read(Navigation.Uri).Text), TimeSpan.FromSeconds(5));
        }

        Type("dog");
        Assert.False(Assert.Single(Navigation.History).Options.ReplaceHistoryEntry);
        Type("dog on a");
        Type("dog on a beach");
        home.Find("input[type=search]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Type("cat");

        // bUnit lists the latest first, and drops an entry that another took the place of.
        Assert.Equal(
            [("?q=dog%20on%20a%20beach", true), ("?q=cat", false)],
            Navigation.History.Reverse().Select(step => (step.Uri[step.Uri.IndexOf('?', StringComparison.Ordinal)..], step.Options.ReplaceHistoryEntry)));
    }
}

public sealed class SearchAddressTests
{
    [Fact]
    public void Everything_that_can_be_searched_for_or_filtered_by_comes_back_from_its_address()
    {
        var filter = new PhotoFilter([Guid.NewGuid()], @"R&D = 100%\Üí + 🏖#1?", ["Canon EOS R5", "R&D, two"], ["raw:cr3", "jpeg"], new DateOnly(2024, 2, 29), new DateOnly(2023, 1, 1), Tags: [9, 4]);
        foreach (var query in (SearchQuery[])
            [SearchQuery.None, new("cats & dogs = 100% + #1? 🐕"), new("dog", Filter: filter), new(SimilarTo: new LikePhoto(42), Filter: filter), new(Filter: filter),
             new(Filter: new PhotoFilter([Guid.NewGuid(), Guid.NewGuid()]))])
        {
            Assert.Equal(query, SearchAddress.Read("https://host/" + SearchAddress.Of(query)));
            Assert.Equal(query, SearchAddress.Read(SearchAddress.Of(query) + "#top"));
        }

        Assert.Equal(string.Empty, SearchAddress.Of(new SearchQuery("   ")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?")]
    [InlineData("?&&=&q&q=&like=x&volume=1&from=yesterday&to=2024-13-01&other=1")]
    [InlineData("?folder=2024")]                       // no volume, so no folder
    [InlineData("#?q=dog")]
    public void What_an_address_does_not_say_properly_is_left_out(string address) =>
        Assert.Equal(SearchQuery.None, SearchAddress.Read(address));

    [Fact]
    public void Plus_is_a_space_a_photo_wins_over_words_and_words_no_box_could_send_are_dropped()
    {
        Assert.Equal("red car", SearchAddress.Read("?q=red+car").Text);
        Assert.Equal(new SearchQuery(SimilarTo: new LikePhoto(7)), SearchAddress.Read("?q=dog&like=7"));
        Assert.Equal(SearchQuery.None, SearchAddress.Read("?q=" + new string('x', 501)));

        // Nor what the engine would refuse: the same twice, too long, or a folder on two volumes.
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(new PhotoFilter(Cameras: ["a"]), SearchAddress.Read($"?camera=a&camera=a&camera={new string('x', 201)}").Filter);
        Assert.Equal(new PhotoFilter(Tags: [7]), SearchAddress.Read("?tag=7&tag=7&tag=-2&tag=0&tag=x&tag=99999999999999999999").Filter);
        Assert.Equal(new PhotoFilter([one]), SearchAddress.Read($"?volume={one}&folder={new string('x', 2001)}").Filter);
        Assert.Equal(new PhotoFilter([one, two]), SearchAddress.Read($"?volume={one}&volume={two}&folder=x").Filter);
    }
}
