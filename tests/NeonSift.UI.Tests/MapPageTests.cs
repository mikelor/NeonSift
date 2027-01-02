using System.Globalization;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.UI.Components;
using NeonSift.UI.Pages;
using NeonSift.UI.Services;

namespace NeonSift.UI.Tests;

/// <summary>
/// The map in a browser and on a phone. What is tested is everything but the drawing, which is the browser's
/// (<c>map.js</c>): what it is told, and what comes of what it reports.
/// </summary>
public sealed class MapPageTests : UiTestContext
{
    private const double Width = 1000;
    private const double Height = 700;

    private readonly BunitJSModuleInterop _script;
    private readonly BunitJSModuleInterop _map;

    /// <summary>A hundred times as fast, so that a test does not wait out the five seconds between two looks.</summary>
    private sealed class FastTimers : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, Shorter(dueTime), Shorter(period));

        private static TimeSpan Shorter(TimeSpan time) => time > TimeSpan.Zero ? TimeSpan.FromMilliseconds(Math.Max(1, time.TotalMilliseconds / 100)) : time;
    }

    public MapPageTests()
    {
        Services.AddSingleton<TimeProvider>(new FastTimers());
        _script = JSInterop.SetupModule("./_content/NeonSift.UI/map.js");
        _script.Mode = JSRuntimeMode.Loose;
        _map = _script.SetupModule(invocation => invocation.Identifier == "create");
        _map.Mode = JSRuntimeMode.Loose;
        _map.Setup<double[]>("size").SetResult([Width, Height]);
        for (var i = 1; i <= 40; i++)
        {
            Library.Assets.Add(LibraryClient.Photo(i, new DateTime(2026, 6, 1, 10, 0, 0).AddMinutes(-i)) with { Latitude = 47.6, Longitude = -122.3 });
        }
    }

    private void Group(string id, double north, double east, params int[] photos)
    {
        Library.MapPhotos[id] = [.. photos.Select(photo => (long)photo)];
        Library.MapGroups.Add(new MapGroup(id, photos.Length, north, east, new MapArea(east - 0.1, north - 0.1, east + 0.1, north + 0.1), photos[0], $"{photos[0]:x32}_grid"));
    }

    private IRenderedComponent<Map> Open(string address = "map", bool atTheComputer = false)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(address);
        return Render<Map>(parameters => parameters.AddCascadingValue(new HostContext(IsOnEngineMachine: atTheComputer)));
    }

    // The browser says where the map came to rest, as it does after every "look" and every drag.
    private static Task Rests(IRenderedComponent<Map> page, double north, double east, double zoom, double width = Width, double height = Height) =>
        page.InvokeAsync(() => page.Instance.OnMoved(north, east, zoom, width, height));

    private Task RestsWhereItWasPut(IRenderedComponent<Map> page)
    {
        var at = Last("look").Arguments;
        return Rests(page, (double)at[0]!, (double)at[1]!, (double)at[2]!);
    }

    /// <summary>What is told to the browser is not a draw of the screen, which is all that bUnit waits for.</summary>
    private static async Task Soon(Action assertion)
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                assertion();
                return;
            }
            catch (Exception) when (tries < 300)
            {
                await Task.Delay(10, Xunit.TestContext.Current.CancellationToken);
            }
        }
    }

    private JSRuntimeInvocation Last(string what) => _map.Invocations[what][^1];

    private string Address => Services.GetRequiredService<NavigationManager>().ToBaseRelativePath(Services.GetRequiredService<NavigationManager>().Uri);

    private string[] Drawn() => [.. _map.Invocations["groups"].SelectMany(call => (object?[][])call.Arguments[0]!).Select(one => (string)one[0]!)];

    private Task Choose(IRenderedComponent<Map> page, string id, bool keyboard = false) => page.InvokeAsync(() => page.Instance.OnGroup(id, 0, keyboard));

    private async Task<IRenderedComponent<Map>> OpenOnTheWorld(bool atTheComputer = false)
    {
        var page = Open(atTheComputer: atTheComputer);
        await Soon(() => Assert.NotEmpty(_map.Invocations["look"]));
        await RestsWhereItWasPut(page);
        await Soon(() => Assert.NotEmpty(Library.MapViews));
        return page;
    }

    [Fact]
    public async Task It_opens_on_the_world_with_the_photos_on_it_and_says_how_many()
    {
        Library.Map = Library.Map with { IsOn = true };
        Group("a", 47.6, -122.3, 1, 2, 3);
        Group("b", -33.9, 18.5, 4);

        var page = await OpenOnTheWorld();

        await Soon(() => Assert.Superset(new HashSet<string>(["a@0", "b@0"]), Drawn().ToHashSet()));
        var marker = ((object?[][])_map.Invocations["groups"][0].Arguments[0]!).Single(one => (string)one[0]! == "a@0");
        Assert.Equal(["a@0", "a", 0, 47.6, -122.3, "3", "3 photos near 47.60° north, 122.30° west", $"thumbs/{1:x32}_grid"], marker);
        Assert.Contains("4 photos on the map. 36 more have no position.", page.Find(".ns-map-line").TextContent, StringComparison.Ordinal);
        Assert.Equal("map", Address);       // the whole world needs no place in the address
        Assert.Equal(["map/tiles/{z}/{x}/{y}", 19, false], Last("pictures").Arguments);
    }

    [Fact]
    public async Task The_credit_is_on_the_map_while_its_pictures_are()
    {
        Library.Map = Library.Map with { IsOn = true };
        var page = await OpenOnTheWorld();

        var credit = page.WaitForElement(".ns-map-credit a");
        Assert.Equal("© Example contributors", credit.TextContent);
        Assert.Equal("https://example.com/copyright", credit.GetAttribute("href"));
    }

    [Fact]
    public async Task On_a_device_it_says_where_the_map_is_turned_on_and_shows_it_once_it_is()
    {
        Group("a", 47.6, -122.3, 1, 2, 3);
        var page = await OpenOnTheWorld();

        await Soon(() => Assert.Equal(MapText.OffElsewhere, page.Find(".ns-map-word p").TextContent));
        Assert.Empty(page.FindAll(".ns-map-panel"));                                   // it cannot be asked here
        Assert.Empty(page.FindAll(".ns-map-credit"));
        Assert.DoesNotContain(MapText.TurnOnCommand, page.Markup, StringComparison.Ordinal);
        await Soon(() => Assert.Contains("a@0", Drawn()));                  // the photos are in their places all the same
        Assert.Null(Last("pictures").Arguments[0]);

        Library.Map = Library.Map with { IsOn = true };                                // at the computer
        await Soon(() =>
        {
            Assert.Equal("map/tiles/{z}/{x}/{y}", Last("pictures").Arguments[0]);
            Assert.Empty(page.FindAll(".ns-map-word"));
            Assert.NotNull(page.Find(".ns-map-credit"));
        });
    }

    [Fact]
    public async Task A_picture_that_is_refused_because_the_map_was_turned_off_is_followed_by_saying_so()
    {
        Library.Map = Library.Map with { IsOn = true };
        var page = await OpenOnTheWorld();
        page.WaitForElement(".ns-map-credit");

        Library.Map = Library.Map with { IsOn = false };
        await page.InvokeAsync(() => page.Instance.OnPictures(missing: true));         // at once, and not at the next look

        Assert.Equal(MapText.OffElsewhere, page.Find(".ns-map-word p").TextContent);
        Assert.Null(Last("pictures").Arguments[0]);
    }

    [Fact]
    public async Task At_the_computer_it_asks_first_and_turns_the_pictures_on_only_for_a_yes()
    {
        Group("a", 47.6, -122.3, 1, 2, 3);
        var page = await OpenOnTheWorld(atTheComputer: true);

        await Soon(() => Assert.Contains(MapText.WhatIsSent(Library.Map), page.Find(".ns-map-panel").TextContent, StringComparison.Ordinal));
        Assert.False(Library.Map.IsOn);

        page.FindAll(".ns-map-panel button").Single(button => button.TextContent == MapText.No).Click();
        Assert.Empty(page.FindAll(".ns-map-panel"));
        Assert.Equal(MapText.Off, page.Find(".ns-map-word p").TextContent);
        Assert.False(Library.Map.IsOn);

        page.Find(".ns-map-word button").Click();
        page.Find(".ns-map-panel .ns-button-primary").Click();
        await Soon(() => Assert.Equal("map/tiles/{z}/{x}/{y}", Last("pictures").Arguments[0]));
        Assert.True(Library.Map.IsOn);

        page.FindAll("button").Single(button => button.TextContent == MapText.TurnOffCommand).Click();
        await Soon(() => Assert.Null(Last("pictures").Arguments[0]));
        Assert.Empty(page.FindAll(".ns-map-panel"));                                   // turned off on purpose: not asked at once
    }

    [Fact]
    public async Task Missing_pictures_are_explained_while_any_are()
    {
        Library.Map = Library.Map with { IsOn = true, Problem = MapProblem.Unreachable };
        var page = await OpenOnTheWorld();
        page.WaitForElement(".ns-map-credit");
        Assert.Empty(page.FindAll(".ns-map-word"));

        await page.InvokeAsync(() => page.Instance.OnPictures(missing: true));
        Assert.Equal(MapText.Trouble(Library.Map, missing: true), page.Find(".ns-map-word p").TextContent);

        await page.InvokeAsync(() => page.Instance.OnPictures(missing: false));
        await Soon(() => Assert.Empty(page.FindAll(".ns-map-word")));
    }

    [Fact]
    public async Task Where_the_map_is_goes_into_the_address_and_an_address_leads_back_to_it()
    {
        var page = await OpenOnTheWorld();
        await Rests(page, 47.60621, -122.33207, 12);
        Assert.Equal("map?at=47.60621,-122.33207,12", Address);

        // Around the world and back is the same place.
        await Rests(page, 47.60621, -122.33207 + 360, 12);
        Assert.Equal("map?at=47.60621,-122.33207,12", Address);

        Services.GetRequiredService<NavigationManager>().NavigateTo("map?at=-33.86,151.2,9");
        await Soon(() => Assert.Equal(9.0, Last("look").Arguments[2]));
        Assert.Equal(-33.86, (double)Last("look").Arguments[0]!, 5);
        Assert.Equal(151.2, (double)Last("look").Arguments[1]!, 5);
    }

    [Fact]
    public async Task Once_another_screen_is_shown_the_map_no_longer_writes_the_address()
    {
        var page = await OpenOnTheWorld();
        Services.GetRequiredService<NavigationManager>().NavigateTo("albums");

        await Rests(page, 47.6, -122.3, 12);

        Assert.Equal("albums", Address);
    }

    [Fact]
    public async Task A_search_in_the_address_shows_its_photos_and_one_typed_keeps_the_place()
    {
        Group("a", 47.6, -122.3, 1, 2, 3);
        Library.OnSearch = (_, _) => Task.FromResult(new SearchResponse([new SearchHit(Library.Assets[1], 0.9f)], 40, 1, "test"));

        var page = Open("map?q=dog&at=47.6,-122.3,10");
        await Soon(() => Assert.NotEmpty(_map.Invocations["look"]));
        await RestsWhereItWasPut(page);

        await Soon(() => Assert.Equal([2L], Library.MapViews[^1].Photos));
        await Soon(() => Assert.Contains("1 photo found, on the map.", page.Find(".ns-map-line").TextContent, StringComparison.Ordinal));

        await page.InvokeAsync(() => page.FindComponent<SearchBar>().Instance.QueryChanged.InvokeAsync(new SearchChange(new SearchQuery("cat"))));
        Assert.Equal("map?q=cat&at=47.6,-122.3,10", Address);
        Assert.Equal("cat", Library.Searches[^1].Text);
    }

    [Fact]
    public async Task A_search_that_cannot_be_run_says_why_and_leaves_no_photos_of_the_one_before()
    {
        Group("a", 47.6, -122.3, 1, 2, 3);
        var page = await OpenOnTheWorld();
        await Soon(() => Assert.Contains("a@0", Drawn()));
        Library.OnSearch = (_, _) => Task.FromException<SearchResponse>(new NeonSiftApiException(new ApiError("search_unavailable", "The model is not here.")));

        await page.InvokeAsync(() => page.FindComponent<SearchBar>().Instance.QueryChanged.InvokeAsync(new SearchChange(new SearchQuery("dog"))));

        Assert.Contains("The model is not here.", page.Find(".ns-map-panel").TextContent, StringComparison.Ordinal);
        Assert.Contains("a@0", (string[])Last("groups").Arguments[1]!);
    }

    [Fact]
    public async Task Photos_without_a_position_are_said_to_be_on_no_map()
    {
        var page = await OpenOnTheWorld();

        await Soon(() => Assert.Contains("None of these photos is on the map", page.Find(".ns-map-panel").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_photo_is_opened_and_closing_it_goes_back_to_it_on_the_map()
    {
        Group("b", -33.9, 18.5, 4);
        var page = await OpenOnTheWorld();
        await Soon(() => Assert.Contains("b@0", Drawn()));

        await Choose(page, "b");
        var viewer = page.FindComponent<PhotoViewer>();
        await Soon(() => Assert.Contains("IMG_0004.jpg", viewer.Markup, StringComparison.Ordinal));
        Assert.Equal(1, viewer.Instance.Total);

        await page.InvokeAsync(() => viewer.Instance.OnBack());         // the phone's own Back

        await Soon(() => Assert.Empty(page.FindComponents<PhotoViewer>()));
        Assert.Equal("b@0", Last("focusGroup").Arguments[0]);
        Assert.Equal("map", Address);
    }

    [Fact]
    public async Task A_small_group_is_a_web_whose_photos_open_in_it()
    {
        Group("a", 10, 10, 1, 2, 3);
        var page = await OpenOnTheWorld();
        await Soon(() => Assert.Contains("a@0", Drawn()));

        await Choose(page, "a", keyboard: true);

        var web = Last("openWeb").Arguments;
        var photos = (object?[][])web[3]!;
        Assert.Equal(3, photos.Length);
        Assert.Equal($"thumbs/{2:x32}_grid", photos[1][3]);
        Assert.True((bool)web[4]!);                     // opened from the keyboard, which goes on in it
        Assert.Empty(page.FindComponents<MapStrip>());

        await page.InvokeAsync(() => page.Instance.OnWebPhoto(1));
        var viewer = page.FindComponent<PhotoViewer>();
        Assert.Equal((1, 3), (viewer.Instance.Index, viewer.Instance.Total));
        await page.InvokeAsync(() => viewer.Instance.IndexChanged.InvokeAsync(2));
        await page.InvokeAsync(() => viewer.Instance.OnClose.InvokeAsync());
        Assert.Equal(2, Last("focusWeb").Arguments[0]);

        var closed = _map.Invocations["closeWeb"].Count;
        await page.InvokeAsync(() => page.Instance.OnEscape());
        Assert.Equal(closed + 1, _map.Invocations["closeWeb"].Count);
        Assert.Equal("a@0", Last("focusGroup").Arguments[0]);
    }

    [Fact]
    public async Task A_web_closes_when_the_map_zooms()
    {
        Group("a", 10, 10, 1, 2, 3);
        var page = await OpenOnTheWorld();
        await Soon(() => Assert.Contains("a@0", Drawn()));
        await Choose(page, "a");
        var closed = _map.Invocations["closeWeb"].Count;

        await Rests(page, 10, 10, 6);

        Assert.Equal(closed + 1, _map.Invocations["closeWeb"].Count);
    }

    [Theory]
    [InlineData(3, 360, 560, 3, "")]        // a phone: a small one fits
    [InlineData(9, 360, 560, 9, "")]
    [InlineData(37, 360, 560, 19, "+18")]
    [InlineData(37, 700, 200, 7, "+30")]    // a phone on its side
    [InlineData(22, 1000, 700, 22, "")]
    [InlineData(23, 1000, 700, 21, "+2")]
    [InlineData(37, 1000, 700, 21, "+16")]
    [InlineData(3, 700, 80, 0, "")]         // no room for any: the strip
    public async Task A_group_is_a_web_of_as_many_as_fit_with_a_stack_for_the_others(int count, double width, double height, int photos, string more)
    {
        Group("a", 10, 10, [.. Enumerable.Range(1, count)]);
        var page = await OpenOnTheWorld();
        await Rests(page, 10, 10, 5, width, height);
        await Soon(() => Assert.Contains("a@0", Drawn()));

        await Choose(page, "a");

        Assert.Equal(photos > 0 ? 1 : 0, _map.Invocations["openWeb"].Count);
        Assert.Equal(photos > 0 ? 0 : 1, page.FindComponents<MapStrip>().Count);
        if (photos > 0)
        {
            var places = (object?[][])Last("openWeb").Arguments[3]!;
            Assert.Equal(more == "" ? photos : photos + 1, places.Length);
            Assert.All(places[..photos], place => Assert.Equal("", place[5]));
            Assert.Equal(more, places[^1][5]);
        }
    }

    [Fact]
    public async Task The_stack_of_a_web_opens_all_of_the_group_in_the_strip()
    {
        Group("a", 10, 10, [.. Enumerable.Range(1, 37)]);
        var page = await OpenOnTheWorld();
        await Soon(() => Assert.Contains("a@0", Drawn()));
        await Choose(page, "a", keyboard: true);
        var stack = ((object?[][])Last("openWeb").Arguments[3]!)[^1];
        Assert.Equal("16 more photos. Open all 37 photos.", stack[2]);
        Assert.Equal($"thumbs/{22:x32}_grid", stack[3]);

        await page.InvokeAsync(() => page.Instance.OnWebPhoto(21));         // it stands for no one photo
        Assert.Empty(page.FindComponents<PhotoViewer>());

        await page.InvokeAsync(() => page.Instance.OnWebPhoto(20));         // one that has a place: from there all are looked through
        var viewer = page.FindComponent<PhotoViewer>();
        Assert.Equal((20, 37), (viewer.Instance.Index, viewer.Instance.Total));
        await page.InvokeAsync(() => viewer.Instance.OnClose.InvokeAsync());

        var closed = _map.Invocations["closeWeb"].Count;
        await page.InvokeAsync(() => page.Instance.OnWebMore());
        Assert.Equal(closed + 1, _map.Invocations["closeWeb"].Count);
        Assert.Contains("37 photos here", page.FindComponent<MapStrip>().Markup, StringComparison.Ordinal);
        JSInterop.VerifyFocusAsyncInvoke();         // it goes on in the strip, also after a click

        await page.InvokeAsync(() => page.Instance.OnEscape());
        Assert.Empty(page.FindComponents<MapStrip>());
        Assert.Equal("a@0", Last("focusGroup").Arguments[0]);
    }

    [Fact]
    public async Task A_web_is_laid_out_anew_with_fewer_when_the_map_gets_smaller()
    {
        Group("a", 10, 10, [.. Enumerable.Range(1, 37)]);
        var page = await OpenOnTheWorld();
        await Rests(page, 10, 10, 5);
        await Soon(() => Assert.Contains("a@0", Drawn()));
        await Choose(page, "a");

        await Rests(page, 10, 10, 5, 360, 560);

        Assert.Equal(2, _map.Invocations["openWeb"].Count);
        var places = (object?[][])Last("openWeb").Arguments[3]!;
        Assert.Equal((20, "+18"), (places.Length, places[^1][5]));
    }

    [Theory]
    [InlineData(5, 6, 6, "")]           // the photos of before, and one more
    [InlineData(37, 38, 22, "+17")]     // as many places as before
    [InlineData(22, 23, 22, "+2")]      // a stack now
    [InlineData(3, 2, 2, "")]           // fewer
    public async Task An_open_web_shows_the_photos_of_now_when_its_group_got_others(int before, int after, int places, string more)
    {
        Group("a", 10, 10, [.. Enumerable.Range(2, before)]);
        var page = await OpenOnTheWorld();
        await Rests(page, 10, 10, 5);
        await Soon(() => Assert.Contains("a@0", Drawn()));
        await Choose(page, "a");

        Library.MapPhotos["a"] = [.. Enumerable.Range(1, after).Select(photo => (long)photo)];      // the newest is the first
        Library.Statuses.Writer.TryWrite(new Idle(40, 40, 40));

        await Soon(() =>
        {
            var shown = (object?[][])Last("openWeb").Arguments[3]!;
            Assert.Equal((places, more), (shown.Length, shown[^1][5]));
            Assert.Equal(Enumerable.Range(1, places).Select(photo => $"thumbs/{photo:x32}_grid"), shown.Select(place => (string?)place[3]));
        });
    }

    [Fact]
    public async Task While_the_map_asks_its_question_a_group_opens_in_the_strip()
    {
        Group("a", 10, 10, 1, 2, 3);
        var page = await OpenOnTheWorld(atTheComputer: true);
        page.WaitForElement("#ns-map-question");
        await Soon(() => Assert.Contains("a@0", Drawn()));

        await Choose(page, "a");

        Assert.Empty(_map.Invocations["openWeb"]);
        Assert.Contains("3 photos here", page.FindComponent<MapStrip>().Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_that_a_lower_map_cuts_off_is_brought_back_and_one_dragged_partly_out_of_view_is_not()
    {
        Group("a", 10, 10, 1, 2, 3);
        var page = await OpenOnTheWorld();
        await Rests(page, 10, 10, 5);
        await Soon(() => Assert.Contains("a@0", Drawn()));
        await Choose(page, "a");
        var looks = _map.Invocations["look"].Count;
        const double down = 300.0 / (256 * 32) * 360;       // about 300 on the screen

        await Rests(page, 10 - down, 10, 5);
        Assert.Equal(looks, _map.Invocations["look"].Count);

        await Rests(page, 10 - down, 10, 5, height: 690);
        Assert.Equal(looks + 1, _map.Invocations["look"].Count);
        Assert.Equal(2, _map.Invocations["openWeb"].Count);
    }

    [Fact]
    public async Task When_the_strip_takes_the_room_the_group_it_is_of_is_brought_back_into_view()
    {
        Group("a", 30, 10, [.. Enumerable.Range(1, 30)]);
        var page = await OpenOnTheWorld();
        await Rests(page, 10, 10, 4);
        await Soon(() => Assert.Contains("a@0", Drawn()));
        await Choose(page, "a");
        await page.InvokeAsync(() => page.Instance.OnWebMore());
        var looks = _map.Invocations["look"].Count;

        await Rests(page, 10, 10, 4, height: 250);

        Assert.Equal(looks + 1, _map.Invocations["look"].Count);
        Assert.True((double)Last("look").Arguments[0]! > 10);
    }

    [Fact]
    public async Task In_the_strip_the_first_choice_points_out_the_place_and_the_second_opens_the_photo()
    {
        Group("a", 47.6, -122.3, [.. Enumerable.Range(1, 30)]);
        var page = await OpenOnTheWorld();
        await Soon(() => Assert.Contains("a@0", Drawn()));
        await Choose(page, "a");
        await page.InvokeAsync(() => page.Instance.OnWebMore());

        var strip = page.FindComponent<MapStrip>();
        Assert.Contains("30 photos here", strip.Markup, StringComparison.Ordinal);
        strip.Find("[data-index='2']").Click();
        Assert.Empty(page.FindComponents<PhotoViewer>());
        Assert.Equal(47.6, (double)Last("ring").Arguments[0]!, 5);
        Assert.Equal(-122.3, (double)Last("ring").Arguments[1]!, 5);
        Assert.Equal("true", strip.Find("[data-index='2']").GetAttribute("aria-pressed"));

        strip.Find("[data-index='2']").Click();
        var viewer = page.FindComponent<PhotoViewer>();
        Assert.Equal((2, 30), (viewer.Instance.Index, viewer.Instance.Total));

        await page.InvokeAsync(() => viewer.Instance.IndexChanged.InvokeAsync(3));
        await page.InvokeAsync(() => viewer.Instance.OnClose.InvokeAsync());
        await Soon(() => Assert.Equal("true", page.Find("[data-index='3']").GetAttribute("aria-pressed")));
    }

    [Fact]
    public async Task Photos_of_a_search_open_as_those_found()
    {
        Group("a", 47.6, -122.3, 1, 2, 3);
        Library.OnSearch = (_, _) => Task.FromResult(new SearchResponse([new SearchHit(Library.Assets[2], 0.9f), new SearchHit(Library.Assets[0], 0.8f)], 40, 1, "test"));
        var page = Open("map?q=dog");
        await Soon(() => Assert.NotEmpty(_map.Invocations["look"]));
        await RestsWhereItWasPut(page);
        await Soon(() => Assert.Contains("a@0", Drawn()));

        await Choose(page, "a");
        await page.InvokeAsync(() => page.Instance.OnWebPhoto(0));

        Assert.Equal([3L, 1L], page.FindComponent<PhotoViewer>().Instance.Items!.Select(photo => photo.AssetId));
    }

    [Fact]
    public async Task A_group_whose_photos_are_gone_is_said_to_be()
    {
        Group("a", 47.6, -122.3, 1, 2, 3);
        var page = await OpenOnTheWorld();
        await Soon(() => Assert.Contains("a@0", Drawn()));
        Library.MapPhotos["a"] = [];

        await Choose(page, "a");

        Assert.Equal(MapText.GroupGone, page.Find(".ns-map-word p").TextContent);
    }

    [Fact]
    public async Task Moving_the_map_sends_only_what_is_new_on_it()
    {
        Group("a", 47.6, -122.3, 1, 2, 3);
        Group("b", -33.9, 18.5, 4);
        var page = await OpenOnTheWorld();
        await Soon(() => Assert.Contains("b@0", Drawn()));
        var sent = _map.Invocations["groups"].Count;

        await Rests(page, 21, 1, (double)Last("look").Arguments[2]!);

        Assert.Equal(sent, _map.Invocations["groups"].Count);
    }

    [Fact]
    public async Task A_group_that_closes_while_the_map_goes_to_it_is_not_drawn()
    {
        Group("a", 20, 0, 1, 2, 3);
        var page = await OpenOnTheWorld();
        const double east = 510.0 / (256 * 32) * 360;                                   // its middle is just out of view, and some of its marker is not
        await Rests(page, 20, east, 5);
        await Soon(() => Assert.Contains("a@0", Drawn()));
        var look = _map.SetupVoid(invocation => invocation.Identifier == "look");
        var choosing = Choose(page, "a");
        Assert.Single(look.Invocations);

        await Rests(page, 20, east, 5);                                                 // as from a window that changed on the way
        look.SetVoidResult();
        await choosing;

        Assert.Empty(_map.Invocations["openWeb"]);
        await Task.Delay(MapChoice.Twice + TimeSpan.FromMilliseconds(50), Xunit.TestContext.Current.CancellationToken);     // sooner is a double click
        await Choose(page, "a");                                                        // and it can be chosen again
        Assert.Single(_map.Invocations["openWeb"]);
    }

    [Fact]
    public async Task Until_the_search_in_the_address_has_answered_no_other_photos_are_on_the_map()
    {
        Group("a", 47.6, -122.3, 1, 2, 3);
        var answer = new TaskCompletionSource<SearchResponse>();
        Library.OnSearch = (_, _) => answer.Task;
        var page = Open("map?q=dog&at=47.6,-122.3,10");
        await Soon(() => Assert.NotEmpty(_map.Invocations["look"]));
        await RestsWhereItWasPut(page);
        Assert.Empty(Library.MapViews);

        answer.SetResult(new SearchResponse([new SearchHit(Library.Assets[1], 0.9f)], 40, 1, "test"));

        await Soon(() => Assert.Contains("a@0", Drawn()));
        Assert.All(Library.MapViews, view => Assert.Equal([2L], view.Photos));
    }

    [Fact]
    public async Task That_the_map_cannot_be_asked_about_is_said_while_the_photos_are_there_and_until_it_can()
    {
        Group("a", 47.6, -122.3, 1, 2, 3);
        Library.OnGetMap = () => Task.FromException<MapSetup>(new HttpRequestException("500", null, System.Net.HttpStatusCode.InternalServerError));
        var page = await OpenOnTheWorld(atTheComputer: true);

        await Soon(() => Assert.Equal(MapText.SetupUnknown, page.Find(".ns-map-word p").TextContent));
        await Soon(() => Assert.Contains("a@0", Drawn()));

        Library.OnGetMap = null;
        page.WaitForElement("#ns-map-question");
        Assert.Empty(page.FindAll(".ns-map-word"));
    }

    [Fact]
    public async Task An_answer_from_before_the_yes_does_not_take_it_back()
    {
        var page = await OpenOnTheWorld(atTheComputer: true);
        page.WaitForElement(".ns-map-panel");
        var before = new TaskCompletionSource<MapSetup>();
        var asked = new TaskCompletionSource();
        Library.OnGetMap = () =>
        {
            asked.TrySetResult();
            return before.Task;
        };
        await asked.Task.WaitAsync(Xunit.TestContext.Current.CancellationToken);
        var off = Library.Map;

        page.Find(".ns-map-panel .ns-button-primary").Click();
        page.WaitForElement(".ns-map-credit");
        Library.OnGetMap = null;
        await page.InvokeAsync(() => before.SetResult(off));

        Assert.NotNull(page.Find(".ns-map-credit"));
        Assert.Equal("map/tiles/{z}/{x}/{y}", Last("pictures").Arguments[0]);
    }

    [Fact]
    public async Task The_keyboard_goes_to_what_takes_the_place_of_the_button_that_was_pressed()
    {
        var page = await OpenOnTheWorld(atTheComputer: true);
        page.WaitForElement(".ns-map-panel");
        JSInterop.VerifyNotInvoke("Blazor._internal.domWrapper.focus");                  // nothing was pressed

        page.FindAll(".ns-map-panel button").Single(button => button.TextContent == MapText.No).Click();
        await Soon(() => Focused(1, page.Find(".ns-map-word button")));

        page.Find(".ns-map-word button").Click();
        await Soon(() => Focused(2, page.Find(".ns-map-panel")));                                         // the question, and not its yes

        page.Find(".ns-map-panel .ns-button-primary").Click();
        var map = (ElementReference)_script.Invocations["create"][0].Arguments[0]!;     // drawn again since, bUnit no longer knows it by its element
        await Soon(() => Assert.Equal(map.Id, ((ElementReference)JSInterop.VerifyFocusAsyncInvoke(3)[^1].Arguments[0]!).Id));

        page.FindAll("button").Single(button => button.TextContent == MapText.TurnOffCommand).Click();
        await Soon(() => Focused(4, page.Find(".ns-map-word button")));

        void Focused(int times, AngleSharp.Dom.IElement on) =>
            ((ElementReference)JSInterop.VerifyFocusAsyncInvoke(times)[^1].Arguments[0]!).ShouldBeElementReferenceTo(on);
    }

    [Fact]
    public async Task A_picture_the_page_has_left_is_given_up_where_the_browser_cannot_do_it_and_all_are_with_the_screen()
    {
        var tiles = new MapTileRequests();
        Services.AddSingleton(tiles);
        Library.Map = Library.Map with { IsOn = true };
        var page = await OpenOnTheWorld();
        await Soon(() => Assert.Equal(["map/tiles/{z}/{x}/{y}", 19, true], Last("pictures").Arguments));
        var one = tiles.RunAsync(1, Forever);
        var two = tiles.RunAsync(2, Forever);

        await page.InvokeAsync(() => page.Instance.OnPicturesLeft([1]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one);
        Assert.False(two.IsCompleted);

        await DisposeComponentsAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => two);

        static async Task<int> Forever(CancellationToken leaving)
        {
            await Task.Delay(Timeout.Infinite, leaving);
            return 0;
        }
    }

    [Fact]
    public async Task Leaving_the_screen_lets_go_of_the_map()
    {
        await OpenOnTheWorld();

        await DisposeComponentsAsync();

        Assert.Single(_map.Invocations["dispose"]);
    }
}

public sealed class MapStripTests : UiTestContext
{
    private readonly List<int> _chosen = [];

    private async Task<IRenderedComponent<MapStrip>> Strip(int count)
    {
        for (var i = 1; i <= count; i++)
        {
            Library.Assets.Add(LibraryClient.Photo(i));
        }

        var photos = await PhotoPages.OpenAsync(Library, PhotoFilter.None, TimeProvider.System, Xunit.TestContext.Current.CancellationToken);
        return Render<MapStrip>(parameters => parameters.Add(p => p.Photos, photos).Add(p => p.OnChoose, _chosen.Add));
    }

    [Fact]
    public async Task Only_the_photos_near_those_in_view_are_made_however_many_there_are()
    {
        var strip = await Strip(5000);
        Assert.InRange(strip.FindAll(".ns-strip-cell").Count, 1, 30);

        await strip.InvokeAsync(() => strip.Instance.OnSeen(4000, 4010));

        var made = strip.FindAll(".ns-strip-photo").Select(photo => int.Parse(photo.GetAttribute("data-index")!, CultureInfo.InvariantCulture)).ToList();
        Assert.Contains(4005, made);
        Assert.DoesNotContain(0, made);
        Assert.InRange(made.Count, 10, 30);
        strip.WaitForAssertion(() => Assert.Equal("IMG_4006.jpg", strip.Find("[data-index='4005']").GetAttribute("title")));
        Assert.Equal("4006", strip.Find("[data-index='4005']").ParentElement!.GetAttribute("aria-posinset"));
    }

    [Fact]
    public async Task After_scrolling_the_arrows_go_on_from_the_photo_tab_comes_to()
    {
        var strip = await Strip(5000);
        await strip.InvokeAsync(() => strip.Instance.OnSeen(4000, 4010));
        Assert.Equal("4000", Assert.Single(strip.FindAll(".ns-strip-photo[tabindex='0']")).GetAttribute("data-index"));

        // Waited for: a page of photos that comes meanwhile has the key come after it.
        await strip.Find("section").KeyDownAsync("ArrowRight");
        Assert.Equal("4001", Assert.Single(strip.FindAll(".ns-strip-photo[tabindex='0']")).GetAttribute("data-index"));

        await strip.Find("[data-index='4005']").FocusAsync(new Microsoft.AspNetCore.Components.Web.FocusEventArgs());
        await strip.Find("section").KeyDownAsync("ArrowLeft");
        Assert.Equal("4004", Assert.Single(strip.FindAll(".ns-strip-photo[tabindex='0']")).GetAttribute("data-index"));
    }

    [Fact]
    public async Task One_photo_is_a_stop_for_tab_and_the_arrows_go_on_from_it()
    {
        var strip = await Strip(200);
        Assert.Equal("0", Assert.Single(strip.FindAll(".ns-strip-photo[tabindex='0']")).GetAttribute("data-index"));

        await strip.Find("section").KeyDownAsync("ArrowRight");
        Assert.Equal("1", Assert.Single(strip.FindAll(".ns-strip-photo[tabindex='0']")).GetAttribute("data-index"));

        await strip.Find("section").KeyDownAsync("End");
        Assert.Equal("199", Assert.Single(strip.FindAll(".ns-strip-photo[tabindex='0']")).GetAttribute("data-index"));
    }
}

public sealed class MapAddressTests
{
    [Theory]
    [InlineData("map?at=47.60621,-122.33207,12", 47.60621, -122.33207, 12)]
    [InlineData("map?q=dog&at=-33.5%2C151%2C3#x", -33.5, 151.0, 3)]
    public void A_place_is_read_back(string address, double north, double east, int zoom) =>
        Assert.Equal((north, east, zoom), MapAddress.Place(address));

    [Theory]
    [InlineData("map")]
    [InlineData("map?q=at=1,2,3")]
    [InlineData("map?at=1,2")]
    [InlineData("map?at=91,0,3")]
    [InlineData("map?at=0,181,3")]
    [InlineData("map?at=0,0,99")]
    [InlineData("map?at=0,0,-1")]
    [InlineData("map?at=NaN,0,1")]
    [InlineData("map?at=a,b,c")]
    public void What_is_not_a_place_on_the_map_is_the_whole_world(string address) => Assert.Null(MapAddress.Place(address));

    [Fact]
    public void A_search_and_a_place_are_both_in_it_and_the_search_is_read_as_on_the_photos_screen()
    {
        var query = new SearchQuery("red car", Filter: new PhotoFilter(Cameras: ["X100V"]));
        var address = MapAddress.Of(query, "1,2,3");

        Assert.Equal("map?q=red%20car&camera=X100V&at=1,2,3", address);
        Assert.Equal(SearchAddress.Of(query), SearchAddress.Of(SearchAddress.Read(address)));
        Assert.Equal("map?at=1,2,3", MapAddress.Of(SearchQuery.None, "1,2,3"));
        Assert.Equal("map", MapAddress.Of(SearchQuery.None, null));
    }

    [Theory]
    [InlineData("map", true)]
    [InlineData("map?q=a", true)]
    [InlineData("map#x", true)]
    [InlineData("maps", false)]
    [InlineData("map/tiles/1/1/1", false)]
    [InlineData("", false)]
    public void Which_addresses_are_of_the_map(string relative, bool expected) => Assert.Equal(expected, MapAddress.IsMap(relative));
}

/// <summary>The status bar, when another part of the screen started the watch and the engine answered before the bar listened.</summary>
public sealed class StatusBeforeTheBarListensTests : UiTestContext
{
    private sealed class Starter : ComponentBase
    {
        [Inject]
        public LibraryWatcher Watcher { get; set; } = default!;

        protected override void OnAfterRender(bool firstRender)
        {
            Watcher.Start();
            Assert.True(SpinWait.SpinUntil(() => Watcher.Status is not null, TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public void An_idle_engine_that_says_so_once_is_heard_all_the_same()
    {
        Library.Statuses.Writer.TryWrite(new Idle(2000, 1990, 0));

        var screen = Render(builder =>
        {
            builder.OpenComponent<Starter>(0);
            builder.CloseComponent();
            builder.OpenComponent<IngestionStatusBar>(1);
            builder.CloseComponent();
        });

        screen.WaitForAssertion(() => Assert.Contains("2,000 photos", screen.Markup, StringComparison.Ordinal));
    }
}
