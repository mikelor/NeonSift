using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class PhotoPagesTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;
    private readonly CancellationTokenSource _closing = new();

    public PhotoPagesTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _before;
        _closing.Dispose();
    }

    /// <summary>Photos newest first: <paramref name="perMonth"/> in each month going back from December 2026.</summary>
    private static LibraryClient Library(int count, int perMonth = 150)
    {
        var client = new LibraryClient();
        for (var i = 0; i < count; i++)
        {
            client.Assets.Add(LibraryClient.Photo(i + 1, new DateTime(2026, 12, 15).AddMonths(-(i / perMonth))));
        }

        return client;
    }

    private Task<PhotoPages> OpenAsync(LibraryClient client, List<string>? reported = null) =>
        PhotoPages.OpenAsync(
            client, PhotoFilter.None, TimeProvider.System, _closing.Token,
            (what, _) => { lock (reported ?? []) { reported?.Add(what); } },
            _ => TimeSpan.FromMilliseconds(20),
            TestContext.Current.CancellationToken);

    /// <summary>As in the apps, where the list is used from one thread: two pages on their way at once do not come in at the same time.</summary>
    private static Task OneAtATime(Func<Task> test) =>
        Task.Factory.StartNew(test, TestContext.Current.CancellationToken, TaskCreationOptions.None, new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler).Unwrap();

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    [Fact]
    public Task Only_the_pages_looked_at_are_fetched_and_each_once() => OneAtATime(async () =>
    {
        var client = Library(1000);
        var pages = await OpenAsync(client);
        Assert.Equal(1000, pages.Count);
        Assert.Equal(1, pages.At(0).Asset!.AssetId);
        Assert.Null(pages.At(450).Asset);                       // not looked at yet
        Assert.Equal([(0, 100)], client.Pages);

        await Task.WhenAll(pages.NeedAsync(450), pages.NeedAsync(499), pages.NeedAsync(5));
        Assert.Equal(451, pages.At(450).Asset!.AssetId);
        Assert.Equal(500, pages.At(499).Asset!.AssetId);
        Assert.Equal([(0, 100), (399, 101)], client.Pages);     // one photo earlier, for the month
        Assert.Same(pages.At(450), pages.At(450));
    });

    [Fact]
    public Task The_first_photo_of_each_month_is_labeled_across_pages_too() => OneAtATime(async () =>
    {
        var client = Library(400, perMonth: 150);
        client.Assets.Add(LibraryClient.Photo(401));            // no date
        var pages = await OpenAsync(client);
        await Task.WhenAll(pages.NeedAsync(150), pages.NeedAsync(300), pages.NeedAsync(400));

        Assert.Equal("December 2026", pages.At(0).Month);
        Assert.Null(pages.At(1).Month);
        Assert.Null(pages.At(100).Month);                       // a page begins inside a month
        Assert.Equal("November 2026", pages.At(150).Month);
        Assert.Equal("October 2026", pages.At(300).Month);      // a month begins with a page
        Assert.Equal("No date", pages.At(400).Month);
    });

    [Fact]
    public async Task Opening_fails_for_the_caller_to_show()
    {
        var client = Library(10);
        client.AssetsFailure = new HttpRequestException("connection refused");
        await Assert.ThrowsAsync<HttpRequestException>(() => OpenAsync(client));
    }

    [Fact]
    public async Task A_page_that_fails_is_tried_again_while_a_place_on_it_is_on_screen()
    {
        var client = Library(1000);
        var reported = new List<string>();
        var pages = await OpenAsync(client, reported);
        var arrived = 0;
        pages.At(250).Changed += () => Interlocked.Increment(ref arrived);

        client.AssetsFailure = new HttpRequestException("the engine is being started again");
        var need = pages.NeedAsync(250);
        await UntilAsync(() => client.Pages.Count >= 4);        // the first page, and three tries
        Assert.False(need.IsCompleted);
        Assert.Null(pages.At(250).Asset);

        client.AssetsFailure = null;
        await need;
        Assert.Equal(251, pages.At(250).Asset!.AssetId);
        Assert.Equal(1, Volatile.Read(ref arrived));
        lock (reported)
        {
            Assert.Contains("Page 2 of the photos could not be fetched (try 1)", reported);
        }
    }

    [Fact]
    public async Task A_page_nobody_looks_at_any_more_is_given_up_and_asked_for_again_when_somebody_does()
    {
        var client = Library(1000);
        var pages = await OpenAsync(client);
        client.AssetsFailure = new IOException("cut off");

        await pages.NeedAsync(700);                             // scrolled past: one try, one wait, no more
        Assert.Null(pages.At(700).Asset);
        var tries = client.Pages.Count;
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(tries, client.Pages.Count);

        client.AssetsFailure = null;
        await pages.NeedAsync(700);
        Assert.Equal(701, pages.At(700).Asset!.AssetId);
    }

    [Fact]
    public async Task Nothing_is_tried_again_once_the_window_is_closing()
    {
        var client = Library(1000);
        var pages = await OpenAsync(client);
        pages.At(250).Changed += () => { };
        client.AssetsFailure = new HttpRequestException("gone");
        var need = pages.NeedAsync(250);
        await UntilAsync(() => client.Pages.Count >= 2);

        _closing.Cancel();
        await need;
        var tries = client.Pages.Count;
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(tries, client.Pages.Count);
    }

    [Fact]
    public Task A_refresh_asks_again_for_what_is_on_screen_and_says_when_the_count_changed() => OneAtATime(async () =>
    {
        var client = Library(300);
        var pages = await OpenAsync(client);
        await pages.NeedAsync(250);
        var (changed, counts) = (0, 0);
        pages.At(250).Changed += () => changed++;
        pages.CountChanged += () => counts++;
        client.Pages.Clear();

        // Nothing changed: asked again, and nothing is said.
        await pages.RefreshAsync();
        Assert.Equal([(0, 100), (199, 101)], client.Pages.Order());
        Assert.Equal((0, 0), (changed, counts));

        // Two photos arrive at the front: every place holds another photo now.
        client.Assets.Insert(0, LibraryClient.Photo(9001, new DateTime(2027, 1, 2)));
        client.Assets.Insert(0, LibraryClient.Photo(9002, new DateTime(2027, 1, 3)));
        await pages.RefreshAsync();
        Assert.Equal(302, pages.Count);
        Assert.Equal(1, counts);
        Assert.Equal(1, changed);
        Assert.Equal(249, pages.At(250).Asset!.AssetId);
        Assert.Equal(9002, pages.At(0).Asset!.AssetId);
        Assert.Equal("January 2027", pages.At(0).Month);

        // A page that was not on screen is asked for again when it is.
        client.Pages.Clear();
        await pages.NeedAsync(150);
        Assert.Equal([(99, 101)], client.Pages);
        Assert.Equal(149, pages.At(150).Asset!.AssetId);
    });

    [Fact]
    public Task A_place_nobody_looks_at_does_not_keep_a_photo_from_before_a_refresh() => OneAtATime(async () =>
    {
        var client = Library(300);
        var pages = await OpenAsync(client);
        await pages.NeedAsync(150);
        Assert.Equal(151, pages.At(150).Asset!.AssetId);       // seen, then scrolled away from

        // A photo arrives at the front: place 150 holds the photo that was at 149.
        client.Assets.Insert(0, LibraryClient.Photo(9001, new DateTime(2027, 1, 2)));
        await pages.RefreshAsync();
        Assert.Null(pages.At(150).Asset);                       // emptied, so that whoever comes back asks
        Assert.Null(pages.At(150).Month);

        client.Pages.Clear();
        await pages.NeedAsync(150);
        Assert.Equal([(99, 101)], client.Pages);
        Assert.Equal(150, pages.At(150).Asset!.AssetId);
    });

    [Fact]
    public async Task The_photos_from_one_photo_to_another_come_from_what_is_fetched_or_else_from_the_engine_in_one_piece()
    {
        var client = Library(350);
        var pages = await OpenAsync(client);

        // Within the first page: nothing is asked.
        Assert.Equal([3L, 4L, 5L], (await pages.BetweenAsync(3, 5, TestContext.Current.CancellationToken)).Ids);
        Assert.Equal([3L, 4L, 5L], (await pages.BetweenAsync(5, 3, TestContext.Current.CancellationToken)).Ids);      // either way round
        Assert.Equal([4L], (await pages.BetweenAsync(4, 4, TestContext.Current.CancellationToken)).Ids);
        Assert.Empty(client.Stretches);

        // To a photo on a page nobody looked at: the identifiers alone, in one request, and no page of photos.
        client.Pages.Clear();
        var far = await pages.BetweenAsync(91, 311, TestContext.Current.CancellationToken);
        Assert.Equal(Enumerable.Range(91, 221).Select(id => (long)id), far.Ids);
        Assert.Empty(far.NotListed);
        Assert.Single(client.Stretches);
        Assert.Empty(client.Pages);

        // A photo the list does not hold: said, and nothing is made up for it.
        var gone = await pages.BetweenAsync(3, 9999, TestContext.Current.CancellationToken);
        Assert.Empty(gone.Ids);
        Assert.Equal([9999L], gone.NotListed);
    }

    [Fact]
    public async Task A_stretch_longer_than_one_answer_is_asked_for_in_as_many_as_it_takes()
    {
        var client = Library(AssetIdPage.MaxIds + 30, perMonth: 100_000);
        var pages = await OpenAsync(client);

        var all = (await pages.BetweenAsync(1, AssetIdPage.MaxIds + 30, TestContext.Current.CancellationToken)).Ids;

        Assert.Equal(AssetIdPage.MaxIds + 30, all.Count);
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Equal([0, AssetIdPage.MaxIds], client.Stretches.Select(asked => asked.Skip));
    }

    [Fact]
    public async Task A_long_stretch_whose_list_changed_between_its_answers_is_read_again_from_the_start()
    {
        // The second answer reads a list with one more photo at the front: counted from the
        // start it would repeat the last photo of the first answer and never reach the end.
        var client = Library(AssetIdPage.MaxIds + 30, perMonth: 100_000);
        var pages = await OpenAsync(client);
        var asked = 0;
        client.BeforeIds = () =>
        {
            if (++asked == 2)
            {
                client.Assets.Insert(0, LibraryClient.Photo(900_000, new DateTime(2026, 12, 15)));
            }

            return Task.CompletedTask;
        };

        var all = (await pages.BetweenAsync(1, AssetIdPage.MaxIds + 30, TestContext.Current.CancellationToken)).Ids;

        Assert.Equal(Enumerable.Range(1, AssetIdPage.MaxIds + 30).Select(id => (long)id), all);     // whole, each once, to the photo asked for
        Assert.Equal([0, AssetIdPage.MaxIds, 0, AssetIdPage.MaxIds], client.Stretches.Select(stretch => stretch.Skip));
    }

    [Fact]
    public async Task A_long_stretch_is_given_up_when_the_list_never_holds_still_and_also_when_it_only_reorders()
    {
        var client = Library(AssetIdPage.MaxIds + 30, perMonth: 100_000);
        var pages = await OpenAsync(client);
        client.BeforeIds = () =>
        {
            // The same photos, as many as before, two of them the other way round.
            (client.Assets[10], client.Assets[11]) = (client.Assets[11], client.Assets[10]);
            return Task.CompletedTask;
        };

        await Assert.ThrowsAsync<ListChangedException>(() => pages.BetweenAsync(1, AssetIdPage.MaxIds + 30, TestContext.Current.CancellationToken));
        Assert.Equal(PhotoPages.StretchTries * 2, client.Stretches.Count);
    }

    [Fact]
    public async Task What_a_search_found_gives_its_stretches_without_an_engine()
    {
        var found = PhotoPages.Found([LibraryClient.Photo(7), LibraryClient.Photo(3), LibraryClient.Photo(9)]);
        Assert.Equal([3L, 9L], (await found.BetweenAsync(9, 3, TestContext.Current.CancellationToken)).Ids);
        Assert.Equal([7L, 3L, 9L], (await found.BetweenAsync(7, 9, TestContext.Current.CancellationToken)).Ids);
        var gone = await found.BetweenAsync(7, 99, TestContext.Current.CancellationToken);
        Assert.Empty(gone.Ids);
        Assert.Equal([99L], gone.NotListed);
    }

    [Fact]
    public Task A_selection_is_the_same_photos_after_the_library_moves_them_without_changing_how_many_there_are() => OneAtATime(async () =>
    {
        // The case a selection of places got wrong: a photo's date is read, it moves, and
        // the number of photos is what it was, so nothing said that the places changed.
        var client = Library(250);
        var pages = await OpenAsync(client);
        var counts = 0;
        pages.CountChanged += () => counts++;
        var selection = new PhotoSelection();
        var chosen = pages.At(1).Asset!;
        selection.Toggle(chosen);
        pages.At(1).Changed += () => { };       // on screen, so that a refresh asks for it again

        var moved = client.Assets[40];
        client.Assets.RemoveAt(40);
        client.Assets.Insert(0, moved);         // to the front: every place before 40 holds another photo
        await pages.RefreshAsync();

        Assert.Equal(0, counts);
        Assert.NotEqual(chosen.AssetId, pages.At(1).Asset!.AssetId);
        Assert.False(selection.IsSelected(pages.At(1).Asset));      // the photo that took its place is not selected
        Assert.True(selection.IsSelected(pages.At(2).Asset));       // the photo that was chosen still is, where it is now
        Assert.Equal(chosen.AssetId, pages.At(2).Asset!.AssetId);
        Assert.Equal(1, selection.Count);
    });

    [Fact]
    public Task Photos_leaving_shorten_the_list() => OneAtATime(async () =>
    {
        var client = Library(250);
        var pages = await OpenAsync(client);
        await pages.NeedAsync(240);
        var last = pages.At(240);
        client.Assets.RemoveRange(100, 150);

        await pages.RefreshAsync();
        Assert.Equal(100, pages.Count);
        Assert.NotSame(last, pages.At(240));                    // that place is no more
    });

    [Fact]
    public Task What_a_search_found_is_a_list_that_is_whole_and_asks_for_nothing() => OneAtATime(async () =>
    {
        var found = Enumerable.Range(1, 3).Select(i => LibraryClient.Photo(i * 10, new DateTime(2026, 12 - i, 15))).ToList();
        var jpeg = new PhotoFilter(FileTypes: ["image/jpeg"]);
        var pages = PhotoPages.Found(found, jpeg);
        Assert.True(pages.IsFound);
        Assert.Equal(3, pages.Count);
        Assert.Equal(jpeg, pages.Filter);
        Assert.Equal([10, 20, 30], Enumerable.Range(0, 3).Select(i => pages.At(i).Asset!.AssetId));
        Assert.All(Enumerable.Range(0, 3), i => Assert.Null(pages.At(i).Month));      // in order of likeness, not of time

        var counts = 0;
        pages.CountChanged += () => counts++;
        await pages.NeedAsync(2);
        await pages.RefreshAsync();
        Assert.Equal(20, pages.At(1).Asset!.AssetId);          // nothing was emptied
        Assert.Equal(0, counts);

        Assert.Equal(0, PhotoPages.Found([]).Count);
        Assert.False((await OpenAsync(Library(5))).IsFound);
    });
}
