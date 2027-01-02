using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class MapPhotosTests
{
    private static readonly MapViewport s_view = new(MapPoint.From(47, 8), 6, 1000, 700);
    private static readonly PhotoFilter s_camera = new(Cameras: ["X100V"]);

    private readonly Engine _engine = new();
    private readonly List<string> _notes = [];
    private int _changed;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private MapPhotos Photos(CancellationTokenSource? closing = null)
    {
        var photos = new MapPhotos(_engine, TimeProvider.System, closing?.Token ?? Token, (what, _) => _notes.Add(what), _ => TimeSpan.Zero);
        photos.Changed += () => _changed++;
        return photos;
    }

    [Fact]
    public async Task The_engine_is_asked_once_for_more_than_is_in_view()
    {
        var photos = Photos();
        await photos.LookAsync(s_view);
        await photos.LookAsync(s_view.Dragged(300, 100));

        var asked = Assert.Single(_engine.Views);
        Assert.Equal(6, asked.Zoom);
        Assert.Equal(MapViewport.PerTile, asked.PerTile);
        Assert.Null(asked.Photos);
        Assert.True(asked.Area.West < (s_view.West * 360) - 180);

        await photos.LookAsync(s_view.ZoomedAt(0, 0, 7));
        Assert.Equal(7, _engine.Views[^1].Zoom);
        Assert.Equal(2, _engine.Views.Count);
    }

    [Fact]
    public async Task Filters_are_those_of_the_grid()
    {
        var photos = Photos();
        await photos.LookAsync(s_view);
        var backwards = s_camera with { CapturedFrom = new(2024, 5, 2), CapturedTo = new(2024, 5, 1) };
        await photos.ShowAsync(new SearchQuery(Filter: backwards), Token);

        Assert.Equal(new SearchQuery(Filter: backwards).Narrowed, _engine.Views[^1].Filter);
        Assert.Equal(backwards, photos.Query.Filter);

        var open = await photos.OpenAsync(Group("6.1.1", 3), Token);
        Assert.Equal(new SearchQuery(Filter: backwards).Narrowed with { Group = "6.1.1" }, open.Filter);
        Assert.Equal(open.Filter, _engine.Opened);
    }

    [Fact]
    public async Task A_search_leaves_only_its_photos_and_a_group_opens_the_ones_it_holds_best_first()
    {
        _engine.Hits = [7, 3, 9, 4];
        var photos = Photos();
        await photos.LookAsync(s_view);
        await photos.ShowAsync(new SearchQuery("beach"), Token);

        Assert.Equal([7, 3, 9, 4], _engine.Views[^1].Photos);
        var open = await photos.OpenAsync(Group("6.1.1", 2) with { Photos = [9, 7] }, Token);
        Assert.Equal(2, open.Count);
        Assert.Equal([7, 9], [open.At(0).Asset!.AssetId, open.At(1).Asset!.AssetId]);
        Assert.Null(_engine.Opened);
    }

    [Fact]
    public async Task What_is_in_view_is_asked_for_within_the_filters_and_no_wider_than_the_view()
    {
        var photos = Photos();
        await photos.LookAsync(s_view);
        await photos.ShowAsync(new SearchQuery(Filter: s_camera), Token);
        var open = await photos.InViewAsync(s_view, Token);

        Assert.Equal(s_camera with { Area = s_view.Area }, open.Filter);
        Assert.Equal(open.Filter, _engine.Opened);
    }

    [Fact]
    public async Task Of_a_search_the_hits_taken_in_view_are_in_it_best_first()
    {
        _engine.Hits = [7, 3, 9, 4];
        _engine.Places = new() { [7] = (47.1, 8.1), [3] = (-33, 151), [9] = (46.9, 7.9) };       // 4 has none
        var photos = Photos();
        await photos.LookAsync(s_view);
        await photos.ShowAsync(new SearchQuery("beach"), Token);

        var open = await photos.InViewAsync(s_view, Token);
        Assert.Equal([7, 9], Ids(open));
        var around = s_view with { Center = s_view.Center with { X = s_view.Center.X + 2 } };
        open = await photos.InViewAsync(around, Token);         // dragged around the world twice
        Assert.Equal([7, 9], Ids(open));
        Assert.Null(_engine.Opened);
    }

    private static long[] Ids(PhotoPages pages) => [.. Enumerable.Range(0, pages.Count).Select(index => pages.At(index).Asset!.AssetId)];

    [Fact]
    public async Task A_search_that_finds_nothing_has_nothing_to_ask_the_map_for()
    {
        var photos = Photos();
        await photos.LookAsync(s_view);
        _engine.Views.Clear();
        await photos.ShowAsync(new SearchQuery("unicorn"), Token);

        Assert.Empty(_engine.Views);
        Assert.Empty(photos.Groups!.Groups);
        Assert.Equal("unicorn", photos.Query.Text);
    }

    [Fact]
    public async Task What_is_shown_is_of_the_search_before_until_the_next_is_here()
    {
        var photos = Photos();
        await photos.ShowAsync(SearchQuery.None, Token);      // no view yet
        Assert.Empty(_engine.Views);

        var held = _engine.Hold = new();
        var looking = photos.LookAsync(s_view);
        await _engine.AskedAsync(1);
        var showing = photos.ShowAsync(new SearchQuery(Filter: s_camera), Token);
        held.SetResult();
        await Task.WhenAll(looking, showing);

        Assert.Equal(1, _changed);      // the late answer was to another question
        Assert.Equal(s_camera, photos.Query.Filter);
        Assert.Equal(2, _engine.Views.Count);
    }

    [Fact]
    public async Task A_view_that_moved_on_while_waiting_is_asked_for_after()
    {
        var photos = Photos();
        var held = _engine.Hold = new();
        var first = photos.LookAsync(s_view);
        await _engine.AskedAsync(1);
        var second = photos.LookAsync(s_view.Dragged(3000, 0));
        _ = photos.LookAsync(s_view.Dragged(6000, 0));
        held.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(2, _engine.Views.Count);       // not the one in between
    }

    [Fact]
    public async Task A_changed_library_is_asked_again_for_the_same_view()
    {
        var photos = Photos();
        await photos.LookAsync(s_view);
        await photos.RenewAsync();

        Assert.Equal(2, _engine.Views.Count);
        Assert.Equal(_engine.Views[0], _engine.Views[1]);
        Assert.Equal(2, _changed);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(5, true)]
    public async Task An_engine_that_does_not_answer_is_asked_until_it_does_and_that_is_said_after_a_few_tries(int failures, bool isSaid)
    {
        _engine.Failures = failures;
        var photos = Photos();
        List<bool> said = [];
        photos.Changed += () => said.Add(photos.IsUnanswered);
        await photos.LookAsync(s_view);

        Assert.Equal(failures, _notes.Count);
        Assert.NotNull(photos.Groups);
        Assert.Equal(isSaid ? [true, false] : [false], said);       // once, and taken back with the answer
    }

    [Fact]
    public async Task A_refusal_is_shown_and_not_asked_again_until_something_changes()
    {
        _engine.Refusal = new ApiError("engine_too_old", "Update it.");
        var photos = Photos();
        await photos.LookAsync(s_view);
        await photos.LookAsync(s_view.Dragged(10, 0));

        Assert.Single(_engine.Views);
        Assert.Equal("engine_too_old", photos.Refusal?.Code);
        Assert.Null(photos.Groups);

        _engine.Refusal = null;
        await photos.RenewAsync();
        Assert.Null(photos.Refusal);
    }

    [Fact]
    public async Task Nothing_is_asked_once_the_screen_is_gone()
    {
        using var closing = new CancellationTokenSource();
        var photos = Photos(closing);
        await closing.CancelAsync();
        await photos.LookAsync(s_view);

        Assert.Empty(_engine.Views);
    }

    private static MapGroup Group(string id, int count) => new(id, count, 47, 8, new(7, 46, 9, 48), 1, null);

    private sealed class Engine : FakeNeonSiftClient
    {
        private readonly SemaphoreSlim _asked = new(0);

        public List<MapView> Views { get; } = [];

        public long[] Hits { get; set; } = [];

        public Dictionary<long, (double Latitude, double Longitude)> Places { get; set; } = [];

        public PhotoFilter? Opened { get; private set; }

        public int Failures { get; set; }

        public ApiError? Refusal { get; set; }

        public TaskCompletionSource? Hold { get; set; }

        public async Task AskedAsync(int times)
        {
            for (var i = 0; i < times; i++)
            {
                await _asked.WaitAsync(Token);
            }
        }

        public override async Task<MapGroups> GetMapGroupsAsync(MapView view, CancellationToken cancellationToken = default)
        {
            Views.Add(view);
            _asked.Release();
            if (Hold is { } hold)
            {
                await hold.Task;
            }

            if (Refusal is { } refusal)
            {
                throw new NeonSiftApiException(refusal);
            }

            return Failures-- > 0 ? throw new HttpRequestException("Down.") : new MapGroups([Group("6.1.1", 3)], 3, 1);
        }

        public override Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SearchResponse([.. Hits.Select(id => new SearchHit(At(id), 1))], 100, 5, "test"));

        private AssetInfo At(long id) =>
            Places.TryGetValue(id, out var at) ? LibraryClient.Photo(id) with { Latitude = at.Latitude, Longitude = at.Longitude } : LibraryClient.Photo(id);

        public override Task<AssetPage> GetAssetsAsync(int skip, int take, PhotoFilter? filter = null, CancellationToken cancellationToken = default)
        {
            Opened = filter;
            return Task.FromResult(new AssetPage([LibraryClient.Photo(1)], 1, skip, ByPlace: true));
        }
    }
}
