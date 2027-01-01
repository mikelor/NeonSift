using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Map;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>The map's pictures: nothing before the yes, nothing after it is taken back, and the server's rules in between.</summary>
public sealed class MapTilesTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-map");
    private readonly FakeTileServer _server = new();
    private readonly Clock _clock = new();
    private readonly List<MapTiles> _made = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _made.ForEach(tiles => tiles.Dispose());
        _server.Dispose();
        _data.Dispose();
    }

    private MapTiles Tiles(long? room = null)
    {
        var catalog = new CatalogOptions(_data.Path);
        var tiles = new MapTiles(catalog, new MapConsent(catalog), new MapServerChoiceFile(catalog), _clock, NullLogger<MapTiles>.Instance, _server) { MostKeptBytes = room ?? long.MaxValue };
        _made.Add(tiles);
        return tiles;
    }

    private MapTiles On(long? room = null)
    {
        var tiles = Tiles(room);
        tiles.TurnOn();
        return tiles;
    }

    private static TileKey Key(int zoom = 3, int x = 2, int y = 1)
    {
        Assert.True(TileKey.TryCreate(zoom, x, y, out var key));
        return key;
    }

    private string[] Kept() => Directory.Exists(_data.Combine(MapTiles.FolderName))
        ? Directory.GetFiles(_data.Combine(MapTiles.FolderName), "*", SearchOption.AllDirectories)
        : [];

    private async Task AskedAsync(int count)
    {
        while (_server.Requests.Count < count)
        {
            await Task.Delay(5, Token);
        }
    }

    [Fact]
    public async Task On_a_new_installation_it_is_off_and_nobody_is_asked()
    {
        var tiles = Tiles();

        Assert.False(tiles.Status().IsOn);
        Assert.Null(await tiles.GetAsync(Key(), Token));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Turning_it_on_asks_for_nothing_until_a_tile_is_wanted_and_is_kept_across_starts()
    {
        On();
        Assert.Empty(_server.Requests);

        var next = Tiles();
        Assert.True(next.Status().IsOn);
        Assert.Equal(FakeTileServer.PictureBytes(), (await next.GetAsync(Key(), Token))!.Picture);
        Assert.Equal("https://tile.openstreetmap.org/3/2/1.png", Assert.Single(_server.Requests).Address);
    }

    [Fact]
    public async Task A_yes_to_other_terms_is_not_a_yes_to_these()
    {
        await On().GetAsync(Key(), Token);
        var note = _data.Combine(MapConsent.FileName);
        var given = File.ReadAllLines(note);
        given[1] = "internet-address-name-with-link-and-tiles-2027-01";     // those before the question named the map around a photo
        File.WriteAllLines(note, given);

        var next = Tiles();
        next.CleanUp();
        Assert.False(next.Status().IsOn);
        Assert.Empty(Kept());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Turned_off_it_stays_off_though_the_yes_cannot_be_deleted(bool readOnly)
    {
        var tiles = On();
        await tiles.GetAsync(Key(), Token);
        var note = _data.Combine(MapConsent.FileName);
        using var held = readOnly ? null : new FileStream(note, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        File.SetAttributes(note, readOnly ? FileAttributes.ReadOnly : FileAttributes.Normal);
        try
        {
            Assert.False(tiles.TurnOff().IsOn);

            Assert.True(File.Exists(note));
            Assert.Empty(Kept());
            var next = Tiles();
            Assert.False(next.Status().IsOn);
            Assert.Null(await next.GetAsync(Key(), Token));
            Assert.Single(_server.Requests);
        }
        finally
        {
            File.SetAttributes(note, FileAttributes.Normal);
        }

        held?.Dispose();
        Tiles().TurnOn();
        Assert.True(Tiles().Status().IsOn);         // and a new yes counts again
    }

    [Fact]
    public async Task When_turning_it_off_cannot_be_written_down_it_says_so_and_is_off_with_its_tiles_gone()
    {
        var tiles = On();
        await tiles.GetAsync(Key(), Token);
        using var held = new FileStream(_data.Combine(MapConsent.FileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Directory.CreateDirectory(_data.Combine(MapConsent.TakenBackFileName));     // in the way of the second note

        Assert.ThrowsAny<Exception>(tiles.TurnOff);

        Assert.False(tiles.Status().IsOn);
        Assert.Empty(Kept());
    }

    [Fact]
    public async Task A_tile_that_could_not_be_deleted_is_gone_after_the_next_start()
    {
        var tiles = On();
        await tiles.GetAsync(Key(), Token);
        using (new FileStream(Assert.Single(Kept()), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(tiles.TurnOff().IsOn);
            Assert.Single(Kept());
        }

        Tiles().CleanUp();
        Assert.Empty(Kept());
    }

    [Fact]
    public async Task When_the_disk_takes_nothing_a_tile_is_shown_and_the_next_look_is_not_another_request()
    {
        File.WriteAllText(_data.Combine(MapTiles.FolderName), "in the way of the folder");
        var tiles = On();

        Assert.NotNull(await tiles.GetAsync(Key(), Token));
        Assert.NotNull(await tiles.GetAsync(Key(), Token));
        Assert.Single(_server.Requests);

        tiles.TurnOff();
        Assert.Null(await tiles.GetAsync(Key(), Token));
    }

    [Fact]
    public async Task One_tile_the_server_does_not_have_holds_up_no_other_and_is_not_asked_for_again_at_once()
    {
        _server.Answer = request => request.RequestUri!.AbsolutePath == "/3/2/1.png" ? new HttpResponseMessage(HttpStatusCode.NotFound) : FakeTileServer.Picture();
        var tiles = On();

        Assert.Null(await tiles.GetAsync(Key(), Token));
        Assert.Null(tiles.Status().Problem);
        Assert.NotNull(await tiles.GetAsync(Key(x: 3), Token));
        Assert.Null(await tiles.GetAsync(Key(), Token));
        Assert.Equal(2, _server.Requests.Count);

        _clock.Now += TimeSpan.FromHours(2);
        await tiles.GetAsync(Key(), Token);
        Assert.Equal(3, _server.Requests.Count);
    }

    [Fact]
    public async Task The_request_says_neonsift_and_where_its_makers_are_and_nothing_else()
    {
        await On().GetAsync(Key(), Token);

        var asked = Assert.Single(_server.Requests);
        Assert.Equal("NeonSift (+https://github.com/mikelor/NeonSift)", asked.UserAgent);
        Assert.Equal(["User-Agent"], asked.Headers);
    }

    [Fact]
    public async Task Turned_off_it_asks_nobody_gives_out_nothing_and_deletes_what_it_kept()
    {
        var tiles = On();
        await tiles.GetAsync(Key(), Token);
        Assert.Single(Kept());

        Assert.False(tiles.TurnOff().IsOn);

        Assert.Empty(Kept());
        Assert.Null(await tiles.GetAsync(Key(), Token));
        Assert.Single(_server.Requests);
        Assert.False(Tiles().Status().IsOn);        // the next start remembers
    }

    [Fact]
    public async Task Turned_off_while_tiles_are_on_their_way_the_rest_are_never_asked_for_and_none_is_kept()
    {
        _server.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tiles = On();
        var wanted = Enumerable.Range(0, 6).Select(x => tiles.GetAsync(Key(x: x), Token)).ToList();
        await AskedAsync(2);

        tiles.TurnOff();
        _server.Hold.SetResult();

        Assert.All(await Task.WhenAll(wanted), Assert.Null);
        Assert.Equal(2, _server.Requests.Count);
        Assert.Empty(Kept());

        // And on again at once, a tile given up on is asked for anew.
        tiles.TurnOn();
        Assert.NotNull(await tiles.GetAsync(Key(x: 0), Token));
    }

    [Fact]
    public async Task A_tile_is_kept_seven_days_when_the_server_does_not_say_and_then_asked_about_again()
    {
        var tiles = On();
        await tiles.GetAsync(Key(), Token);

        _clock.Now += TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1);
        await tiles.GetAsync(Key(), Token);
        Assert.Single(_server.Requests);

        _clock.Now += TimeSpan.FromMinutes(2);
        await tiles.GetAsync(Key(), Token);
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task A_tile_is_kept_as_long_as_the_server_says_less_the_time_it_was_already_old()
    {
        _server.Answer = _ =>
        {
            var answer = FakeTileServer.Picture();
            answer.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.FromHours(10) };
            answer.Headers.Age = TimeSpan.FromHours(4);
            return answer;
        };
        var tiles = On();
        Assert.Equal(_clock.Now.AddHours(6), (await tiles.GetAsync(Key(), Token))!.FreshUntil);

        _server.Answer = _ =>
        {
            var answer = FakeTileServer.Picture();
            answer.Content.Headers.Expires = _clock.Now.AddHours(3);
            return answer;
        };
        Assert.Equal(_clock.Now.AddHours(3), (await tiles.GetAsync(Key(x: 3), Token))!.FreshUntil);
    }

    [Fact]
    public async Task An_old_tile_is_asked_about_by_its_mark_and_not_changed_means_it_is_good_again()
    {
        _server.Answer = request =>
        {
            var answer = request.Headers.IfNoneMatch.Count > 0 ? new HttpResponseMessage(HttpStatusCode.NotModified) : FakeTileServer.Picture();
            answer.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            answer.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.FromHours(1) };
            return answer;
        };
        await On().GetAsync(Key(), Token);
        _clock.Now += TimeSpan.FromHours(2);

        var next = Tiles();     // the mark is on the disk, not in memory
        Assert.Equal(FakeTileServer.PictureBytes(), (await next.GetAsync(Key(), Token))!.Picture);
        await next.GetAsync(Key(), Token);

        Assert.Equal([null, "\"v1\""], _server.Requests.Select(asked => asked.IfNoneMatch));
    }

    [Fact]
    public async Task With_no_network_a_tile_seen_once_is_shown_again_however_old_and_the_trouble_is_named()
    {
        var tiles = On();
        await tiles.GetAsync(Key(), Token);
        _clock.Now += TimeSpan.FromDays(400);
        _server.Answer = _ => throw new HttpRequestException("No such host is known.");

        Assert.NotNull(await tiles.GetAsync(Key(), Token));
        Assert.Null(await tiles.GetAsync(Key(x: 5), Token));
        Assert.Equal(MapProblem.Unreachable, tiles.Status().Problem);
        Assert.Equal(2, _server.Requests.Count);        // and the second missing one did not wait for another failure

        _server.Answer = _ => FakeTileServer.Picture();
        _clock.Now += TimeSpan.FromSeconds(11);
        Assert.NotNull(await tiles.GetAsync(Key(x: 5), Token));
        Assert.Null(tiles.Status().Problem);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_right_after_a_failure_ends_the_wait_and_right_after_a_refusal_does_not(bool refused)
    {
        _server.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tiles = On();
        _server.Answer = request =>
        {
            if (request.RequestUri!.AbsolutePath == "/3/1/1.png")
            {
                return refused ? new HttpResponseMessage(HttpStatusCode.Forbidden) : throw new HttpRequestException("The connection was reset.");
            }

            Assert.True(SpinWait.SpinUntil(() => tiles.Status().Problem is not null, TimeSpan.FromSeconds(20)));
            return FakeTileServer.Picture();
        };

        var (fails, comes) = (tiles.GetAsync(Key(x: 1), Token), tiles.GetAsync(Key(x: 2), Token));
        await AskedAsync(2);
        _server.Hold.SetResult();
        Assert.Null(await fails);
        Assert.NotNull(await comes);

        // What is said and what is done agree: no gaps in the map without a word about them.
        Assert.Equal(refused ? MapProblem.Refused : null, tiles.Status().Problem);
        _server.Answer = _ => FakeTileServer.Picture();
        Assert.Equal(refused, await tiles.GetAsync(Key(x: 1), Token) is null);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, null, 60)]
    [InlineData(HttpStatusCode.TooManyRequests, 600, 600)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 1, 60)]
    [InlineData(HttpStatusCode.TooManyRequests, 999_999, 3600)]
    [InlineData(HttpStatusCode.Redirect, null, 60)]
    public async Task A_server_that_refuses_is_left_alone_for_as_long_as_it_asks_within_reason(HttpStatusCode status, int? retryAfter, int seconds)
    {
        _server.Answer = _ =>
        {
            var answer = new HttpResponseMessage(status);
            answer.Headers.RetryAfter = retryAfter is { } wait ? new RetryConditionHeaderValue(TimeSpan.FromSeconds(wait)) : null;
            return answer;
        };
        var tiles = On();

        Assert.Null(await tiles.GetAsync(Key(), Token));
        Assert.Equal(MapProblem.Refused, tiles.Status().Problem);

        _clock.Now += TimeSpan.FromSeconds(seconds - 1);
        await tiles.GetAsync(Key(x: 4), Token);
        Assert.Single(_server.Requests);

        _clock.Now += TimeSpan.FromSeconds(2);
        await tiles.GetAsync(Key(x: 4), Token);
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task A_sign_in_page_that_answers_in_the_servers_place_is_not_kept_as_a_picture()
    {
        _server.Answer = _ => FakeTileServer.Picture("<html>Welcome to the hotel</html>"u8.ToArray());
        var tiles = On();

        Assert.Null(await tiles.GetAsync(Key(), Token));
        Assert.Equal(MapProblem.Refused, tiles.Status().Problem);
        Assert.Empty(Kept());
    }

    [Fact]
    public async Task Two_asking_for_one_tile_make_one_request_and_one_leaving_does_not_end_it_for_the_other()
    {
        _server.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tiles = On();
        using var leaves = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var first = tiles.GetAsync(Key(), leaves.Token);
        var second = tiles.GetAsync(Key(), Token);
        await AskedAsync(1);

        await leaves.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        _server.Hold.SetResult();

        Assert.NotNull(await second);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task At_most_two_requests_run_at_once_and_a_tile_nobody_waits_for_any_longer_is_never_asked_for()
    {
        _server.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tiles = On();
        using var scrolledAway = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var first = new[] { tiles.GetAsync(Key(x: 0), Token), tiles.GetAsync(Key(x: 1), Token) };
        await AskedAsync(2);
        var passed = Enumerable.Range(2, 4).Select(x => tiles.GetAsync(Key(x: x), scrolledAway.Token)).ToList();
        var wanted = tiles.GetAsync(Key(x: 7), Token);

        await scrolledAway.CancelAsync();
        foreach (var gone in passed)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gone);
        }

        _server.Hold.SetResult();
        await Task.WhenAll(first);

        Assert.NotNull(await wanted);
        Assert.Equal(2, _server.MostAtOnce);
        Assert.Equal(["0", "1", "7"], _server.Requests.Select(asked => asked.Address.Split('/')[^2]).Order());
    }

    [Fact]
    public async Task The_tiles_kept_stay_within_their_room_and_those_looked_at_longest_ago_go_first()
    {
        _server.Answer = _ => FakeTileServer.Picture(FakeTileServer.PictureBytes(size: 1000));
        var tiles = On(room: 5500);
        for (var x = 0; x < 5; x++)
        {
            await tiles.GetAsync(Key(x: x), Token);
            File.SetLastWriteTimeUtc(Kept().Single(path => path.EndsWith(Path.Combine($"{x}", "1.tile"), StringComparison.Ordinal)), new DateTime(2020, 1, 1 + x));
        }

        await tiles.GetAsync(Key(x: 0), Token);     // the oldest, looked at again, without a request
        Assert.Equal(5, _server.Requests.Count);
        await tiles.GetAsync(Key(x: 5), Token);
        await tiles.Tidying;

        Assert.True(Kept().Sum(path => new FileInfo(path).Length) <= 5500 / 10 * 9);
        Assert.Equal(["0", "3", "4", "5"], Directory.GetDirectories(_data.Combine(Path.Combine(MapTiles.FolderName, "3"))).Select(Path.GetFileName).Order());
    }

    [Theory]
    [InlineData("")]
    [InlineData("neonsift-tile-1\n")]
    [InlineData("neonsift-tile-1\nnot a time\n\n")]
    [InlineData("neonsift-tile-1\n2099-01-01T00:00:00Z\n\nnot a picture")]
    public async Task A_damaged_file_is_fetched_again(string content)
    {
        var tiles = On();
        await tiles.GetAsync(Key(), Token);
        File.WriteAllText(Assert.Single(Kept()), content);

        Assert.NotNull(await tiles.GetAsync(Key(), Token));
        Assert.Equal(2, _server.Requests.Count);
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(20, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(3, 8, 0)]
    [InlineData(3, 0, 8)]
    [InlineData(3, -1, 0)]
    [InlineData(3, 0, -1)]
    public void A_square_that_is_not_on_the_map_has_no_key(int zoom, int x, int y) => Assert.False(TileKey.TryCreate(zoom, x, y, out _));

    private static MapServer Own(string address = "https://tiles.example.com/v1/{z}/{x}/{y}.jpg?key=secret", string? credit = null)
    {
        var (server, problem) = MapServer.Read(address, credit);
        Assert.Null(problem);
        return server!;
    }

    [Fact]
    public async Task Another_server_is_asked_for_nothing_until_there_is_a_yes_to_that_one_and_the_old_tiles_are_gone()
    {
        var tiles = On();
        await tiles.GetAsync(Key(), Token);

        Assert.False(tiles.Use(Own()).IsOn);

        Assert.Empty(Kept());
        Assert.Null(await tiles.GetAsync(Key(), Token));
        Assert.Single(_server.Requests);
        Assert.False(Tiles().Status().IsOn);

        tiles.TurnOn();
        await tiles.GetAsync(Key(), Token);
        Assert.Equal("https://tiles.example.com/v1/3/2/1.jpg?key=secret", _server.Requests.Last().Address);
        var next = Tiles().Status();                // and the next start has both
        Assert.True(next is { IsOn: true, IsOwnServer: true, Server: "tiles.example.com" });

        // Back again is another server too.
        Assert.False(tiles.Use(MapServer.OpenStreetMap).IsOn);
        Assert.False(File.Exists(_data.Combine(MapServerChoiceFile.FileName)));
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task A_server_written_into_the_file_by_another_hand_has_no_yes()
    {
        On();
        File.WriteAllLines(_data.Combine(MapServerChoiceFile.FileName), ["https://elsewhere.example.com/{z}/{x}/{y}.png"]);

        var next = Tiles();

        Assert.True(next.Status() is { IsOn: false, Server: "elsewhere.example.com" });
        Assert.Null(await next.GetAsync(Key(), Token));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_chosen_servers_file_that_is_damaged_is_openstreetmap_and_the_yes_to_the_other_does_not_count()
    {
        var tiles = Tiles();
        tiles.Use(Own());
        tiles.TurnOn();
        File.WriteAllText(_data.Combine(MapServerChoiceFile.FileName), "not an address");

        Assert.True(Tiles().Status() is { IsOn: false, IsOwnServer: false });
    }

    [Fact]
    public async Task When_the_server_cannot_be_written_down_it_is_the_one_before()
    {
        var tiles = On();
        Directory.CreateDirectory(_data.Combine(MapServerChoiceFile.FileName));     // in the way of the file

        Assert.ThrowsAny<Exception>(() => tiles.Use(Own()));

        Assert.True(tiles.Status() is { IsOn: true, IsOwnServer: false });      // nothing changed at all
        Assert.True(Tiles().Status() is { IsOn: true, IsOwnServer: false });
        await tiles.GetAsync(Key(), Token);
        Assert.StartsWith("https://tile.openstreetmap.org/", Assert.Single(_server.Requests).Address, StringComparison.Ordinal);
    }

    /// <summary>Plays a yes that can be neither deleted nor overruled.</summary>
    private FileStream HoldTheYes()
    {
        Directory.CreateDirectory(_data.Combine(MapConsent.TakenBackFileName));
        return new FileStream(_data.Combine(MapConsent.FileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    }

    [Fact]
    public async Task The_server_changes_though_the_yes_to_the_one_before_cannot_be_taken_back_and_that_yes_does_not_count()
    {
        var tiles = On();
        await tiles.GetAsync(Key(), Token);
        using var held = HoldTheYes();

        Assert.True(tiles.Use(Own()) is { IsOn: false, IsOwnServer: true });

        Assert.Empty(Kept());
        Directory.Delete(_data.Combine(MapConsent.TakenBackFileName));      // so that only the address speaks against the yes
        Assert.True(Tiles().Status() is { IsOn: false, IsOwnServer: true });
    }

    [Fact]
    public void Back_at_a_server_whose_old_yes_cannot_be_taken_back_it_says_so()
    {
        var tiles = On();
        using var held = HoldTheYes();
        tiles.Use(Own());

        Assert.ThrowsAny<Exception>(() => tiles.Use(MapServer.OpenStreetMap));

        Assert.True(tiles.IsUsing(MapServer.OpenStreetMap));
        Assert.False(tiles.Status().IsOn);
    }

    [Fact]
    public void The_address_with_its_key_is_in_one_file_only()
    {
        var tiles = Tiles();
        tiles.Use(Own());
        tiles.TurnOn();

        var holding = Directory.GetFiles(_data.Path, "*", SearchOption.AllDirectories).Where(path => File.ReadAllText(path).Contains("secret", StringComparison.Ordinal));

        Assert.Equal(MapServerChoiceFile.FileName, Path.GetFileName(Assert.Single(holding)));
    }

    [Theory]
    [InlineData("HTTPS://Tile.OpenStreetMap.org/{z}/{x}/{y}.png")]
    [InlineData("https://tile.openstreetmap.org:443/{z}/{x}/{y}.png?")]
    public void OpenStreetMaps_server_is_that_however_it_is_written(string address) =>
        Assert.Same(MapServer.OpenStreetMap, MapServer.Read(address, credit: null).Server);

    [Theory]
    [InlineData("https://tile.openstreetmap.org/{z}/{y}/{x}.png")]
    [InlineData("https://tile.openstreetmap.org/{z}/{x}/{y}.png?key=1")]
    public void Another_address_on_it_is_not(string address) => Assert.True(Own(address).IsOwn);

    /// <summary>With the real handler and a server on this computer: what the logs and a listening telemetry exporter get to see.</summary>
    [Fact]
    public async Task Neither_the_log_nor_a_trace_says_which_tile_which_server_or_what_key()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();                                            // nobody answers there
        var address = $"http://localhost:{port}/secret/{{z}}/{{x}}/{{y}}.png";

        var traced = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var exporter = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("System.Net.Http", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => traced.Enqueue($"{activity.GetTagItem("url.full")}"),
        };
        ActivitySource.AddActivityListener(exporter);

        var catalog = new CatalogOptions(_data.Path);
        var log = new Lines();
        using var tiles = new MapTiles(catalog, new MapConsent(catalog), new MapServerChoiceFile(catalog), _clock, log);
        tiles.Use(Own(address));
        tiles.TurnOn();
        Assert.Null(await tiles.GetAsync(Key(), Token));
        Assert.Equal(MapProblem.Unreachable, tiles.Status().Problem);

        Assert.DoesNotContain(traced, url => url.Contains($":{port}/", StringComparison.Ordinal));
        Assert.Contains("could not be reached", Assert.Single(log.Written), StringComparison.Ordinal);
        Assert.DoesNotContain("localhost", log.Written[0], StringComparison.Ordinal);
        Assert.DoesNotContain("secret", log.Written[0], StringComparison.Ordinal);

        // The listening works: an ordinary client's request is seen.
        using var ordinary = new HttpClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => ordinary.GetAsync($"http://localhost:{port}/seen", Token));
        Assert.Contains(traced, url => url.Contains($":{port}/seen", StringComparison.Ordinal));
    }

    private sealed class Lines : ILogger<MapTiles>
    {
        public List<string> Written { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Written.Add(formatter(state, exception) + exception);
    }

    [Fact]
    public async Task Only_the_credit_changed_the_map_stays_on_with_its_tiles()
    {
        var tiles = Tiles();
        tiles.Use(Own());
        tiles.TurnOn();
        await tiles.GetAsync(Key(), Token);
        Assert.Equal("© OpenStreetMap contributors", tiles.Status().Credit);

        var after = tiles.Use(Own(credit: " Maps by Example "));

        Assert.True(after is { IsOn: true, Credit: "Maps by Example", CreditUrl: null });
        Assert.Single(Kept());
        Assert.Equal("Maps by Example", Tiles().Status().Credit);
    }

    [Fact]
    public async Task A_jpeg_is_a_picture_too()
    {
        _server.Answer = _ => FakeTileServer.Picture([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]);
        var tiles = On();

        Assert.Equal("image/jpeg", (await tiles.GetAsync(Key(), Token))!.MediaType);
        Assert.Equal("image/jpeg", (await Tiles().GetAsync(Key(), Token))!.MediaType);      // from the disk
        Assert.Single(_server.Requests);
    }

    [Theory]
    [InlineData("https://tiles.example.com/{z}/{x}/{y}.png", "tiles.example.com")]
    [InlineData(" https://tiles.example.com:8443/t?z={z}&x={x}&y={y} ", "tiles.example.com:8443")]
    [InlineData("http://localhost:8080/{z}/{x}/{y}.png", "localhost:8080")]
    [InlineData("http://127.0.0.1/{z}/{y}/{x}", "127.0.0.1")]
    public void These_can_be_a_map_server(string address, string name)
    {
        var server = Own(address);
        Assert.Equal(name, server.Name);
        Assert.True(server.IsOwn);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tiles")]
    [InlineData("/{z}/{x}/{y}.png")]
    [InlineData("https://tiles.example.com/{z}/{x}.png")]                   // not every place
    [InlineData("https://tiles.example.com/{z}/{x}/{y}/{x}.png")]           // one twice
    [InlineData("https://{s}.example.com/{z}/{x}/{y}.png")]                 // another brace
    [InlineData("https://{x}.example.com/{z}/{y}.png")]                     // a server of its own for each tile
    [InlineData("https://tiles.example.com:{z}/{x}/{y}.png")]
    [InlineData("https://[fe80::1%{x}]/{z}/{y}.png")]                       // .NET leaves that part out when it compares names
    [InlineData("https://[fe80::1%25{x}]/{z}/{y}.png")]
    [InlineData("https://[fe80::1%4]/{z}/{x}/{y}.png")]
    [InlineData("https://tiles%2eexample.com/{z}/{x}/{y}.png")]
    [InlineData("https://{x}\\tiles.example.com/{z}/{y}.png")]
    [InlineData("https://{x}?{z}/{y}")]
    [InlineData("http://tiles.example.com/{z}/{x}/{y}.png")]                // readable on the way
    [InlineData("http://192.168.1.5/{z}/{x}/{y}.png")]
    [InlineData("file:///C:/tiles/{z}/{x}/{y}.png")]
    [InlineData("https://me:secret@tiles.example.com/{z}/{x}/{y}.png")]
    [InlineData("https://tiles.example.com/{z}/{x}/{y}.png#part")]
    [InlineData("https://tiles.example.com/a b/{z}/{x}/{y}.png")]
    public void These_cannot_and_it_says_why(string? address)
    {
        var (server, problem) = MapServer.Read(address, credit: null);
        Assert.Null(server);
        Assert.NotEmpty(problem!);
    }

    [Theory]
    [InlineData("two\nlines")]
    [InlineData(MapServer.MostCreditLength + 1)]
    public void A_credit_is_one_short_line(object credit) =>
        Assert.Null(MapServer.Read("https://tiles.example.com/{z}/{x}/{y}.png", credit as string ?? new string('a', (int)credit)).Server);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

/// <summary>The same through the API: who may turn the map on, and who may look at it.</summary>
public sealed class MapEndpointTests : IAsyncDisposable
{
    private const string Tile = "/api/v1/map/tiles/3/2/1";
    private static readonly string s_launch = EngineToken.Create();

    private readonly EngineFactory _factory = new() { Token = s_launch };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private HttpClient Http(string? token)
    {
        var http = _factory.CreateClient();
        EngineToken.Apply(http, token);
        return http;
    }

    private INeonSiftClient Owner() => new NeonSiftHttpClient(Http(s_launch));

    private async Task<HttpClient> DeviceAsync()
    {
        var code = await Owner().CreatePairingCodeAsync(Token);
        return Http(Assert.IsType<PairedDevice>(await new NeonSiftHttpClient(Http(token: null)).ClaimPairingAsync(code.Code, "Phone", Token)).Token);
    }

    [Fact]
    public async Task The_owner_turns_it_on_and_off_through_the_client()
    {
        var owner = Owner();
        var before = await owner.GetMapAsync(Token);
        Assert.Equal(new MapSetup(IsOn: false, "tile.openstreetmap.org", IsOwnServer: false, "© OpenStreetMap contributors", "https://www.openstreetmap.org/copyright", MaxZoom: 19), before);

        Assert.True((await owner.TurnMapOnAsync(Token)).IsOn);
        Assert.True((await owner.GetMapAsync(Token)).IsOn);
        Assert.False((await owner.TurnMapOffAsync(Token)).IsOn);
        Assert.Empty(_factory.TileServer.Requests);
    }

    [Fact]
    public async Task A_device_is_told_the_map_is_off_and_gets_its_pictures_when_it_is_on()
    {
        var device = await DeviceAsync();

        using var off = await device.GetAsync(Tile, Token);
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);
        Assert.Equal("map_off", (await off.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.ApiError, Token))!.Code);
        Assert.False((await new NeonSiftHttpClient(device).GetMapAsync(Token)).IsOn);
        Assert.Empty(_factory.TileServer.Requests);

        await Owner().TurnMapOnAsync(Token);
        using var on = await device.GetAsync(Tile, Token);
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.Equal("image/png", on.Content.Headers.ContentType!.MediaType);
        Assert.Equal(FakeTileServer.PictureBytes(), await on.Content.ReadAsByteArrayAsync(Token));

        // It may be kept there, and not shown again without asking: so off here is off there.
        Assert.True(on.Headers.CacheControl is { Private: true, NoCache: true });
        device.DefaultRequestHeaders.IfNoneMatch.Add(on.Headers.ETag!);
        using var again = await device.GetAsync(Tile, Token);
        Assert.Equal(HttpStatusCode.NotModified, again.StatusCode);
        await Owner().TurnMapOffAsync(Token);
        using var gone = await device.GetAsync(Tile, Token);
        Assert.Equal(HttpStatusCode.Conflict, gone.StatusCode);
    }

    [Fact]
    public async Task A_client_gets_a_picture_or_nothing_and_no_error_when_there_is_none()
    {
        var owner = Owner();
        Assert.Null(await owner.GetMapTileAsync(3, 2, 1, Token));       // it is off

        await owner.TurnMapOnAsync(Token);
        Assert.Equal(FakeTileServer.PictureBytes(), await owner.GetMapTileAsync(3, 2, 1, Token));

        _factory.TileServer.Answer = _ => new HttpResponseMessage(HttpStatusCode.Forbidden);
        Assert.Null(await owner.GetMapTileAsync(3, 2, 2, Token));
        Assert.Equal(MapProblem.Refused, (await owner.GetMapAsync(Token)).Problem);
    }

    [Fact]
    public async Task Tiles_left_behind_are_deleted_at_start_though_nobody_opens_the_map()
    {
        var left = Path.Combine(_factory.DataDirectory, MapTiles.FolderName, "3", "2");
        Directory.CreateDirectory(left);
        File.WriteAllText(Path.Combine(left, "1.tile"), "left behind");

        await Owner().GetSystemInfoAsync(Token);

        while (Directory.Exists(Path.Combine(_factory.DataDirectory, MapTiles.FolderName)))
        {
            await Task.Delay(10, Token);
        }
    }

    [Fact]
    public async Task The_owner_chooses_a_server_and_a_device_is_told_its_name_and_not_its_address()
    {
        const string Address = "https://tiles.example.com/{z}/{x}/{y}.png?key=secret";
        var owner = Owner();
        await owner.TurnMapOnAsync(Token);

        var chosen = await owner.UseMapServerAsync(new MapServerChoice(Address, "Maps by Example"), Token);

        Assert.Equal(new MapSetup(IsOn: false, "tiles.example.com", IsOwnServer: true, "Maps by Example", CreditUrl: null, MaxZoom: 19, Address: Address), chosen);
        Assert.Equal(Address, (await owner.GetMapAsync(Token)).Address);
        var device = await DeviceAsync();
        Assert.DoesNotContain("secret", await device.GetStringAsync("/api/v1/map", Token), StringComparison.Ordinal);
        Assert.Equal("tiles.example.com", (await new NeonSiftHttpClient(device).GetMapAsync(Token)).Server);

        Assert.False((await owner.UseMapServerAsync(server: null, Token)).IsOwnServer);
        Assert.Empty(_factory.TileServer.Requests);
    }

    [Fact]
    public async Task An_address_that_cannot_be_used_is_refused_in_words_and_changes_nothing()
    {
        await Owner().TurnMapOnAsync(Token);

        var refused = await Assert.ThrowsAsync<NeonSiftApiException>(() => Owner().UseMapServerAsync(new MapServerChoice("http://tiles.example.com/{z}/{x}/{y}.png"), Token));

        Assert.Equal("invalid_server", refused.Error.Code);
        Assert.Contains("https://", refused.Message, StringComparison.Ordinal);
        Assert.True(await Owner().GetMapAsync(Token) is { IsOn: true, IsOwnServer: false });
    }

    [Theory]
    [InlineData("https://tiles.example.com/{z}/{x}/{y}.png")]
    [InlineData("nonsense")]
    public async Task Neither_a_device_nor_a_web_page_can_choose_the_server(string address)
    {
        var choice = new MapServerChoice(address);
        using var byDevice = await (await DeviceAsync()).PutAsJsonAsync("/api/v1/map/server", choice, NeonSiftJsonContext.Default.MapServerChoice, Token);
        var page = Http(s_launch);
        page.DefaultRequestHeaders.Add("Origin", "https://example.com");
        using var byPage = await page.PutAsJsonAsync("/api/v1/map/server", choice, NeonSiftJsonContext.Default.MapServerChoice, Token);
        using var back = await page.DeleteAsync("/api/v1/map/server", Token);

        Assert.All([byDevice, byPage, back], answer => Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode));
        Assert.False((await Owner().GetMapAsync(Token)).IsOwnServer);
    }

    [Fact]
    public async Task A_change_that_cannot_be_written_down_is_said_in_words()
    {
        Directory.CreateDirectory(Path.Combine(_factory.DataDirectory, MapConsent.FileName));       // in the way of the note

        var refused = await Assert.ThrowsAsync<NeonSiftApiException>(() => Owner().TurnMapOnAsync(Token));

        Assert.Equal("not_saved", refused.Error.Code);
        Assert.False((await Owner().GetMapAsync(Token)).IsOn);
    }

    [Fact]
    public async Task A_device_can_turn_it_neither_on_nor_off()
    {
        var device = await DeviceAsync();

        using var on = await device.PostAsync("/api/v1/map", content: null, Token);
        Assert.Equal(HttpStatusCode.Forbidden, on.StatusCode);
        Assert.False((await Owner().GetMapAsync(Token)).IsOn);

        await Owner().TurnMapOnAsync(Token);
        using var off = await device.DeleteAsync("/api/v1/map", Token);
        Assert.Equal(HttpStatusCode.Forbidden, off.StatusCode);
        Assert.True((await Owner().GetMapAsync(Token)).IsOn);
    }

    [Fact]
    public async Task Without_a_token_there_is_no_map()
    {
        await Owner().TurnMapOnAsync(Token);

        using var tile = await Http(token: null).GetAsync(Tile, Token);

        Assert.Equal(HttpStatusCode.Unauthorized, tile.StatusCode);
        Assert.Empty(_factory.TileServer.Requests);
    }

    [Theory]
    [InlineData("Origin", "https://example.com")]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    public async Task A_web_page_in_the_owners_browser_cannot_turn_it_on_for_them(string header, string value)
    {
        await using var open = new EngineFactory();
        var page = open.CreateClient();
        page.DefaultRequestHeaders.Add(header, value);

        using var on = await page.PostAsync("/api/v1/map", content: null, Token);

        Assert.Equal(HttpStatusCode.Forbidden, on.StatusCode);
        Assert.False((await open.CreateNeonSiftClient().GetMapAsync(Token)).IsOn);
    }

    [Theory]
    [InlineData("/api/v1/map/tiles/20/0/0")]
    [InlineData("/api/v1/map/tiles/3/8/0")]
    [InlineData("/api/v1/map/tiles/3/-1/0")]
    [InlineData("/api/v1/map/tiles/3/2/..%2F..%2Fcatalog")]
    public async Task A_square_that_is_not_on_the_map_is_not_found_and_not_asked_for(string path)
    {
        await Owner().TurnMapOnAsync(Token);

        using var answer = await Http(s_launch).GetAsync(path, Token);

        Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
        Assert.Empty(_factory.TileServer.Requests);
    }

    [Fact]
    public async Task When_the_server_gives_none_the_client_is_told_to_come_back_and_why()
    {
        _factory.TileServer.Answer = _ => new HttpResponseMessage(HttpStatusCode.Forbidden);
        await Owner().TurnMapOnAsync(Token);

        using var none = await Http(s_launch).GetAsync(Tile, Token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, none.StatusCode);
        Assert.NotNull(none.Headers.RetryAfter);
        Assert.Equal(MapProblem.Refused, (await Owner().GetMapAsync(Token)).Problem);
    }
}
