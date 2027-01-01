using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Map;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>Photos by where they were taken (F2.4, #240): in areas, in groups on a map, and counted when they have no position.</summary>
public sealed class PhotoPlacesTests : IAsyncDisposable
{
    private static readonly Guid s_volume = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly TempFolder _data = new("neonsift-places");
    private readonly CatalogDatabase _database;
    private int _added;

    public PhotoPlacesTests() => _database = new(new CatalogOptions(_data.Path), NullLogger<CatalogDatabase>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        _data.Dispose();
    }

    private sealed record Photo(double? Latitude, double? Longitude, string Type = "jpeg", long? Behind = null, string? Model = null);

    private async Task<long[]> AddAsync(params Photo[] photos) => await AddAsync(_database, () => ++_added, photos);

    /// <summary>Each photo is newer than the one before it.</summary>
    private static Task<long[]> AddAsync(CatalogDatabase database, Func<int> next, IReadOnlyList<Photo> photos) => database.WriteAsync(
        (connection, transaction) =>
        {
            using var volume = connection.Command("INSERT OR IGNORE INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES (@id, 'A', 0, '2024-01-01T00:00:00.0000000Z');", transaction);
            volume.With("@id", s_volume.ToDbText()).ExecuteNonQuery();
            return photos.Select(photo =>
            {
                var number = next();
                using var insert = connection.Command(
                    """
                    INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash, CapturedAt, CameraModel, Latitude, Longitude, PairedWith)
                    VALUES (@volume, @path, 1, 'then', @type, 2, '2020-06-15T12:00:00.0000000Z', @hash, @taken, @model, @latitude, @longitude, @behind) RETURNING AssetId;
                    """, transaction);
                return (long)insert.With("@volume", s_volume.ToDbText()).With("@path", $"{number:D6}.jpg").With("@type", photo.Type).With("@hash", Hash(number))
                    .With("@taken", new DateTime(2024, 1, 1).AddMinutes(number).ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))
                    .With("@model", photo.Model).With("@latitude", photo.Latitude).With("@longitude", photo.Longitude).With("@behind", photo.Behind).ExecuteScalar()!;
            }).ToArray();
        },
        Token);

    private static byte[] Hash(int number) => [.. BitConverter.GetBytes(number), .. new byte[12]];

    private (PlaceGroupLists Groups, FilteredLists Lists) Engine()
    {
        var places = new PhotoPlaces(_database);
        var lists = new FilteredLists(_database, places);
        return (new PlaceGroupLists(_database, lists, places), lists);
    }

    private static MapGroups Ask(PlaceGroupLists groups, MapView view)
    {
        var (answer, problem) = groups.Get(view);
        Assert.Null(problem);
        return answer!;
    }

    private long[] List(FilteredLists lists, PhotoFilter filter)
    {
        var asked = PhotoFilterRules.Normalize(filter);
        Assert.Null(PhotoFilterRules.Problem(asked));
        return _database.Read(connection => lists.All(connection, asked));
    }

    /// <summary>Crowds at a few places, two of them on the date line, and some photos anywhere, at the poles and with no position.</summary>
    private static Photo[] Scattered(int count)
    {
        var random = new Random(7);
        (double Latitude, double Longitude)[] homes = [(48.1, 11.6), (48.4, 11.9), (-17, 179.98), (-17.1, -179.97), (51.5, 0), (0, 32), (-90, 10), (88, -40)];
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            var model = random.Next(3) == 0 ? "Canon EOS R5" : null;
            if (random.Next(10) == 0)
            {
                return new Photo(null, null, Model: model);
            }

            var (latitude, longitude) = random.Next(5) == 0
                ? ((random.NextDouble() * 180) - 90, (random.NextDouble() * 360) - 180)
                : homes[random.Next(homes.Length)];
            latitude = Math.Clamp(latitude + (random.NextDouble() * 0.2) - 0.1, -90, 90);
            longitude = longitude + (random.NextDouble() * 0.2) - 0.1;
            return new Photo(latitude, longitude > 180 ? longitude - 360 : longitude < -180 ? longitude + 360 : longitude, Model: model);
        })];
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(48.0, null, false)]
    [InlineData(null, 11.0, false)]
    [InlineData(0.0, 0.0, false)]
    [InlineData(-0.0001, 0.0, false)]
    [InlineData(0.0004, -0.0009, false)]
    [InlineData(0.0, 32.5, true)]         // Uganda, on the equator
    [InlineData(51.4779, 0.0, true)]      // Greenwich
    [InlineData(0.002, 0.0, true)]
    [InlineData(90.0, 180.0, true)]
    [InlineData(-90.0, -180.0, true)]
    [InlineData(90.1, 10.0, false)]
    [InlineData(10.0, -180.1, false)]
    [InlineData(double.NaN, 10.0, false)]
    [InlineData(10.0, double.PositiveInfinity, false)]
    public void What_a_camera_writes_for_want_of_a_position_is_none(double? latitude, double? longitude, bool real) =>
        Assert.Equal(real, PhotoPlaces.Real(latitude, longitude) is not null);

    [Fact]
    public async Task Photos_with_no_real_position_are_on_no_map_and_are_counted()
    {
        await AddAsync(new Photo(48, 11), new Photo(0, 0), new Photo(null, null), new Photo(91, 11), new Photo(null, 11, Model: "Canon EOS R5"), new Photo(0, 20));
        var (groups, lists) = Engine();

        var world = Ask(groups, new(MapArea.World, 1));
        Assert.Equal((2, 4), (world.Placed, world.Unplaced));
        Assert.Equal(2, world.Groups.Sum(group => group.Count));
        Assert.Equal(2, List(lists, new(Area: MapArea.World)).Length);

        // Of the photos that pass the filters, not of the library.
        var camera = Ask(groups, new(MapArea.World, 1, new(Cameras: ["Canon EOS R5"])));
        Assert.Equal((0, 1, 0), (camera.Placed, camera.Unplaced, camera.Groups.Count));
    }

    [Fact]
    public async Task A_pair_is_one_photo_at_the_position_of_whichever_file_has_one()
    {
        var shown = await AddAsync(new Photo(null, null), new Photo(10, 10), new Photo(0, 0), new Photo(null, null));
        await AddAsync(
            new Photo(48, 11, "raw:cr3", shown[0]),
            new Photo(50, 50, "raw:cr3", shown[1]),
            new Photo(0, 0, "raw:cr3", shown[2]), new Photo(-30, 20, "raw:nef", shown[2]),
            new Photo(null, null, "raw:cr3", shown[3]));
        var (groups, lists) = Engine();

        var world = Ask(groups, new(MapArea.World, 1, PerTile: 8));
        Assert.Equal((3, 1), (world.Placed, world.Unplaced));
        Assert.Equal(shown[..3], world.Groups.Select(group => group.Cover).Order());
        Assert.All(world.Groups, group => Assert.Equal(1, group.Count));
        Assert.Equal([shown[0]], List(lists, new(Area: new(10, 47, 12, 49))));
        Assert.Equal([shown[1]], List(lists, new(Area: new(9, 9, 11, 11))));
        Assert.Empty(List(lists, new(Area: new(49, 49, 51, 51))));
    }

    [Fact]
    public async Task An_area_holds_its_edges_and_goes_across_the_date_line_and_to_the_poles()
    {
        var ids = await AddAsync(new Photo(10, 20), new Photo(12, 24), new Photo(-17, 179), new Photo(-17, -179), new Photo(-17, 180), new Photo(-17, -180), new Photo(-90, 50), new Photo(89, 50));
        var (_, lists) = Engine();
        void Holds(MapArea area, params int[] photos) => Assert.Equal(photos.Select(i => ids[i]).OrderDescending(), List(lists, new(Area: area)));

        Holds(new(20, 10, 24, 12), 0, 1);
        Holds(new(20.0001, 10, 24, 12), 1);
        Holds(new(20, 10, 20, 10), 0);
        Holds(new(178, -20, -178, -10), 2, 3, 4, 5);
        Holds(new(178, -20, 182, -10), 2, 3, 4, 5);             // as a map that was dragged over it says it
        Holds(new(178 - 720, -20, 182 - 720, -10), 2, 3, 4, 5);
        Holds(new(178, -20, 180, -10), 2, 4, 5);
        Holds(new(-180, -20, -178, -10), 3, 4, 5);
        Holds(new(-170, -20, 170, -10));                        // the long way around
        Holds(new(40, -MapArea.MaxLatitude, 60, MapArea.MaxLatitude), 6, 7);     // the map's own edge is where they are drawn
        Holds(new(40, -85, 60, 85));
        Holds(new(-500, -90, 500, 90), 0, 1, 2, 3, 4, 5, 6, 7);
        Assert.NotNull(PhotoFilterRules.Problem(new PhotoFilter(Area: new(0, 10, 10, 0))));
        Assert.NotNull(PhotoFilterRules.Problem(PhotoFilterRules.Normalize(new PhotoFilter(Area: new(double.NaN, 0, 10, 10)))));
        Assert.NotNull(PhotoFilterRules.Problem(PhotoFilterRules.Normalize(new PhotoFilter(Area: new(0, 0, double.PositiveInfinity, 10)))));
    }

    [Fact]
    public async Task Every_photo_with_a_position_is_in_one_group_and_opening_a_group_gives_the_photos_it_counted()
    {
        var photos = Scattered(3000);
        await AddAsync(photos);
        var (groups, lists) = Engine();
        foreach (var filter in new[] { PhotoFilter.None, new PhotoFilter(Cameras: ["Canon EOS R5"]), new PhotoFilter(Area: new(170, -30, -170, 60)) })
        {
            var passing = List(lists, filter);
            for (var zoom = 0; zoom <= 5; zoom++)
            {
                foreach (var perTile in new[] { 1, 2, 3, 4 })
                {
                    var world = Ask(groups, new(MapArea.World, zoom, filter, PerTile: perTile));
                    Assert.Equal(passing.Length, world.Placed + world.Unplaced);
                    var seen = new HashSet<long>();
                    foreach (var group in world.Groups)
                    {
                        var opened = List(lists, filter with { Group = group.Id });
                        Assert.Equal(group.Count, opened.Length);
                        Assert.Equal(opened[0], group.Cover);           // the newest
                        Assert.NotNull(group.CoverKey);
                        Assert.All(opened, id => Assert.True(seen.Add(id)));
                        Assert.Subset(List(lists, filter with { Area = filter.Area is null ? group.Area : null }).ToHashSet(), opened.ToHashSet());
                        Assert.InRange(group.Longitude, -180, 180);
                    }

                    Assert.Equal(world.Placed, seen.Count);
                }
            }
        }
    }

    [Fact]
    public async Task A_group_is_the_same_one_wherever_the_map_is_dragged_and_markers_keep_their_distance()
    {
        await AddAsync(Scattered(3000));
        var (groups, _) = Engine();
        const int zoom = 5;
        var world = Ask(groups, new(MapArea.World, zoom)).Groups.ToDictionary(group => group.Id);
        static string Text(MapGroup group) => group.ToString();

        var random = new Random(1);
        var found = 0;
        for (var i = 0; i < 300; i++)
        {
            var (west, south) = ((random.NextDouble() * 1000) - 500, (random.NextDouble() * 150) - 85);
            var area = new MapArea(west, south, west + 25, south + 15);
            var view = Ask(groups, new(area, zoom)).Groups;
            Assert.All(view, group => Assert.Equal(Text(world[group.Id]), Text(group)));
            found += view.Count;

            // None that is drawn within the view is missing from it.
            var inside = PhotoFilterRules.Normalize(area);
            Assert.Subset(view.Select(group => group.Id).ToHashSet(), world.Values.Where(group => Place.At(group.Latitude, group.Longitude).IsIn(inside)).Select(group => group.Id).ToHashSet());
        }

        Assert.True(found > 300);
        var cell = 1.0 / (3 << zoom);
        var markers = world.Values.Select(group => Place.At(group.Latitude, group.Longitude)).ToArray();
        foreach (var (a, b) in markers.SelectMany((a, i) => markers.Skip(i + 1).Select(b => (a, b))))
        {
            var across = Math.Abs(a.X - b.X);
            Assert.False(Math.Min(across, 1 - across) < 0.799 * cell && Math.Abs(a.Y - b.Y) < 0.799 * cell);
        }
    }

    [Fact]
    public async Task Photos_on_both_sides_of_the_date_line_are_one_group()
    {
        var ids = await AddAsync(new Photo(-17, 179.99), new Photo(-17.01, 179.98), new Photo(-17, -179.99));
        var (groups, lists) = Engine();
        foreach (var view in new MapArea[] { new(170, -30, 190, 0), new(-190, -30, -170, 0), new(175, -30, -175, 0), new(-179.9, -30, -160, 0), MapArea.World })
        {
            var group = Assert.Single(Ask(groups, new(view, 4)).Groups);
            Assert.Equal((3, ids[2]), (group.Count, group.Cover));
            Assert.Equal(new MapArea(179.98, -17.01, -179.99, -17), group.Area);
            Assert.Equal(ids.Reverse(), List(lists, new(Group: group.Id)));
            Assert.Equal(ids.Reverse(), List(lists, new(Area: group.Area)));
        }
    }

    [Fact]
    public async Task The_map_follows_the_catalog_when_it_changes()
    {
        var ids = await AddAsync(new Photo(48, 11), new Photo(null, null));
        var (groups, lists) = Engine();
        var view = new MapView(MapArea.World, 2);
        Assert.Equal((1, 1), (Ask(groups, view).Placed, Ask(groups, view).Unplaced));

        await _database.WriteAsync((connection, transaction) =>
            connection.Command($"UPDATE Assets SET Latitude = 48, Longitude = 11 WHERE AssetId = {ids[1]};", transaction).ExecuteNonQuery(), Token);
        var group = Assert.Single(Ask(groups, view).Groups);
        Assert.Equal((2, ids[1]), (group.Count, group.Cover));
        Assert.Equal(2, List(lists, new(Group: group.Id)).Length);

        await _database.WriteAsync((connection, transaction) => connection.Command("DELETE FROM Assets;", transaction).ExecuteNonQuery(), Token);
        Assert.Empty(Ask(groups, view).Groups);
    }

    [Fact]
    public async Task Opening_group_after_group_keeps_the_lists_of_other_screens()
    {
        await AddAsync(Scattered(200));
        var (_, lists) = Engine();
        PhotoFilter[] screens = [new(Cameras: ["Canon EOS R5"]), new([s_volume]), new(FileTypes: ["jpeg"])];
        var kept = screens.Select(filter => List(lists, filter)).ToArray();
        for (var column = 0; column < 10; column++)
        {
            List(lists, new(Group: $"48.{column}.20"));
        }

        Assert.All(screens.Zip(kept), pair => Assert.Same(pair.Second, List(lists, pair.First)));
        var group = new PhotoFilter(Group: "48.9.20");
        Assert.Same(List(lists, group), List(lists, group));
    }

    [Fact]
    public async Task A_search_is_shown_by_its_hits_and_each_group_says_which_it_holds()
    {
        var ids = await AddAsync(new Photo(48, 11), new Photo(48, 11), new Photo(-30, 20), new Photo(null, null), new Photo(48, 11), new Photo(48, 11, Model: "Canon EOS R5"));
        var (groups, _) = Engine();

        // Best first, which is not newest first; one twice, and one the library does not have.
        long[] hits = [ids[1], ids[2], ids[3], ids[0], ids[5], ids[1], 9999];
        var found = Ask(groups, new(MapArea.World, 2, Photos: hits));
        Assert.Equal((4, 1), (found.Placed, found.Unplaced));
        Assert.Equal([3, 1], found.Groups.Select(group => group.Count));
        Assert.Equal([ids[1], ids[0], ids[5]], found.Groups[0].Photos!);
        Assert.Equal(ids[1], found.Groups[0].Cover);
        Assert.Equal([ids[2]], found.Groups[1].Photos!);

        var filtered = Ask(groups, new(MapArea.World, 2, new(Cameras: ["Canon EOS R5"]), hits));
        Assert.Equal([ids[5]], Assert.Single(filtered.Groups).Photos!);
        Assert.Empty(Ask(groups, new(MapArea.World, 2, Photos: [])).Groups);
        Assert.Null(Ask(groups, new(MapArea.World, 2)).Groups[0].Photos);
    }

    [Fact]
    public void A_view_that_is_none_is_refused_and_so_is_more_than_a_screen_can_hold()
    {
        var (groups, _) = Engine();
        foreach (var view in new MapView[]
        {
            new(null!, 3), new(MapArea.World, -1), new(MapArea.World, 23), new(MapArea.World, 3, PerTile: 0), new(MapArea.World, 3, PerTile: 9),
            new(new(0, 10, 10, 0), 3), new(new(double.NaN, 0, 1, 1), 3), new(MapArea.World, 3, new(Folder: "2024")), new(MapArea.World, 3, new(Group: "here")),
            new(MapArea.World, 3, Photos: new long[MapView.MaxPhotos + 1]), new(MapArea.World, 12),
        })
        {
            Assert.False(string.IsNullOrEmpty(groups.Get(view).Problem), view.ToString());
        }

        // A large screen at the closest zoom, and the world at the farthest.
        Assert.Null(groups.Get(new(new(11, 48, 11 + (360.0 * 20 / (1 << 22)), 48.001), 22)).Problem);
        Assert.Null(groups.Get(new(new(-400, -90, 400, 90), 0)).Problem);
    }

    [Theory]
    [InlineData("48.17.22", true)]
    [InlineData("48.17.22.18.22", true)]
    [InlineData("48.0.0.47.47", true)]
    [InlineData("48.48.0", false)]
    [InlineData("48.0.48", false)]
    [InlineData("48.17", false)]
    [InlineData("48.17.22.18", false)]
    [InlineData("48", false)]
    [InlineData("", false)]
    [InlineData("0.0.0", false)]
    [InlineData("48.-1.0", false)]
    [InlineData("48. 1.0", false)]
    [InlineData("33554432.33554431.33554431", true)]
    [InlineData("33554433.0.0", false)]
    [InlineData("99999999999999999999.0.0", false)]
    [InlineData("9.0.0.1.0.2.0.3.0.4.0.5.0.6.0.7.0.8.0", true)]
    [InlineData("9.0.0.1.0.2.0.3.0.4.0.5.0.6.0.7.0.8.0.0.1", false)]
    public void Only_what_a_group_is_called_names_one(string id, bool isGroup) => Assert.Equal(isGroup, GroupCells.Parse(id) is not null);

    /// <summary>Through HTTP and the client the screens use, for the library and a paired device alike.</summary>
    [Fact]
    public async Task The_grid_a_search_and_the_map_show_the_same_photos_of_an_area_and_of_a_group()
    {
        await using var factory = new EngineFactory();
        var client = factory.CreateNeonSiftClient();
        var database = factory.Services.GetRequiredService<CatalogDatabase>();
        var number = 0;
        var ids = await AddAsync(database, () => ++number, [new(48, 11), new(48.001, 11.001), new(-30, 20), new(null, null), new(0, 0)]);
        await AddAsync(database, () => ++number, [new(48, 11.0005, "raw:cr3", ids[3])]);
        await database.WriteAsync((connection, transaction) =>
        {
            var model = EmbeddingStore.EnsureActiveModel(connection, transaction, new ModelIdentity("m", "1", 8, "files"));
            for (var i = 1; i <= 5; i++)
            {
                EmbeddingStore.Save(connection, transaction, Hash(i), model, [1, 0, 0, 0, 0, 0, 0, i / 10f]);
            }
        }, Token);

        var map = await client.GetMapGroupsAsync(new(new(0, 40, 20, 50), 5), Token);
        Assert.Equal((4, 1), (map.Placed, map.Unplaced));
        var group = Assert.Single(map.Groups);
        Assert.Equal((3, ids[3]), (group.Count, group.Cover));

        long[] expected = [ids[3], ids[1], ids[0]];
        foreach (var filter in new PhotoFilter[] { new(Group: group.Id), new(Area: group.Area), new([s_volume], FileTypes: ["jpeg"], Area: new(10.5, 47.123456789012345, 11.5, 49), Group: group.Id) })
        {
            var page = await client.GetAssetsAsync(filter: filter, cancellationToken: Token);
            Assert.Equal((3, true), (page.Total, page.ByPlace));
            Assert.Equal(expected, page.Items.Select(item => item.AssetId));
            Assert.Equal(expected, (await client.GetAssetIdsBetweenAsync(ids[3], ids[0], 0, 10, filter, Token)).Ids);
            var alike = await client.SearchAsync(new(SimilarToAssetId: ids[2], Filter: filter), Token);
            Assert.Equal(expected.Order(), alike.Hits.Select(hit => hit.Asset.AssetId).Order());
        }

        Assert.Empty((await client.SearchAsync(new(SimilarToAssetId: ids[2], Filter: new(Area: new(100, 0, 110, 10))), Token)).Hits);

        // What is said of one photo agrees: the pair's position is the RAW's, and 0, 0 is none.
        var all = (await client.GetAssetsAsync(cancellationToken: Token)).Items.ToDictionary(item => item.AssetId);
        Assert.Equal((48, 11.0005), (all[ids[3]].Latitude, all[ids[3]].Longitude));
        Assert.Equal(((double?)null, (double?)null), (all[ids[4]].Latitude, all[ids[4]].Longitude));

        using var http = factory.CreateClient();
        foreach (var address in new[] { "west=1&south=2&east=3", "west=1&south=5&east=3&north=4", "group=here", "west=NaN&south=1&east=2&north=3", "west=x&south=1&east=2&north=3" })
        {
            using var refused = await http.GetAsync($"api/v1/assets?{address}", Token);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        var wrong = await Assert.ThrowsAsync<NeonSiftApiException>(() => client.GetMapGroupsAsync(new(MapArea.World, 20), Token));
        Assert.Equal("invalid_view", wrong.Error.Code);
        foreach (var (path, body) in new[]
        {
            ("map/groups", """{"zoom":3}"""), ("map/groups", """{"area":{"west":-10,"south":-10,"east":10,"north":10}}"""),
            ("map/groups", """{"area":{"west":-10,"south":-10,"east":10},"zoom":3}"""),
            ("map/groups", """{"area":{"west":-10,"south":-10,"east":10,"north":10},"zoom":3,"filter":{"area":{"west":1}}}"""),
            ("search", """{"similarToAssetId":1,"filter":{"area":{"west":-10,"south":-10,"east":10}}}"""),
        })
        {
            using var refused = await http.PostAsync($"api/v1/{path}", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Token);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        using var whole = await http.PostAsync("api/v1/map/groups", new StringContent("""{"area":{"west":-10,"south":-10,"east":10,"north":10},"zoom":3}""", System.Text.Encoding.UTF8, "application/json"), Token);
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);

        // A group of spaces is none, to the client as to the engine.
        Assert.Equal(5, (await client.GetAssetsAsync(filter: new(Group: " "), cancellationToken: Token)).Total);
        Assert.Equal(4, (await client.SearchAsync(new(SimilarToAssetId: ids[2], Filter: new(Group: " ")), Token)).Hits.Count);

        // An album's cover is a photo too, and has the pair's position.
        var album = await client.CreateAlbumAsync("Trip", Token);
        await client.AddToAlbumAsync(album.AlbumId, [ids[3]], Token);
        var cover = Assert.Single(await client.GetAlbumsAsync(Token)).Cover!;
        Assert.Equal((48, 11.0005), (cover.Latitude, cover.Longitude));
    }

    private sealed class Answering(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
    }

    private static NeonSiftHttpClient Older(HttpStatusCode status, string body) => new(new HttpClient(new Answering(status, body)) { BaseAddress = new("http://engine/") });

    [Fact]
    public async Task An_engine_that_does_not_know_areas_is_noticed_and_not_taken_at_its_word()
    {
        // What one from before areas answers: every photo, and no word of having left anything out.
        var client = Older(HttpStatusCode.OK, """{"items":[],"hits":[],"ids":[],"model":"m","total":70000,"skip":0,"searched":0,"elapsedMs":1}""");
        foreach (var filter in new PhotoFilter[] { new(Area: MapArea.World), new(Group: "48.1.1") })
        {
            foreach (var ask in new Func<Task>[]
            {
                () => client.GetAssetsAsync(filter: filter, cancellationToken: Token),
                () => client.GetAssetIdsBetweenAsync(1, 2, 0, 10, filter, Token),
                () => client.SearchAsync(new("dog", Filter: filter), Token),
            })
            {
                var said = await Assert.ThrowsAsync<NeonSiftApiException>(ask);
                Assert.Equal("engine_too_old", said.Error.Code);
            }
        }

        Assert.Equal(70000, (await client.GetAssetsAsync(filter: new([s_volume]), cancellationToken: Token)).Total);
        await client.SearchAsync(new("dog"), Token);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.Forbidden)]       // to a paired device, by an engine that does not know the address
    public async Task An_engine_from_before_the_map_is_said_to_be_too_old(HttpStatusCode status) =>
        Assert.Equal("engine_too_old", (await Assert.ThrowsAsync<NeonSiftApiException>(() => Older(status, "").GetMapGroupsAsync(new(MapArea.World, 1), Token))).Error.Code);
}
