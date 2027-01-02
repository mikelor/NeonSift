using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NeonSift.Client;
using NeonSift.Contracts;
using Microsoft.Extensions.DependencyInjection;
using NeonSift.Engine.Data;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

public sealed class ApiTests : IAsyncDisposable
{
    private readonly EngineFactory _factory = new();
    private readonly TempFolder _photos = new("neonsift-photos");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        // Asynchronously: the catalog closes its writer before the scratch folder is deleted.
        await _factory.DisposeAsync();
        _photos.Dispose();
    }

    [Fact]
    public async Task A_folder_added_through_the_api_is_scanned_and_reported_over_the_event_stream()
    {
        for (var i = 0; i < 12; i++)
        {
            _photos.WriteFile($@"trip\{i:D2}.jpg", seed: i);
        }

        var client = _factory.CreateNeonSiftClient();
        Assert.Equal(new Idle(0, 0, 0), await client.GetIngestionStatusAsync(Token));

        var root = await client.AddRootAsync(_photos.Path, Token);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        IngestionStatus? last = null;
        await foreach (var status in client.WatchIngestionAsync(timeout.Token))
        {
            last = status;
            if (status is Idle { Assets: 12 })
            {
                break;
            }
        }

        Assert.Equal(new Idle(12, 0, 0, Changes: 1), last);
        Assert.True(root.IsOnline);

        var roots = await client.GetRootsAsync(Token);
        Assert.Equal(root with { Photos = 12 }, Assert.Single(roots));

        var volume = Assert.Single(await client.GetVolumesAsync(Token));
        Assert.Equal(root.VolumeId, volume.VolumeId);
        Assert.True(volume.IsOnline);
        Assert.StartsWith(volume.MountPath!, _photos.Path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Adds the scratch folder as a root and waits until the pipeline has been through it.</summary>
    private async Task<INeonSiftClient> ScanPhotosAsync(int expectedBrowsable)
    {
        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        await WaitForAsync(client, idle => idle.Browsable == expectedBrowsable);
        return client;
    }

    private static async Task WaitForAsync(INeonSiftClient client, Func<Idle, bool> done)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!(await client.GetIngestionStatusAsync(timeout.Token) is Idle idle && done(idle)))
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    [Fact]
    public async Task Scanned_photos_are_listed_newest_first_with_thumbnails_a_browser_can_fetch_and_cache()
    {
        TestImages.WriteJpeg(_photos.Combine("older.jpg"), TestImages.StoreWithOrientation(TestImages.Quadrants(600, 800), 8), TestImages.Exif(
            orientation: 8, model: "Snapper 3", dateTimeOriginal: "2025:01:02 03:04:05"));
        TestImages.WriteJpeg(_photos.Combine(@"a\newer.jpg"), TestImages.Quadrants(640, 480), TestImages.Exif(
            dateTimeOriginal: "2026:06:01 10:30:00", offsetTimeOriginal: "-07:00"));
        File.Copy(_photos.Combine(@"a\newer.jpg"), _photos.Combine("copy of newer.jpg"));
        _photos.WriteFile("broken.jpg", seed: 1);
        var client = await ScanPhotosAsync(expectedBrowsable: 3);

        var page = await client.GetAssetsAsync(cancellationToken: Token);

        Assert.Equal((4L, 0, 4), (page.Total, page.Skip, page.Items.Count));
        Assert.All(page.Items, asset => Assert.False(asset.IsSearchable));      // browsable, but nothing here embeds
        var broken = page.Items.Single(asset => asset.FileName == "broken.jpg");
        Assert.Equal(((string?)null, (string?)null, true), (broken.ThumbnailKey, broken.PreviewKey, broken.FailureReason!.StartsWith("thumbnail: cannot decode", StringComparison.Ordinal)));

        var photos = page.Items.Where(asset => asset.ThumbnailKey is not null).ToList();
        Assert.Equal(["copy of newer.jpg", "newer.jpg", "older.jpg"], photos.Select(asset => asset.FileName).Order());
        Assert.Equal("older.jpg", photos[^1].FileName);
        Assert.All(photos, asset => Assert.True(asset is { IsVolumeOnline: true, IsMissing: false }));

        var newer = photos.Single(asset => asset.FileName == "newer.jpg");
        var copy = photos.Single(asset => asset.FileName == "copy of newer.jpg");
        var older = photos[^1];
        Assert.Equal(newer.ThumbnailKey, copy.ThumbnailKey);
        Assert.Equal((new DateTime(2026, 6, 1, 10, 30, 0), DateTimeKind.Unspecified, -420), (newer.CapturedAt, newer.CapturedAt!.Value.Kind, newer.CapturedAtOffsetMinutes));
        Assert.Equal((new DateTime(2025, 1, 2, 3, 4, 5), DateTimeKind.Unspecified, null), (older.CapturedAt, older.CapturedAt!.Value.Kind, older.CapturedAtOffsetMinutes));
        Assert.Equal((600, 800, "Snapper 3"), (older.Width, older.Height, older.CameraModel));

        // Paging.
        var second = await client.GetAssetsAsync(skip: 1, take: 2, cancellationToken: Token);
        Assert.Equal(page.Items.Skip(1).Take(2).Select(asset => asset.AssetId), second.Items.Select(asset => asset.AssetId));

        // The identifiers of a stretch are those of the same places, with a filter and without,
        // and asking for more than the engine gives is asking for all there are.
        var raw = _factory.CreateClient();
        Task<AssetIdPage?> IdsAsync(string query) => raw.GetFromJsonAsync($"/api/v1/assets/ids?{query}", NeonSiftJsonContext.Default.AssetIdPage, Token);
        var ids = (await IdsAsync("skip=1&take=2"))!;
        Assert.Equal(second.Items.Select(asset => asset.AssetId), ids.Ids);
        Assert.Equal((4L, 1), (ids.Total, ids.Skip));
        var listed = page.Items.Select(asset => asset.AssetId).ToList();
        Assert.Equal(listed, (await IdsAsync("take=2147483647"))!.Ids);
        Assert.Empty((await IdsAsync("skip=40&take=10"))!.Ids);

        // From one photo to another: wherever the two are, whichever is named first, both included, and counted within.
        var between = await client.GetAssetIdsBetweenAsync(listed[3], listed[1], 0, 10, cancellationToken: Token);
        Assert.Equal(listed.Skip(1), between.Ids);
        Assert.Equal((3L, 0, (IReadOnlyList<long>?)null), (between.Total, between.Skip, between.NotListed));
        Assert.Equal([listed[3]], (await client.GetAssetIdsBetweenAsync(listed[1], listed[3], 2, 10, cancellationToken: Token)).Ids);
        Assert.Equal([listed[2]], (await client.GetAssetIdsBetweenAsync(listed[2], listed[2], 0, 10, cancellationToken: Token)).Ids);
        var gone = await client.GetAssetIdsBetweenAsync(listed[0], 987_654, 0, 10, cancellationToken: Token);
        Assert.Equal((0, 0L), (gone.Ids.Count, gone.Total));
        Assert.Equal([987_654L], gone.NotListed);

        var snapper = new PhotoFilter(Cameras: ["Snapper 3"]);
        var filtered = await client.GetAssetIdsBetweenAsync(older.AssetId, older.AssetId, 0, 10, snapper, Token);
        Assert.Equal((await client.GetAssetsAsync(filter: snapper, cancellationToken: Token)).Items.Select(asset => asset.AssetId), filtered.Ids);
        Assert.Equal([older.AssetId], filtered.Ids);
        Assert.Equal([newer.AssetId], (await client.GetAssetIdsBetweenAsync(older.AssetId, newer.AssetId, 0, 10, snapper, Token)).NotListed);     // not in that list

        // Photos by identifier: in the order asked, each once, and one the library does not hold is left out.
        var batch = await client.GetAssetsByIdAsync([older.AssetId, 987_654, newer.AssetId, older.AssetId], Token);
        Assert.Equal([older, newer], batch);
        Assert.Empty(await client.GetAssetsByIdAsync([], Token));

        // The revision says which list an answer is of. The same list gives the same one; a
        // photo that moves in it, as many as before, gives another, with a filter and without.
        var database = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<NeonSift.Engine.Data.CatalogDatabase>(_factory.Services);
        var everyCamera = new PhotoFilter(CapturedFrom: new DateOnly(2000, 1, 1));
        var (before, beforeFiltered) = (ids.Revision, (await client.GetAssetIdsBetweenAsync(listed[0], listed[3], 0, 10, everyCamera, Token)).Revision);
        Assert.NotEmpty(before);
        Assert.Equal(before, (await IdsAsync("take=1"))!.Revision);
        await database.WriteAsync(
            (connection, transaction) =>
            {
                using var command = connection.Command("UPDATE Assets SET CapturedAt = '2031-01-01T00:00:00.5000000' WHERE AssetId = @id;", transaction);
                command.With("@id", older.AssetId).ExecuteNonQuery();
            },
            Token);
        var after = (await IdsAsync("take=10"))!;
        Assert.Equal(older.AssetId, after.Ids[0]);                  // it moved to the front
        Assert.Equal(4L, after.Total);
        Assert.NotEqual(before, after.Revision);
        Assert.NotEqual(beforeFiltered, (await client.GetAssetIdsBetweenAsync(listed[0], listed[3], 0, 10, everyCamera, Token)).Revision);
        Assert.Equal(listed.Count, (await client.GetAssetIdsBetweenAsync(older.AssetId, listed[^2], 0, 10, cancellationToken: Token)).Ids.Count);     // from where it is now
        await database.WriteAsync(
            (connection, transaction) =>
            {
                using var command = connection.Command("UPDATE Assets SET CapturedAt = '2025-01-02T03:04:05' WHERE AssetId = @id;", transaction);
                command.With("@id", older.AssetId).ExecuteNonQuery();
            },
            Token);
        Assert.Equal(before, (await IdsAsync("take=1"))!.Revision);

        // No absolute path leaves the engine.
        var json = await _factory.CreateClient().GetStringAsync("/api/v1/assets", Token);
        Assert.DoesNotContain(Path.GetFileName(_photos.Path), json, StringComparison.OrdinalIgnoreCase);

        var http = _factory.CreateClient();
        using var response = await http.GetAsync($"/api/v1/thumbs/{older.ThumbnailKey}", Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal($"\"{older.ThumbnailKey}\"", response.Headers.ETag?.Tag);
        Assert.True(response.Headers.CacheControl is { Private: true, MaxAge.TotalDays: >= 365 });
        Assert.Contains("immutable", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);

        var thumbnail = _photos.Combine("fetched.bin");
        await File.WriteAllBytesAsync(thumbnail, await response.Content.ReadAsByteArrayAsync(Token), Token);
        var decoded = TestImages.Codec.Decode(thumbnail, "jpeg", int.MaxValue);
        Assert.Equal((288, 384), (decoded.Width, decoded.Height));
        TestImages.AssertUprightQuadrants(decoded.Pixels);

        using var preview = await http.GetAsync($"/api/v1/thumbs/{older.PreviewKey}", Token);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);

        // A browser that already has it is told so without the bytes.
        using var conditional = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/thumbs/{older.ThumbnailKey}");
        conditional.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        using var notModified = await http.SendAsync(conditional, Token);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);

        // Many requests for one key at once.
        var all = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => http.GetByteArrayAsync($"/api/v1/thumbs/{newer.ThumbnailKey}", Token)));
        Assert.All(all, bytes => Assert.Equal(all[0], bytes));
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("00000000000000000000000000000000_grid")]             // well formed, but no such content
    [InlineData("0123456789ABCDEF0123456789ABCDEF_grid")]
    [InlineData("0123456789abcdef0123456789abcdef_grid.jpg")]
    [InlineData("..%2F..%2Fcatalog.db")]
    [InlineData("..%5C..%5Ccatalog.db")]
    [InlineData("%2e%2e%2f%2e%2e%2fcatalog.db")]
    public async Task A_thumbnail_key_the_engine_did_not_hand_out_is_not_found(string key)
    {
        using var response = await _factory.CreateClient().GetAsync($"/api/v1/thumbs/{key}", Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_thumbnail_lost_from_the_cache_is_made_again_not_an_error()
    {
        TestImages.WriteJpeg(_photos.Combine("photo.jpg"), TestImages.Quadrants(640, 480));
        var client = await ScanPhotosAsync(expectedBrowsable: 1);
        var key = Assert.Single((await client.GetAssetsAsync(cancellationToken: Token)).Items).ThumbnailKey!;
        var http = _factory.CreateClient();
        var original = await http.GetByteArrayAsync($"/api/v1/thumbs/{key}", Token);

        Directory.Delete(Path.Combine(_factory.DataDirectory, "thumbs"), recursive: true);
        using var lost = await http.GetAsync($"/api/v1/thumbs/{key}", Token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, lost.StatusCode);
        Assert.NotNull(lost.Headers.RetryAfter);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        HttpResponseMessage again;
        while ((again = await http.GetAsync($"/api/v1/thumbs/{key}", timeout.Token)).StatusCode != HttpStatusCode.OK)
        {
            again.Dispose();
            await Task.Delay(50, timeout.Token);
        }

        using (again)
        {
            Assert.Equal(original, await again.Content.ReadAsByteArrayAsync(Token));
        }
    }

    [Fact]
    public async Task Photos_on_an_unplugged_volume_stay_listed_with_their_thumbnails_and_are_not_missing()
    {
        TestImages.WriteJpeg(_photos.Combine("photo.jpg"), TestImages.Quadrants(640, 480));
        var client = await ScanPhotosAsync(expectedBrowsable: 1);

        _factory.Probe.Online = false;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        AssetInfo asset;
        while ((asset = Assert.Single((await client.GetAssetsAsync(cancellationToken: timeout.Token)).Items)).IsVolumeOnline)
        {
            await Task.Delay(50, timeout.Token);
        }

        Assert.False(asset.IsMissing);
        Assert.False(Assert.Single(await client.GetVolumesAsync(Token)).IsOnline);
        Assert.False(Assert.Single(await client.GetRootsAsync(Token)).IsOnline);
        using var thumbnail = await _factory.CreateClient().GetAsync($"/api/v1/thumbs/{asset.ThumbnailKey}", Token);
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);

        // A scan while it is away changes nothing.
        await client.StartScanAsync(Token);
        await WaitForAsync(client, idle => idle is { Assets: 1, Browsable: 1 });
        Assert.False(Assert.Single((await client.GetAssetsAsync(cancellationToken: Token)).Items).IsMissing);

        _factory.Probe.Online = true;
        while (!Assert.Single((await client.GetAssetsAsync(cancellationToken: timeout.Token)).Items).IsVolumeOnline)
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    [Fact]
    public async Task A_photo_is_described_with_its_volume_folder_and_size_but_never_an_absolute_path()
    {
        var file = TestImages.WriteJpeg(_photos.Combine(@"2024\Trip\photo.jpg"), TestImages.Quadrants(640, 480));
        TestImages.WriteJpeg(_photos.Combine("other.jpg"), TestImages.Quadrants(320, 240));
        var client = await ScanPhotosAsync(expectedBrowsable: 2);
        var asset = (await client.GetAssetsAsync(cancellationToken: Token)).Items.Single(item => item.FileName == "photo.jpg");

        var detail = await client.GetAssetAsync(asset.AssetId, Token);

        Assert.NotNull(detail);
        Assert.Equal(asset, detail.Asset);
        Assert.Equal(new FileInfo(file).Length, detail.FileSizeBytes);
        Assert.EndsWith(@"2024\Trip", detail.Folder, StringComparison.Ordinal);
        Assert.False(Path.IsPathRooted(detail.Folder));
        Assert.Equal(Assert.Single(await client.GetVolumesAsync(Token)).Label, detail.VolumeLabel);

        Assert.Null(await client.GetAssetAsync(asset.AssetId + 1000, Token));
        Assert.Equal(2, Assert.Single(await client.GetRootsAsync(Token)).Photos);
    }

    [Fact]
    public async Task A_thumbnail_lost_while_its_volume_is_away_is_not_found_and_is_made_when_the_volume_returns()
    {
        TestImages.WriteJpeg(_photos.Combine("photo.jpg"), TestImages.Quadrants(640, 480));
        var client = await ScanPhotosAsync(expectedBrowsable: 1);
        var key = Assert.Single((await client.GetAssetsAsync(cancellationToken: Token)).Items).ThumbnailKey!;
        var http = _factory.CreateClient();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        _factory.Probe.Online = false;
        while (Assert.Single((await client.GetAssetsAsync(cancellationToken: timeout.Token)).Items).IsVolumeOnline)
        {
            await Task.Delay(50, timeout.Token);
        }

        Directory.Delete(Path.Combine(_factory.DataDirectory, "thumbs"), recursive: true);

        // Nothing can make it while the original is out of reach, so "come back shortly" would
        // never come true: every request, not only the first, is answered "not found".
        for (var i = 0; i < 3; i++)
        {
            using var lost = await http.GetAsync($"/api/v1/thumbs/{key}", Token);
            Assert.Equal(HttpStatusCode.NotFound, lost.StatusCode);
            Assert.Null(lost.Headers.RetryAfter);
        }

        _factory.Probe.Online = true;
        HttpResponseMessage again;
        while ((again = await http.GetAsync($"/api/v1/thumbs/{key}", timeout.Token)).StatusCode != HttpStatusCode.OK)
        {
            again.Dispose();
            await Task.Delay(50, timeout.Token);
        }

        again.Dispose();
    }

    [Fact]
    public async Task Paging_reaches_the_end_of_the_catalog_and_stops()
    {
        for (var i = 0; i < 7; i++)
        {
            _photos.WriteFile($"{i}.jpg", seed: i);
        }

        var client = _factory.CreateNeonSiftClient();
        await client.AddRootAsync(_photos.Path, Token);
        await WaitForAsync(client, idle => idle.Assets == 7);

        var all = await client.GetAssetsAsync(cancellationToken: Token);
        var last = await client.GetAssetsAsync(skip: 5, take: 5, cancellationToken: Token);
        var past = await client.GetAssetsAsync(skip: 50, take: 5, cancellationToken: Token);

        Assert.Equal(all.Items.Skip(5).Select(asset => asset.AssetId), last.Items.Select(asset => asset.AssetId));
        Assert.Equal((7L, 5), (last.Total, last.Skip));
        Assert.Equal((7L, 0), (past.Total, past.Items.Count));
    }

    [Fact]
    public async Task The_system_description_lists_the_formats_this_machine_decodes()
    {
        var info = await _factory.CreateNeonSiftClient().GetSystemInfoAsync(Token);

        Assert.Superset(new HashSet<string> { "jpeg", "png", "tiff" }, info.Decoders.ToHashSet());
        Assert.Equal(info.Decoders.Order(StringComparer.Ordinal), info.Decoders);
    }

    [Fact]
    public async Task Adding_the_same_folder_twice_returns_the_same_root()
    {
        var http = _factory.CreateClient();

        var first = await http.PostAsJsonAsync("/api/v1/roots", new AddRootRequest(_photos.Path), NeonSiftJsonContext.Default.AddRootRequest, Token);
        var second = await http.PostAsJsonAsync("/api/v1/roots", new AddRootRequest(_photos.Path.ToUpperInvariant() + @"\"), NeonSiftJsonContext.Default.AddRootRequest, Token);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(
            await first.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.RootInfo, Token),
            await second.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.RootInfo, Token));
    }

    [Theory]
    [InlineData("relative\\folder")]
    [InlineData(@"\\?\C:\Windows")]
    [InlineData(@"C:\this-folder-does-not-exist-neonsift")]
    public async Task A_bad_folder_is_refused_with_a_reason(string path)
    {
        var client = _factory.CreateNeonSiftClient();

        var ex = await Assert.ThrowsAsync<NeonSiftApiException>(() => client.AddRootAsync(path, Token));

        Assert.Equal("invalid_path", ex.Error.Code);
        Assert.Empty(await client.GetRootsAsync(Token));
    }

    [Fact]
    public async Task A_root_can_be_removed_once()
    {
        var client = _factory.CreateNeonSiftClient();
        var root = await client.AddRootAsync(_photos.Path, Token);

        Assert.True(await client.RemoveRootAsync(root.RootId, Token));
        Assert.False(await client.RemoveRootAsync(root.RootId, Token));
        Assert.Empty(await client.GetRootsAsync(Token));
    }

    [Fact]
    public async Task Scan_and_cancel_are_accepted_when_nothing_is_watched()
    {
        var client = _factory.CreateNeonSiftClient();

        await client.StartScanAsync(Token);
        await client.CancelScanAsync(Token);

        Assert.IsType<Idle>(await client.GetIngestionStatusAsync(Token));
    }

    [Fact]
    public async Task Scans_asked_for_during_a_run_are_answered_at_once_and_become_one_run_after_it()
    {
        void Write(string name, int width) => TestImages.WriteJpeg(_photos.Combine(name), TestImages.Quadrants(width, 240));

        for (var i = 0; i < 10; i++)
        {
            Write($"{i:D2}.jpg", 320 + i);
        }

        var hasher = new CountingHasher();
        _factory.Hasher = hasher;
        var client = await ScanPhotosAsync(expectedBrowsable: 10);
        Assert.Equal(10, hasher.Calls);

        // The next run finds one new photo and is held while it reads it.
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var letGo = new ManualResetEventSlim();
        hasher.BeforeHash = call =>
        {
            if (call == 11)
            {
                reading.TrySetResult();
                letGo.Wait(TimeSpan.FromMinutes(1));
            }
        };

        var ingestion = _factory.Services.GetRequiredService<IngestionService>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            Write("held.jpg", 400);
            await client.StartScanAsync(Token);
            await reading.Task.WaitAsync(timeout.Token);

            // "Processing" is said once the walk of the folders is over, so this run cannot see what changes next.
            while (await client.GetIngestionStatusAsync(timeout.Token) is not Processing)
            {
                await Task.Delay(50, timeout.Token);
            }

            Write("00.jpg", 500);
            File.Delete(_photos.Combine("01.jpg"));
            Write("new.jpg", 600);

            // Each is answered while the run is held, and none starts a second run beside it.
            for (var i = 0; i < 3; i++)
            {
                await client.StartScanAsync(timeout.Token);
            }

            Assert.IsType<Processing>(await client.GetIngestionStatusAsync(Token));
            Assert.Equal(11, hasher.Calls);
        }
        finally
        {
            letGo.Set();
        }

        while (ingestion.IsBusy)
        {
            await Task.Delay(50, timeout.Token);
        }

        // One run more: it found everything that changed. A second would have found it all unchanged.
        var last = ingestion.LastRun!;
        Assert.Equal((1, 1, 1, 9), (last.Added, last.Changed, last.Missing, last.Unchanged));

        // And nothing was read twice: the ten, the held one, the changed one and the new one.
        Assert.Equal(13, hasher.Calls);
        Assert.IsType<Idle>(await client.GetIngestionStatusAsync(Token));
    }

    [Fact]
    public async Task Status_json_carries_a_kind_discriminator_in_camel_case()
    {
        var json = await _factory.CreateClient().GetStringAsync("/api/v1/ingestion/status", Token);

        using var document = JsonDocument.Parse(json);
        Assert.Equal("idle", document.RootElement.GetProperty("kind").GetString());
        Assert.Equal(0, document.RootElement.GetProperty("assets").GetInt64());
    }

    [Fact]
    public void Every_status_case_round_trips_through_the_source_generated_context()
    {
        IngestionStatus[] cases =
        [
            new Idle(3, 2, 1),
            new Scanning("Photos", 42),
            new Processing(5, 4, 3, 2, 1.5, "qnn-htp"),
            new Paused("battery"),
            new Faulted("hash", "IOException"),
        ];

        foreach (var status in cases)
        {
            var json = JsonSerializer.Serialize(status, NeonSiftJsonContext.Default.IngestionStatus);
            Assert.Contains("\"kind\":", json, StringComparison.Ordinal);
            Assert.Equal(status, JsonSerializer.Deserialize(json, NeonSiftJsonContext.Default.IngestionStatus));
        }
    }
}
