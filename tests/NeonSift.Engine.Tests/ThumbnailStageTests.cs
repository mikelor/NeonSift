using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Media;
using NeonSift.Engine.Tests.Support;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Tests;

public sealed class ThumbnailStageTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Writes a real JPEG; a different size gives different content and so a different hash.</summary>
    private static string Photo(IngestionHarness harness, string relativePath, int width = 640, int height = 480, byte[]? exif = null) =>
        TestImages.WriteJpeg(harness.Photos.Combine(relativePath), TestImages.Quadrants(width, height), exif);

    [Fact]
    public async Task A_scan_leaves_every_file_browsable_or_failed_with_a_reason()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        Photo(harness, "plain.jpg");
        TestImages.WriteJpeg(harness.Photos.Combine(@"trip\turned.jpg"), TestImages.StoreWithOrientation(TestImages.Quadrants(600, 800), 6), TestImages.Exif(
            orientation: 6, make: "Acme", model: "Snapper 3", dateTimeOriginal: "2026:06:01 10:30:00", offsetTimeOriginal: "+02:00",
            gps: (47.5, -122.25)));
        harness.Photos.WriteFile("broken.jpg", seed: 7);

        var result = await harness.RunAsync(Token);

        Assert.Equal((3, 3, 2, 1), (result.Discovered, result.Hashed, result.Thumbnailed, result.Failed));
        Assert.Equal((2L, 1L, 0L), (harness.Counts().Browsable, harness.Counts().Failed, harness.Counts().Pending));

        var broken = harness.Asset("broken.jpg")!;
        Assert.Equal(PipelineState.Failed, broken.PipelineState);
        Assert.StartsWith(ThumbnailFailure.CannotDecode, broken.FailureReason, StringComparison.Ordinal);

        var turned = harness.Listing().Single(a => a.RelativePath.EndsWith("turned.jpg", StringComparison.Ordinal));
        Assert.Equal(PipelineState.Thumbnailed, turned.PipelineState);
        Assert.Equal((600, 800), (turned.Width, turned.Height));          // as displayed, after the quarter turn
        Assert.Equal(("2026-06-01T10:30:00", 120), (turned.CapturedAt, turned.CapturedAtOffsetMinutes));
        Assert.Equal(("Acme", "Snapper 3"), (turned.CameraMake, turned.CameraModel));
        Assert.Equal(47.5, turned.Latitude!.Value, 4);
        Assert.Equal(-122.25, turned.Longitude!.Value, 4);

        // Both sizes are cached, upright, and no larger than their limit.
        var grid = TestImages.Codec.Decode(harness.Thumbnails.PathFor(turned.ContentHash, ThumbnailSize.Grid), "jpeg", int.MaxValue);
        var preview = TestImages.Codec.Decode(harness.Thumbnails.PathFor(turned.ContentHash, ThumbnailSize.Preview), "jpeg", int.MaxValue);
        Assert.Equal((288, 384), (grid.Width, grid.Height));
        Assert.Equal((600, 800), (preview.Width, preview.Height));        // never enlarged
        TestImages.AssertUprightQuadrants(grid.Pixels);
        Assert.Equal(4, harness.CachedFiles().Length);
        Assert.DoesNotContain(harness.CachedFiles(), file => file.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Identical_files_share_one_decode_and_one_cached_thumbnail()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        var original = Photo(harness, @"a\photo.jpg", exif: TestImages.Exif(make: "Acme"));
        Directory.CreateDirectory(harness.Photos.Combine("b"));
        File.Copy(original, harness.Photos.Combine(@"b\copy.jpg"));
        await harness.RunAsync(Token);

        // A third copy arriving later needs no decode at all.
        File.Copy(original, harness.Photos.Combine(@"b\later.jpg"));
        harness.Codec.Reset();
        var later = await harness.RunAsync(Token);

        Assert.Equal((1, 0), (later.Thumbnailed, harness.Codec.Decodes));
        var listing = harness.Listing();
        Assert.Equal(3, listing.Count);
        Assert.All(listing, asset => Assert.Equal((PipelineState.Thumbnailed, "Acme", 640), (asset.PipelineState, asset.CameraMake, asset.Width)));
        Assert.Single(listing.Select(asset => ThumbnailCache.Key(asset.ContentHash, ThumbnailSize.Grid)).Distinct());
        Assert.Equal(2, harness.CachedFiles().Length);
    }

    [Fact]
    public async Task A_rescan_decodes_nothing_and_a_moved_file_keeps_its_thumbnail()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        Photo(harness, "one.jpg", 640, 480);
        Photo(harness, "two.jpg", 500, 400);
        harness.Photos.WriteFile("broken.jpg", seed: 3);
        await harness.RunAsync(Token);
        var id = harness.Asset("one.jpg")!.AssetId;

        Directory.CreateDirectory(harness.Photos.Combine("moved"));
        File.Move(harness.Photos.Combine("one.jpg"), harness.Photos.Combine(@"moved\renamed.jpg"));
        harness.Codec.Reset();
        var result = await harness.RunAsync(Token);

        // The file that cannot be decoded is not tried again either: it has not changed.
        Assert.Equal((0, 1, 0, 0), (harness.Codec.Decodes, result.Relinked, result.Thumbnailed, result.Failed));
        var moved = harness.Asset(@"moved\renamed.jpg")!;
        Assert.Equal((id, PipelineState.Thumbnailed), (moved.AssetId, moved.PipelineState));
        Assert.Equal(2, harness.Counts().Browsable);
    }

    [Fact]
    public async Task A_file_that_changes_is_decoded_again()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        harness.Photos.WriteFile("photo.jpg", seed: 3);
        await harness.RunAsync(Token);
        Assert.Equal(PipelineState.Failed, harness.Asset("photo.jpg")!.PipelineState);

        Photo(harness, "photo.jpg");
        File.SetLastWriteTimeUtc(harness.Photos.Combine("photo.jpg"), DateTime.UtcNow.AddMinutes(1));
        var result = await harness.RunAsync(Token);

        Assert.Equal((1, 1, 0), (result.Changed, result.Thumbnailed, result.Failed));
        Assert.Equal(PipelineState.Thumbnailed, harness.Asset("photo.jpg")!.PipelineState);
    }

    [Fact]
    public async Task An_interrupted_run_is_resumed_without_repeating_finished_thumbnails()
    {
        const int Total = 48;
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        for (var i = 0; i < Total; i++)
        {
            Photo(harness, $"{i:D2}.jpg", 160 + (i * 8), 120);
        }

        harness.Codec.BeforeDecode = call =>
        {
            if (call == 30)
            {
                harness.Service.CancelCurrentRun();
            }
        };

        var first = await harness.RunAsync(Token);
        Assert.True(first.Cancelled);
        var done = (int)harness.Counts().Browsable;
        Assert.InRange(done, 1, Total - 1);

        harness.Codec.BeforeDecode = null;
        harness.Codec.Reset();
        var second = await harness.RunAsync(Token);

        Assert.False(second.Cancelled);
        Assert.Equal(Total - done, second.Thumbnailed);
        Assert.Equal(Total - done, harness.Codec.Decodes);
        Assert.Equal(Total, harness.Counts().Browsable);
    }

    [Fact]
    public async Task A_volume_unplugged_while_decoding_leaves_nothing_failed_or_missing_and_resumes_on_return()
    {
        const int Total = 10;
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        for (var i = 0; i < Total; i++)
        {
            Photo(harness, $"{i:D2}.jpg", 320 + (i * 8), 240);
        }

        // From the fourth decode on, every read fails the way a pulled drive fails.
        harness.Codec.BeforeDecode = call =>
        {
            if (call >= 4)
            {
                harness.Probe.GoneAfterListing = true;
                throw new DirectoryNotFoundException("The device is not ready.");
            }
        };

        var unplugged = await harness.RunAsync(Token);

        Assert.Equal((0, 0), (unplugged.Failed, unplugged.Missing));
        var counts = harness.Counts();
        Assert.Equal((0L, 0L), (counts.Failed, counts.Missing));
        Assert.InRange(counts.Browsable, 1, Total - 1);

        harness.Codec.BeforeDecode = null;
        harness.Probe.GoneAfterListing = false;
        var back = await harness.RunAsync(Token);

        Assert.Equal(Total - counts.Browsable, back.Thumbnailed);
        Assert.Equal(Total, harness.Counts().Browsable);
    }

    [Fact]
    public async Task A_volume_unplugged_while_hashing_leaves_nothing_failed_or_missing()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        for (var i = 0; i < 8; i++)
        {
            harness.Photos.WriteFile($"{i}.jpg", seed: i);
        }

        harness.Hasher.BeforeHash = call =>
        {
            if (call >= 3)
            {
                harness.Probe.GoneAfterListing = true;
                throw new FileNotFoundException("The device is not ready.");
            }
        };

        var unplugged = await harness.RunAsync(Token);

        Assert.Equal((0, 0), (unplugged.Failed, unplugged.Missing));
        Assert.Equal((0L, 0L), (harness.Counts().Failed, harness.Counts().Missing));

        harness.Hasher.BeforeHash = null;
        harness.Probe.GoneAfterListing = false;
        await harness.RunAsync(Token);

        Assert.Equal(0, harness.Counts().Pending);
    }

    [Fact]
    public async Task Files_that_vanish_because_the_volume_went_away_during_the_walk_are_not_marked_missing()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        harness.Photos.WriteFile("a.jpg", seed: 1);
        harness.Photos.WriteFile(@"sub\b.jpg", seed: 2);
        await harness.RunAsync(Token);

        // An unplugged drive and an emptied folder look the same to a directory listing.
        File.Delete(harness.Photos.Combine("a.jpg"));
        Directory.Delete(harness.Photos.Combine("sub"), recursive: true);
        harness.Probe.GoneAfterListing = true;
        var unplugged = await harness.RunAsync(Token);

        Assert.Equal(0, unplugged.Missing);
        Assert.Equal(0, harness.Counts().Missing);

        // With the volume really there, the same listing does mean the files are gone.
        harness.Probe.GoneAfterListing = false;
        var present = await harness.RunAsync(Token);

        Assert.Equal(2, present.Missing);
    }

    [Fact]
    public async Task A_returning_volume_starts_a_scan_and_an_idle_poll_writes_nothing()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        Photo(harness, "a.jpg");
        await harness.RunAsync(Token);
        var monitor = new VolumeMonitor(
            harness.Volumes, harness.Database, harness.Service, TimeProvider.System,
            new ConfigurationBuilder().Build(), NullLogger<VolumeMonitor>.Instance);

        await monitor.CheckAsync(Token);

        var seen = harness.Database.Read(connection => VolumeStore.ListVolumes(connection)).Single().LastSeenUtc;
        await Task.Delay(20, Token);
        await monitor.CheckAsync(Token);

        Assert.False(harness.Service.IsBusy);
        Assert.Equal(seen, harness.Database.Read(connection => VolumeStore.ListVolumes(connection)).Single().LastSeenUtc);

        harness.Probe.Online = false;
        await monitor.CheckAsync(Token);

        // Offline: nothing is scanned, and the photo keeps its thumbnail and is not missing.
        Assert.False(harness.Service.IsBusy);
        Assert.Empty(await harness.Volumes.GetMountsAsync(Token));
        var asset = harness.Listing().Single();
        Assert.Equal((PipelineState.Thumbnailed, false), (asset.PipelineState, asset.IsMissing));
        Assert.True(harness.Thumbnails.Contains(asset.ContentHash));

        harness.Probe.Online = true;
        await monitor.CheckAsync(Token);

        Assert.True(harness.Service.IsBusy);
        Assert.Single(await harness.Volumes.GetMountsAsync(Token));
    }

    [Fact]
    public async Task A_probe_that_throws_at_start_up_does_not_end_the_watch()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var settings = new Dictionary<string, string?> { [VolumeMonitor.PollSecondsKey] = "0.05" };
        using var monitor = new VolumeMonitor(
            harness.Volumes, harness.Database, harness.Service, TimeProvider.System,
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), NullLogger<VolumeMonitor>.Instance);

        // Offline and failing at the first look, as an unreachable share is at start-up.
        harness.Probe.Online = false;
        harness.Probe.Throws = true;
        await monitor.StartAsync(Token);
        await Task.Delay(200, Token);

        Assert.False(monitor.ExecuteTask!.IsCompleted);

        // Once the drive answers again the watch carries on: offline first, then back.
        harness.Probe.Throws = false;
        await Task.Delay(200, Token);
        harness.Probe.Online = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!harness.Service.IsBusy)
        {
            await Task.Delay(20, timeout.Token);
        }

        await monitor.StopAsync(Token);
    }

    [Fact]
    public async Task A_volume_the_catalog_has_only_just_learned_of_is_not_taken_for_a_returning_one()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        await harness.Database.WriteAsync(
            (connection, transaction) =>
            {
                foreach (var table in (string[])["Assets", "Roots", "Volumes"])
                {
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = $"DELETE FROM {table};";
                    command.ExecuteNonQuery();
                }

                return 0;
            },
            Token);
        var monitor = new VolumeMonitor(
            harness.Volumes, harness.Database, harness.Service, TimeProvider.System,
            new ConfigurationBuilder().Build(), NullLogger<VolumeMonitor>.Instance);
        await monitor.CheckAsync(Token);

        // Adding the first folder on a volume starts its own scan; the watch must not add another.
        await harness.AddRootAsync(harness.Photos.Path, Token);
        await monitor.CheckAsync(Token);

        Assert.False(harness.Service.IsBusy);
        Assert.Single(await harness.Volumes.GetMountsAsync(Token));
    }

    [Fact]
    public async Task A_thumbnail_that_cannot_be_stored_is_not_blamed_on_the_photo_and_is_tried_again()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        Photo(harness, "photo.jpg");

        // A file where the cache folder should be: every write to the cache fails.
        File.WriteAllText(harness.Thumbnails.Root, "in the way");
        var blocked = await harness.RunAsync(Token);

        var asset = harness.Asset("photo.jpg")!;
        Assert.Equal((1, 0, false), (blocked.Failed, blocked.Missing, asset.IsMissing));
        Assert.StartsWith(ThumbnailFailure.NotStored, asset.FailureReason, StringComparison.Ordinal);

        File.Delete(harness.Thumbnails.Root);
        var cleared = await harness.RunAsync(Token);

        Assert.Equal(1, cleared.Thumbnailed);
        Assert.Equal(PipelineState.Thumbnailed, harness.Asset("photo.jpg")!.PipelineState);
    }

    [Fact]
    public async Task A_codec_installed_later_gets_its_files_another_try()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        Photo(harness, "photo.jpg");
        await harness.RunAsync(Token);
        var asset = harness.Asset("photo.jpg")!;

        // As if the first attempt had been made on a machine without the codec.
        await harness.Database.WriteAsync(
            (connection, transaction) => AssetStore.SetFailed(connection, transaction, asset.AssetId, ThumbnailFailure.CodecNotInstalled),
            Token);
        var result = await harness.RunAsync(Token);

        Assert.Equal(1, result.Thumbnailed);
        Assert.Equal(PipelineState.Thumbnailed, harness.Asset("photo.jpg")!.PipelineState);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef_grid", true)]
    [InlineData("0123456789abcdef0123456789abcdef_preview", true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF_grid", false)]                  // only the form the engine hands out
    [InlineData("0123456789abcdef0123456789abcdef_huge", false)]
    [InlineData("0123456789abcdef0123456789abcdef_", false)]
    [InlineData("0123456789abcdef0123456789abcdef", false)]
    [InlineData("0123456789abcdef0123456789abcde_grid", false)]                   // one digit short
    [InlineData("0123456789abcdef0123456789abcdef0_grid", false)]                 // one digit long
    [InlineData("0123456789abcdef0123456789abcdeg_grid", false)]
    [InlineData("0123456789abcdef0123456789abcdef_grid.jpg", false)]
    [InlineData("0123456789abcdef0123456789abcdef_grid/../x", false)]
    [InlineData(@"..\..\..\windows\win.ini", false)]
    [InlineData("../../../../etc/passwd_grid", false)]
    [InlineData("..%2f..%2f0123456789abcdef0123456789_grid", false)]
    [InlineData("0123456789abcdef\0123456789abcdef_grid", false)]
    [InlineData("０１２３４５６７８９abcdef0123456789abcdef_grid", false)]                  // full-width digits
    [InlineData("", false)]
    public void Only_keys_the_engine_hands_out_are_accepted(string key, bool expected)
    {
        var accepted = ThumbnailCache.TryParseKey(key, out var hash, out var size);

        Assert.Equal(expected, accepted);

        // The web host checks keys with its own copy of the rule before forwarding them;
        // the two must never disagree.
        Assert.Equal(expected, NeonSift.Contracts.ThumbnailKeys.IsWellFormed(key));
        if (accepted)
        {
            Assert.Equal(key, ThumbnailCache.Key(hash, size));
        }
    }

    [Fact]
    public void Temporary_files_left_by_a_crash_are_swept_once_old_and_nothing_else_is_touched()
    {
        using var data = new TempFolder("neonsift-data");
        var cache = new ThumbnailCache(new CatalogOptions(data.Path));
        Assert.Equal(0, cache.SweepAbandoned(TimeSpan.FromHours(1), DateTime.UtcNow, Token));      // no cache folder yet

        var hash = Convert.FromHexString("0123456789abcdef0123456789abcdef");
        cache.Store(hash, ThumbnailSize.Grid, [1, 2, 3]);
        var kept = cache.PathFor(hash, ThumbnailSize.Grid);
        var abandoned = $"{kept}.{Guid.NewGuid():N}.tmp";
        var inProgress = $"{kept}.{Guid.NewGuid():N}.tmp";
        var stranger = Path.Combine(cache.Root, "notes.tmp");
        File.WriteAllBytes(abandoned, [1]);
        File.WriteAllBytes(inProgress, [1]);
        File.WriteAllBytes(stranger, [1]);
        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(abandoned, now.AddHours(-2));
        File.SetLastWriteTimeUtc(stranger, now.AddHours(-2));
        File.SetLastWriteTimeUtc(kept, now.AddHours(-2));

        var removed = cache.SweepAbandoned(TimeSpan.FromHours(1), now, Token);

        Assert.Equal(1, removed);
        Assert.False(File.Exists(abandoned));
        Assert.True(File.Exists(inProgress));       // a worker may still be writing it
        Assert.True(File.Exists(stranger));         // not a name the cache makes
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public async Task Many_writers_of_the_same_thumbnail_leave_one_whole_file()
    {
        using var data = new TempFolder("neonsift-data");
        var cache = new ThumbnailCache(new CatalogOptions(data.Path));
        var hash = Convert.FromHexString("0123456789abcdef0123456789abcdef");
        var jpeg = TestImages.Codec.EncodeJpeg(TestImages.Quadrants(400, 300), 384);

        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(
            () =>
            {
                for (var i = 0; i < 25; i++)
                {
                    cache.Store(hash, ThumbnailSize.Grid, jpeg);
                    Assert.Equal(jpeg.Length, new FileInfo(cache.PathFor(hash, ThumbnailSize.Grid)).Length);
                }
            },
            Token)));

        var file = Assert.Single(Directory.GetFiles(cache.Root, "*", SearchOption.AllDirectories));
        Assert.Equal(jpeg, await File.ReadAllBytesAsync(file, Token));
        Assert.False(cache.Contains(hash));     // the preview size was never stored
    }
}
