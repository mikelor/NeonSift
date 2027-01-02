using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Search;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>Filters against a catalog: what they let through, in which order, and that a search means the same by them.</summary>
public sealed class PhotoFilterTests : IDisposable
{
    private static readonly Guid s_volumeA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid s_volumeB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly TempFolder _data = new("neonsift-filters");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _data.Dispose();

    private CatalogDatabase Open() => new(new CatalogOptions(_data.Path), NullLogger<CatalogDatabase>.Instance);

    private sealed record Row(Guid Volume, string Path, string Type = "jpeg", string? Make = null, string? Model = null, string? Taken = null, long Id = 0);

    private static byte[] Hash(int seed) => [.. Enumerable.Range(0, 16).Select(i => (byte)((seed >> (i % 4 * 8)) + i))];

    /// <summary>Adds photos that are searchable, each with a vector of its own.</summary>
    private static Task<List<Row>> AddAsync(CatalogDatabase database, IReadOnlyList<Row> rows) => database.WriteAsync(
        (connection, transaction) =>
        {
            var model = EmbeddingStore.EnsureActiveModel(connection, transaction, new ModelIdentity("m", "1", 8, "files"));
            using var volumes = connection.Command(
                "INSERT OR IGNORE INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES (@a, 'A', 0, 'now'), (@b, 'B', 0, 'now');", transaction);
            volumes.With("@a", s_volumeA.ToDbText()).With("@b", s_volumeB.ToDbText()).ExecuteNonQuery();

            var added = new List<Row>();
            foreach (var row in rows)
            {
                using var insert = connection.Command(
                    """
                    INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash, CapturedAt, CameraMake, CameraModel)
                    VALUES (@volume, @path, 1, 'then', @type, 2, '2020-06-15T12:00:00.0000000Z', @hash, @taken, @make, @model) RETURNING AssetId;
                    """,
                    transaction);
                var id = (long)insert.With("@volume", row.Volume.ToDbText()).With("@path", row.Path).With("@type", row.Type).With("@hash", Hash(added.Count + 1))
                    .With("@taken", row.Taken).With("@make", row.Make).With("@model", row.Model).ExecuteScalar()!;
                var vector = new float[8];
                vector[added.Count % 8] = 1;
                EmbeddingStore.Save(connection, transaction, Hash(added.Count + 1), model, vector);
                added.Add(row with { Id = id });
            }

            return added;
        },
        Token);

    private static bool Passes(Row row, PhotoFilter filter)
    {
        var day = row.Taken is null ? (DateOnly?)null : DateOnly.ParseExact(row.Taken[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return (filter.Volumes.Count == 0 || filter.Volumes.Contains(row.Volume))
            && (filter.Folder is null || row.Path.StartsWith(filter.Folder + "\\", StringComparison.Ordinal))
            && (filter.Cameras.Count == 0 || (row.Model is not null && filter.Cameras.Contains(row.Model)))
            && (filter.FileTypes.Count == 0 || filter.FileTypes.Contains(row.Type) || (filter.FileTypes.Contains("raw") && row.Type.StartsWith("raw:", StringComparison.Ordinal)))
            && (filter.CapturedFrom is null || day >= filter.CapturedFrom)
            && (filter.CapturedTo is null || day <= filter.CapturedTo);
    }

    [Fact]
    public async Task Browsing_and_searching_let_through_the_same_photos_for_every_mix_of_filters()
    {
        await using var database = Open();
        var random = new Random(11);
        string[] folders = ["", "2024\\", "2024\\Trip\\", "2024\\Trip\\Day 1\\", "2024\\Trip and more\\", "2024\\100%_raw\\", "2023\\Üí 🏖\\"];
        string[] types = ["jpeg", "heif", "raw:cr3", "raw:nef"];
        string?[] cameras = ["Canon EOS R5", "iPhone 15 Pro", null];
        var photos = await AddAsync(database, [.. Enumerable.Range(0, 600).Select(i => new Row(
            random.Next(3) == 0 ? s_volumeB : s_volumeA,
            $"{folders[random.Next(folders.Length)]}{i:D4}.jpg",
            types[random.Next(types.Length)],
            Model: cameras[random.Next(cameras.Length)],
            Taken: random.Next(10) == 0 ? null : new DateTime(2023, 11, 1).AddMinutes(random.Next(200_000)).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)))]);

        using var index = new SearchIndex(database, new ManualClock(), NullLogger<SearchIndex>.Instance);
        var snapshot = await index.GetAsync(Token);

        var someFound = 0;
        for (var round = 0; round < 400; round++)
        {
            T? Maybe<T>(T value) where T : class => random.Next(2) == 0 ? value : null;
            string[] Some(params string[] from) => [.. from.Where(_ => random.Next(3) == 0)];      // none of them as often as not, sometimes several
            Guid[] on = random.Next(4) switch { 0 => [s_volumeA], 1 => [s_volumeB], 2 => [s_volumeA, s_volumeB], _ => [] };
            var from = random.Next(2) == 0 ? new DateOnly(2023, 11, 1).AddDays(random.Next(100)) : (DateOnly?)null;
            var filter = new PhotoFilter(
                on,
                on.Length != 1 ? null : Maybe(folders[1 + random.Next(folders.Length - 1)].TrimEnd('\\')),
                Some("Canon EOS R5", "iPhone 15 Pro", "Never seen"),
                Some(["raw", "png", .. types]),
                from,
                random.Next(2) == 0 ? (from ?? new DateOnly(2023, 11, 20)).AddDays(random.Next(60)) : null);

            var expected = photos.Where(row => Passes(row, filter))
                .OrderByDescending(row => row.Taken ?? "2020-06-15T12:00:00.0000000Z", StringComparer.Ordinal).ThenByDescending(row => row.Id)
                .Select(row => row.Id).ToArray();
            var browsed = database.Read(connection => AssetStore.ListFiltered(connection, filter));
            var searched = snapshot.Translate(filter) is { } scan ? snapshot.Scan(new float[8], photos.Count, scan) : [];

            Assert.Equal(expected, browsed);
            Assert.Equal(expected.Order(), searched.Select(hit => hit.AssetId).Order());
            someFound += expected.Length > 0 ? 1 : 0;
        }

        Assert.InRange(someFound, 200, 400);       // the mixes are not mostly empty ones
    }

    [Fact]
    public async Task A_day_includes_its_first_and_last_second_and_the_ends_of_the_calendar_are_allowed()
    {
        await using var database = Open();
        var photos = await AddAsync(database,
        [
            new Row(s_volumeA, "before.jpg", Taken: "2024-05-30T23:59:59"), new Row(s_volumeA, "first.jpg", Taken: "2024-05-31T00:00:00"),
            new Row(s_volumeA, "last.jpg", Taken: "2024-05-31T23:59:59"), new Row(s_volumeA, "after.jpg", Taken: "2024-06-01T00:00:00"),
            new Row(s_volumeA, "undated.jpg"),
        ]);
        long[] List(PhotoFilter filter) => database.Read(connection => AssetStore.ListFiltered(connection, filter));

        var day = new DateOnly(2024, 5, 31);
        Assert.Equal([photos[2].Id, photos[1].Id], List(new PhotoFilter(CapturedFrom: day, CapturedTo: day)));
        Assert.Equal(4, List(new PhotoFilter(CapturedFrom: DateOnly.MinValue, CapturedTo: DateOnly.MaxValue)).Length);   // all but the undated one
    }

    [Theory]
    [InlineData("Canon", "Canon EOS R5", "Canon EOS R5")]
    [InlineData("SONY", "Sony ILCE-7M4", "Sony ILCE-7M4")]
    [InlineData("Apple", "iPhone 15 Pro", "Apple iPhone 15 Pro")]
    [InlineData(null, "DMC-G9", "DMC-G9")]
    [InlineData("Scanner Co", null, "Scanner Co")]
    public async Task A_camera_is_named_as_the_viewer_names_it_and_the_name_finds_its_photos(string? make, string? model, string name)
    {
        await using var database = Open();
        var photos = await AddAsync(database, [new Row(s_volumeA, "a.jpg", Make: make, Model: model), new Row(s_volumeA, "b.heic", "heif")]);

        var choices = database.Read(AssetStore.ListFilterChoices);

        Assert.Equal([name], choices.Cameras);
        Assert.Equal(["heif", "jpeg"], choices.FileTypes);
        Assert.Equal([photos[0].Id], database.Read(connection => AssetStore.ListFiltered(connection, new PhotoFilter(Cameras: [name]))));
    }

    [Fact]
    public async Task Whatever_the_filter_nothing_is_sorted_and_the_cameras_name_comes_from_the_index()
    {
        // Sorting, and reading rows for the name, is what made a filtered page take hundreds of milliseconds
        // (design 5.2). It comes back if the camera's name here and in the index drift apart.
        await using var database = Open();
        var everything = new PhotoFilter([s_volumeA], "2024", ["R5", "R6"], ["raw", "jpeg"], new DateOnly(2024, 1, 1), new DateOnly(2024, 12, 31));
        foreach (var filter in (PhotoFilter[])[everything, new([s_volumeA]), new([s_volumeA, s_volumeB]), new([s_volumeA], "2024"), new(Cameras: ["R5"]), new(Cameras: ["R5", "R6"]), new(FileTypes: ["jpeg"])])
        {
            var operations = database.Read(connection =>
            {
                using var explain = AssetStore.FilteredCommand(connection, filter);
                explain.CommandText = "EXPLAIN " + explain.CommandText;
                using var reader = explain.ExecuteReader();
                var names = new List<string>();
                while (reader.Read())
                {
                    names.Add(reader.GetString(1));
                }

                return names;
            });

            Assert.DoesNotContain("SorterOpen", operations);
            Assert.DoesNotContain("Function", operations);     // the name worked out from the row, not read from the index
        }
    }

    [Fact]
    public async Task Folders_are_listed_one_level_at_a_time_for_one_volume()
    {
        await using var database = Open();
        await AddAsync(database,
        [
            new Row(s_volumeA, "top.jpg"), new Row(s_volumeA, @"Photos\2024\Trip\a.jpg"), new Row(s_volumeA, @"Photos\2024\Trip\b.jpg"),
            new Row(s_volumeA, @"Photos\2023\c.jpg"), new Row(s_volumeA, @"Photos\d.jpg"), new Row(s_volumeA, @"Photos 🏖\Lisboa\e.jpg"), new Row(s_volumeB, @"Other\f.jpg"),
        ]);
        List<string> Inside(Guid volume, string folder) => database.Read(connection => AssetStore.ListSubfolders(connection, volume, folder));

        Assert.Equal(["Photos", "Photos 🏖"], Inside(s_volumeA, ""));
        Assert.Equal(["2023", "2024"], Inside(s_volumeA, "Photos"));
        Assert.Equal(["Lisboa"], Inside(s_volumeA, "Photos 🏖"));
        Assert.Empty(Inside(s_volumeA, @"Photos\2024\Trip"));
        Assert.Empty(Inside(s_volumeA, @"Windows\System32"));
        Assert.Equal(["Other"], Inside(s_volumeB, ""));
    }

    [Fact]
    public async Task Pages_of_a_filtered_list_follow_the_catalog_when_it_changes()
    {
        await using var database = Open();
        var lists = new FilteredLists(database);
        var filter = new PhotoFilter(Cameras: ["R5"]);
        await AddAsync(database, [.. Enumerable.Range(0, 5).Select(i => new Row(s_volumeA, $"{i}.jpg", Model: "R5", Taken: $"2024-05-0{i + 1}T10:00:00"))]);
        (string[] Names, long Total) Page(int skip, int take)
        {
            var (rows, total) = database.Read(connection => lists.Page(connection, filter, skip, take));
            return ([.. rows.Select(row => row.RelativePath)], total);
        }

        Assert.Equal((["4.jpg", "3.jpg"], 5L), Page(0, 2), new PageComparer());
        Assert.Equal((["0.jpg"], 5L), Page(4, 100), new PageComparer());
        Assert.Equal(([], 5L), Page(50, 10), new PageComparer());

        await database.WriteAsync((connection, transaction) =>
        {
            using var delete = connection.Command("DELETE FROM Assets WHERE RelativePath = '4.jpg';", transaction);
            delete.ExecuteNonQuery();
        }, Token);

        Assert.Equal((["3.jpg", "2.jpg"], 4L), Page(0, 2), new PageComparer());
    }

    [Fact]
    public async Task Every_page_of_the_whole_library_is_the_same_from_whichever_end_it_is_read()
    {
        await using var database = Open();
        var lists = new FilteredLists(database);
        await AddAsync(database, [.. Enumerable.Range(0, 23).Select(i => new Row(s_volumeA, $"{i:D2}.jpg", Model: "R5", Taken: $"2024-05-{(i / 2) + 1:D2}T10:00:00"))]);

        void Check(int photos)
        {
            // Two photos were taken at each moment, so the order among equals has to hold too.
            var all = database.Read(connection => AssetStore.List(connection, 0, 1000)).Select(row => row.AssetId).ToArray();
            Assert.Equal(photos, all.Length);
            for (var skip = 0; skip <= photos + 3; skip++)
            {
                foreach (var take in (int[])[1, 5, 12, 100])
                {
                    var (rows, total) = database.Read(connection => lists.Page(connection, PhotoFilter.None, skip, take));
                    Assert.Equal(photos, total);
                    Assert.Equal(all.Skip(skip).Take(take), rows.Select(row => row.AssetId));
                }
            }
        }

        Check(23);

        // The number that is kept follows the catalog.
        await database.WriteAsync((connection, transaction) =>
        {
            using var delete = connection.Command("DELETE FROM Assets WHERE RelativePath IN ('22.jpg', '03.jpg');", transaction);
            delete.ExecuteNonQuery();
        }, Token);
        Check(21);
    }

    private sealed class PageComparer : IEqualityComparer<(string[] Names, long Total)>
    {
        public bool Equals((string[] Names, long Total) x, (string[] Names, long Total) y) => x.Total == y.Total && x.Names.SequenceEqual(y.Names);

        public int GetHashCode((string[] Names, long Total) page) => page.Total.GetHashCode();
    }

    [Fact]
    public void What_was_not_chosen_is_nothing_and_what_cannot_be_used_is_refused_with_a_reason()
    {
        Assert.Equal(PhotoFilter.None, PhotoFilterRules.Normalize(new PhotoFilter(Folder: @"\", Cameras: [" ", null!], FileTypes: [""])));
        Assert.Equal(@"a\b", PhotoFilterRules.Normalize(new PhotoFilter([s_volumeA], @"a\b\")).Folder);
        Assert.Equal(
            PhotoFilterRules.Normalize(new PhotoFilter([s_volumeA, s_volumeB], Cameras: ["b", "a"], FileTypes: ["jpeg", "raw"])),
            PhotoFilterRules.Normalize(new PhotoFilter([s_volumeB, s_volumeA, s_volumeB], Cameras: ["a", "b", "a"], FileTypes: ["raw", "jpeg"])));
        Assert.Null(PhotoFilterRules.Problem(PhotoFilter.None));
        Assert.NotNull(PhotoFilterRules.Problem(new PhotoFilter([s_volumeA, s_volumeB], "2024")));       // on which of the two?
        Assert.NotNull(PhotoFilterRules.Problem(new PhotoFilter(Cameras: [.. Enumerable.Range(0, 101).Select(i => $"Camera {i}")])));
        Assert.NotNull(PhotoFilterRules.Problem(new PhotoFilter(Folder: "2024")));
        Assert.NotNull(PhotoFilterRules.Problem(new PhotoFilter([s_volumeA], new string('x', 2001))));
        Assert.NotNull(PhotoFilterRules.Problem(new PhotoFilter(Cameras: [new string('x', 201)])));
        Assert.NotNull(PhotoFilterRules.Problem(new PhotoFilter(CapturedFrom: new DateOnly(2024, 2, 1), CapturedTo: new DateOnly(2024, 1, 1))));
    }
}

/// <summary>The same filters over HTTP, through the client the screens use.</summary>
public sealed class PhotoFilterApiTests : IAsyncDisposable
{
    private readonly EngineFactory _factory = new();
    private readonly TempFolder _photos = new("neonsift-photos");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        _photos.Dispose();
    }

    [Fact]
    public async Task A_filtered_page_has_its_own_total_and_every_part_of_the_filter_reaches_the_engine()
    {
        void Photo(string path, string model, string taken, int shade) => TestImages.WriteJpeg(
            _photos.Combine(path), TestImages.Quadrants(320 + shade, 240), TestImages.Exif(model: model, dateTimeOriginal: taken));
        Photo(@"R&D = 100%\one.jpg", "Snapper 3 + Ü", "2025:01:02 03:04:05", 0);
        Photo(@"R&D = 100%\two.jpg", "Snapper 3 + Ü", "2025:03:02 03:04:05", 8);
        Photo(@"R&D = 100%\other.jpg", "Snapper 4", "2025:01:03 03:04:05", 16);
        Photo(@"elsewhere\three.jpg", "Snapper 3 + Ü", "2025:01:04 03:04:05", 24);
        var client = _factory.CreateNeonSiftClient();
        var root = await client.AddRootAsync(_photos.Path, Token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (await client.GetIngestionStatusAsync(timeout.Token) is not Idle { Browsable: 4 })
        {
            await Task.Delay(50, timeout.Token);
        }

        var choices = await client.GetFilterChoicesAsync(Token);
        Assert.Equal((2, "jpeg"), (choices.Cameras.Count, Assert.Single(choices.FileTypes)));
        Assert.Equal(["elsewhere", "R&D = 100%"], await client.GetSubfoldersAsync(root.VolumeId, root.RelativePath, Token));

        var folder = root.RelativePath + @"\R&D = 100%";
        var camera = choices.Cameras.Single(name => name != "Snapper 4");
        async Task<string[]> NamesAsync(PhotoFilter filter)
        {
            var page = await client.GetAssetsAsync(filter: filter, cancellationToken: Token);
            Assert.Equal(page.Items.Count, page.Total);
            return [.. page.Items.Select(item => item.FileName)];
        }

        Assert.Equal(["two.jpg", "other.jpg", "one.jpg"], await NamesAsync(new PhotoFilter([root.VolumeId], folder)));
        Assert.Equal(["two.jpg", "one.jpg"], await NamesAsync(new PhotoFilter([root.VolumeId], folder, [camera])));
        Assert.Equal(["one.jpg"], await NamesAsync(new PhotoFilter([root.VolumeId], folder, [camera], ["jpeg"], new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 31))));
        Assert.Empty(await NamesAsync(new PhotoFilter(FileTypes: ["raw"])));
        Assert.Equal(["two.jpg", "three.jpg", "other.jpg", "one.jpg"], await NamesAsync(new PhotoFilter([root.VolumeId, Guid.NewGuid()], null, [camera, "Snapper 4"], ["raw", "jpeg"])));
        Assert.Empty(await NamesAsync(new PhotoFilter([root.VolumeId], new string('Ü', PhotoFilter.MaxFolderLength))));     // 12 KB of address, and still an answer

        var second = await client.GetAssetsAsync(1, 1, new PhotoFilter(Cameras: [camera]), Token);
        Assert.Equal((3L, 1, "three.jpg"), (second.Total, second.Skip, Assert.Single(second.Items).FileName));
        Assert.Equal(4, (await client.GetAssetsAsync(filter: PhotoFilter.None, cancellationToken: Token)).Total);
    }

    [Theory]
    [InlineData("assets?folder=2024")]
    [InlineData("assets?capturedFrom=2024-02-01&capturedTo=2024-01-01")]
    public async Task A_filter_that_cannot_be_used_is_refused_with_a_reason(string address)
    {
        using var response = await _factory.CreateClient().GetAsync("/api/v1/" + address, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_filter", (await response.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.ApiError, Token))!.Code);
    }

    [Theory]
    [InlineData("assets?volumeId=nonsense")]
    [InlineData("assets?capturedFrom=yesterday")]
    [InlineData("assets/folders")]
    public async Task What_is_not_a_filter_at_all_is_a_bad_request(string address)
    {
        using var response = await _factory.CreateClient().GetAsync("/api/v1/" + address, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
