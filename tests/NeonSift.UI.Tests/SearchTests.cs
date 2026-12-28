using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI.Components;
using NeonSift.UI.Pages;
using NeonSift.UI.Services;

namespace NeonSift.UI.Tests;

public sealed class SearchQueryTests
{
    [Fact]
    public void Words_or_a_photo_make_a_search_and_filters_alone_do_not()
    {
        Assert.False(SearchQuery.None.IsActive);
        Assert.False(new SearchQuery("   ").IsActive);
        Assert.False(new SearchQuery(From: new DateOnly(2024, 1, 1)).IsActive);
        Assert.True(new SearchQuery(From: new DateOnly(2024, 1, 1)).HasFilters);
        Assert.True(new SearchQuery("dog").IsActive);
        Assert.True(new SearchQuery(SimilarTo: LibraryClient.Photo(7)).IsActive);
    }

    [Fact]
    public void The_request_carries_trimmed_words_or_the_photo_and_a_backwards_date_range_is_turned_round()
    {
        var volume = Guid.NewGuid();
        var words = new SearchQuery("  dog on a beach ", VolumeId: volume, From: new DateOnly(2024, 12, 31), To: new DateOnly(2024, 1, 1)).ToRequest();
        var like = new SearchQuery("ignored", SimilarTo: LibraryClient.Photo(7), From: new DateOnly(2020, 5, 5)).ToRequest();

        Assert.Equal(
            new SearchRequest("dog on a beach", TopK: SearchQuery.TopK, VolumeId: volume, CapturedFrom: new DateOnly(2024, 1, 1), CapturedTo: new DateOnly(2024, 12, 31)),
            words);
        Assert.Equal(new SearchRequest(SimilarToAssetId: 7, TopK: SearchQuery.TopK, CapturedFrom: new DateOnly(2020, 5, 5)), like);
        Assert.Equal("“dog”", new SearchQuery(" dog ").Describe());
        Assert.Equal("photos like IMG_0007.jpg", new SearchQuery(SimilarTo: LibraryClient.Photo(7)).Describe());
    }
}

public sealed class SearchBarTests : UiTestContext
{
    private static readonly TimeSpan s_pause = TimeSpan.FromMilliseconds(40);

    private (IRenderedComponent<SearchBar> Bar, List<SearchQuery> Sent) RenderBar(SearchQuery? query = null)
    {
        var sent = new List<SearchQuery>();
        IRenderedComponent<SearchBar> bar = null!;
        bar = Render<SearchBar>(parameters => parameters
            .Add(p => p.Query, query ?? SearchQuery.None)
            .Add(p => p.Pause, s_pause)
            .Add(p => p.QueryChanged, q =>
            {
                sent.Add(q);
                bar.Render(again => again.Add(p => p.Query, q));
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
        var (bar, sent) = RenderBar(new SearchQuery("dog", From: new DateOnly(2024, 1, 1)));

        bar.Find("input[type=search]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Equal(SearchQuery.None, sent[^1]);
        Assert.Empty(bar.FindAll(".ns-filters"));
        Assert.Empty(bar.FindAll("button"));

        bar.Render(parameters => parameters.Add(p => p.Query, new SearchQuery("cat")));
        bar.Find("button").Click();
        Assert.Equal(SearchQuery.None, sent[^1]);
    }

    [Fact]
    public void Filters_appear_with_a_search_and_each_change_searches_again()
    {
        Library.Volumes.Add(new VolumeInfo(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), "Pictures", "NTFS", false, true, @"E:\", DateTimeOffset.UtcNow));
        Library.Volumes.Add(new VolumeInfo(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"), "", "exFAT", true, false, @"F:\", DateTimeOffset.UtcNow));
        var (bar, sent) = RenderBar();
        Assert.Empty(bar.FindAll(".ns-filters"));

        bar.Render(parameters => parameters.Add(p => p.Query, new SearchQuery("dog")));
        bar.WaitForAssertion(() => Assert.Equal(3, bar.FindAll(".ns-filters select option").Count));
        Assert.Equal(["every volume", "Pictures", "Unnamed volume (not connected)"], bar.FindAll(".ns-filters select option").Select(o => o.TextContent.Trim()));

        bar.FindAll(".ns-filters input[type=date]")[0].Change("2024-06-01");
        Assert.Equal(new SearchQuery("dog", From: new DateOnly(2024, 6, 1)), sent[^1]);

        bar.FindAll(".ns-filters input[type=date]")[1].Change("2024-06-30");
        bar.Find(".ns-filters select").Change("aaaaaaaa-0000-0000-0000-000000000002");
        Assert.Equal(
            new SearchQuery("dog", VolumeId: Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"), From: new DateOnly(2024, 6, 1), To: new DateOnly(2024, 6, 30)),
            sent[^1]);

        // A date field emptied, and "every volume", take the filter off.
        bar.FindAll(".ns-filters input[type=date]")[0].Change(string.Empty);
        bar.Find(".ns-filters select").Change(string.Empty);
        Assert.Equal(new SearchQuery("dog", To: new DateOnly(2024, 6, 30)), sent[^1]);
    }

    [Fact]
    public void With_one_volume_there_is_no_volume_filter_to_choose()
    {
        Library.Volumes.Add(LibraryClient.Volume(true, DateTimeOffset.UtcNow));
        var (bar, _) = RenderBar(new SearchQuery("dog"));

        bar.WaitForAssertion(() => Assert.Equal(2, bar.FindAll(".ns-filters input[type=date]").Count));
        Assert.Empty(bar.FindAll(".ns-filters select"));
    }

    [Fact]
    public void A_photo_being_compared_against_is_shown_and_words_take_its_place()
    {
        var photo = LibraryClient.Photo(7);
        var (bar, sent) = RenderBar(new SearchQuery(SimilarTo: photo, To: new DateOnly(2024, 6, 30)));

        Assert.Contains("Like IMG_0007.jpg", bar.Find(".ns-like").TextContent, StringComparison.Ordinal);
        Assert.Equal($"thumbs/{7:x32}_grid", bar.Find(".ns-like img").GetAttribute("src"));

        var box = bar.Find("input[type=search]");
        box.Input("boats");
        box.KeyDown(new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal(new SearchQuery("boats", To: new DateOnly(2024, 6, 30)), sent[^1]);     // the filter stays, the photo goes
        Assert.Empty(bar.FindAll(".ns-like"));
    }

    [Fact]
    public void The_box_follows_a_search_started_elsewhere()
    {
        var (bar, _) = RenderBar(new SearchQuery("dog"));
        Assert.Equal("dog", bar.Find("input[type=search]").GetAttribute("value"));

        bar.Render(parameters => parameters.Add(p => p.Query, new SearchQuery(SimilarTo: LibraryClient.Photo(3))));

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

        results.Render(parameters => parameters.Add(p => p.Query, new SearchQuery(SimilarTo: asked)));
        results.WaitForAssertion(() => Assert.Equal(4, results.FindAll(".ns-cell").Count));
        Assert.Empty(results.FindAll(".ns-viewer"));
        Assert.Equal(new SearchRequest(SimilarToAssetId: 3, TopK: SearchQuery.TopK), Library.Searches[^1]);
        Assert.DoesNotContain("IMG_0003.jpg", results.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_search_overtaken_by_the_next_is_cancelled_and_its_late_answer_is_not_shown()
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

        results.Render(parameters => parameters.Add(p => p.Query, new SearchQuery("purple elephant", From: new DateOnly(1999, 1, 1))));
        results.WaitForAssertion(() => Assert.Contains("Try a wider range", results.Markup, StringComparison.Ordinal));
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

        home.Find(".ns-search button").Click();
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
        home.FindAll(".ns-filters input[type=date]")[0].Change("2026-01-01");
        home.WaitForAssertion(() => Assert.Equal(2, Library.Searches.Count));

        home.FindAll(".ns-found-grid .ns-cell")[1].Click();
        home.WaitForAssertion(() => Assert.Equal("IMG_0002.jpg", home.Find(".ns-viewer h2").TextContent));
        home.Find(".ns-find-similar").Click();

        home.WaitForAssertion(() => Assert.Equal(3, home.FindAll(".ns-found-grid .ns-cell").Count));
        Assert.Equal(
            new SearchRequest(SimilarToAssetId: 2, TopK: SearchQuery.TopK, CapturedFrom: new DateOnly(2026, 1, 1)), Library.Searches[^1]);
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
}
