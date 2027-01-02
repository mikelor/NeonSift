using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

public sealed class IngestionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_first_scan_catalogs_and_hashes_every_supported_file()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        harness.Photos.WriteFile("a.jpg", seed: 1);
        harness.Photos.WriteFile(@"2024\b.HEIC", seed: 2);
        harness.Photos.WriteFile(@"2024\raw\c.rw2", seed: 3);
        harness.Photos.WriteFile("notes.txt", seed: 4);
        harness.Photos.WriteFile(@"2024\clip.mp4", seed: 5);

        var result = await harness.RunAsync(Token);

        Assert.Equal((3, 3, 3, 0), (result.Discovered, result.Added, result.Hashed, result.Failed));
        Assert.False(result.Canceled);

        var heic = harness.Asset(@"2024\b.HEIC");
        Assert.NotNull(heic);
        Assert.Equal("heif", heic.MediaType);
        Assert.Equal(PipelineState.Hashed, heic.PipelineState);
        Assert.Equal(16, heic.ContentHash!.Length);
        Assert.Equal("raw:rw2", harness.Asset(@"2024\raw\c.rw2")!.MediaType);
        Assert.Null(harness.Asset("notes.txt"));
        Assert.Equal(new Idle(3, 0, 0, Changes: 1), harness.Hub.Current);
    }

    [Fact]
    public async Task A_rescan_skips_files_whose_size_and_time_are_unchanged()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        for (var i = 0; i < 25; i++)
        {
            harness.Photos.WriteFile($@"roll\{i:D2}.jpg", seed: i);
        }

        await harness.RunAsync(Token);
        harness.Hasher.Reset();

        var again = await harness.RunAsync(Token);

        Assert.Equal((25, 25, 0, 0, 0), (again.Discovered, again.Unchanged, again.Added, again.Changed, again.Hashed));
        Assert.Equal(0, harness.Hasher.Calls);
    }

    [Fact]
    public async Task A_changed_file_is_hashed_again()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var path = harness.Photos.WriteFile("edit.jpg", seed: 1, size: 1000);
        harness.Photos.WriteFile("same.jpg", seed: 2);
        await harness.RunAsync(Token);
        var before = harness.Asset("edit.jpg")!;

        harness.Photos.WriteFile("edit.jpg", seed: 3, size: 1500);
        harness.Hasher.Reset();
        var result = await harness.RunAsync(Token);

        var after = harness.Asset("edit.jpg")!;
        Assert.Equal((1, 1, 1), (result.Changed, result.Unchanged, harness.Hasher.Calls));
        Assert.Equal(before.AssetId, after.AssetId);
        Assert.Equal(1500, after.FileSizeBytes);
        Assert.NotEqual(before.ContentHash, after.ContentHash);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task A_deleted_file_is_marked_missing_and_comes_back_without_rework()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var path = harness.Photos.WriteFile("gone.jpg", seed: 1);
        harness.Photos.WriteFile("stays.jpg", seed: 2);
        await harness.RunAsync(Token);

        var parked = path + ".parked";
        File.Move(path, parked);
        var afterDelete = await harness.RunAsync(Token);

        Assert.Equal(1, afterDelete.Missing);
        Assert.True(harness.Asset("gone.jpg")!.IsMissing);
        Assert.Equal(2, harness.Counts().Assets);

        File.Move(parked, path);
        harness.Hasher.Reset();
        var afterRestore = await harness.RunAsync(Token);

        Assert.Equal((1, 0), (afterRestore.Restored, harness.Hasher.Calls));
        Assert.False(harness.Asset("gone.jpg")!.IsMissing);
    }

    [Theory]
    [InlineData(@"2023\IMG_0001.jpg", @"2023\beach.jpg")]              // renamed
    [InlineData(@"inbox\IMG_0001.jpg", @"2023\Spain\IMG_0001.jpg")]    // moved
    public async Task A_moved_or_renamed_file_keeps_its_catalog_entry(string from, string to)
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var source = harness.Photos.WriteFile(from, seed: 42);
        harness.Photos.WriteFile(@"2023\other.jpg", seed: 43);
        await harness.RunAsync(Token);
        var before = harness.Asset(from)!;

        Directory.CreateDirectory(Path.GetDirectoryName(harness.Photos.Combine(to))!);
        File.Move(source, harness.Photos.Combine(to));
        var result = await harness.RunAsync(Token);

        var after = harness.Asset(to);
        Assert.NotNull(after);
        Assert.Equal(1, result.Relinked);
        Assert.Equal(before.AssetId, after.AssetId);
        Assert.Equal(before.ContentHash, after.ContentHash);
        Assert.False(after.IsMissing);
        Assert.Null(harness.Asset(from));
        Assert.Equal(new CatalogCounts(Assets: 2, Missing: 0, Pending: 0, Failed: 0, Browsable: 0, Searchable: 0), harness.Counts());
    }

    [Fact]
    public async Task Two_copies_of_a_photo_are_two_entries_with_one_hash()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        harness.Photos.WriteFile("original.jpg", seed: 9);
        await harness.RunAsync(Token);

        File.Copy(harness.Photos.Combine("original.jpg"), harness.Photos.Combine("copy.jpg"));
        var result = await harness.RunAsync(Token);

        Assert.Equal((1, 0), (result.Added, result.Relinked));
        Assert.Equal(harness.Asset("original.jpg")!.ContentHash, harness.Asset("copy.jpg")!.ContentHash);
        Assert.NotEqual(harness.Asset("original.jpg")!.AssetId, harness.Asset("copy.jpg")!.AssetId);
    }

    [Fact]
    public async Task One_unreadable_file_does_not_stop_the_run_and_is_retried_later()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var locked = harness.Photos.WriteFile("locked.jpg", seed: 1);
        harness.Photos.WriteFile("fine-1.jpg", seed: 2);
        harness.Photos.WriteFile("fine-2.jpg", seed: 3);

        IngestionRunResult result;
        await using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = await harness.RunAsync(Token);
        }

        Assert.Equal((2, 1), (result.Hashed, result.Failed));
        var failed = harness.Asset("locked.jpg")!;
        Assert.Equal(PipelineState.Failed, failed.PipelineState);
        Assert.StartsWith("hash: IOException", failed.FailureReason, StringComparison.Ordinal);
        Assert.DoesNotContain("locked.jpg", failed.FailureReason, StringComparison.Ordinal);

        var retry = await harness.RunAsync(Token);

        Assert.Equal((1, 0, 3), (retry.Hashed, retry.Failed, retry.Unchanged));
        Assert.Equal(PipelineState.Hashed, harness.Asset("locked.jpg")!.PipelineState);
        Assert.Null(harness.Asset("locked.jpg")!.FailureReason);
    }

    [Fact]
    public async Task Long_and_non_ascii_paths_are_cataloged()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var deep = string.Join('\\', Enumerable.Repeat("a-folder-name-that-is-fairly-long", 9));
        var relative = $@"{deep}\Übergröße 写真 📷.jpg";
        Assert.True(harness.Photos.Combine(relative).Length > 300);
        harness.Photos.WriteFile(relative, seed: 5);

        var result = await harness.RunAsync(Token);

        Assert.Equal((1, 1, 0), (result.Added, result.Hashed, result.Failed));
        Assert.Equal(PipelineState.Hashed, harness.Asset(relative)!.PipelineState);
    }

    [Fact]
    public async Task Junctions_are_not_followed()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        using var elsewhere = new TempFolder("neonsift-elsewhere");
        elsewhere.WriteFile("outside.jpg", seed: 1);
        harness.Photos.WriteFile("inside.jpg", seed: 2);
        Directory.CreateSymbolicLink(harness.Photos.Combine("loop"), harness.Photos.Path);
        Directory.CreateSymbolicLink(harness.Photos.Combine("link"), elsewhere.Path);

        var result = await harness.RunAsync(Token);

        Assert.Equal(1, result.Discovered);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task A_folder_that_cannot_be_listed_is_not_taken_for_deleted()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Uses Windows access control lists.");

        await using var harness = await IngestionHarness.CreateAsync(Token);
        harness.Photos.WriteFile(@"private\a.jpg", seed: 1);
        harness.Photos.WriteFile(@"private\deeper\b.jpg", seed: 2);
        harness.Photos.WriteFile(@"private-not\c.jpg", seed: 3);
        harness.Photos.WriteFile("open.jpg", seed: 4);
        await harness.RunAsync(Token);

        // The sibling really is deleted; the locked folder only cannot be looked into.
        Directory.Delete(harness.Photos.Combine("private-not"), recursive: true);
        var locked = new DirectoryInfo(harness.Photos.Combine("private"));
        var deny = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = locked.GetAccessControl();
        acl.AddAccessRule(deny);
        locked.SetAccessControl(acl);

        IngestionRunResult result;
        try
        {
            result = await harness.RunAsync(Token);
        }
        finally
        {
            acl.RemoveAccessRule(deny);
            locked.SetAccessControl(acl);
        }

        Assert.Equal((1, 1, 0), (result.Discovered, result.Missing, result.Failed));
        Assert.False(harness.Asset(@"private\a.jpg")!.IsMissing);
        Assert.False(harness.Asset(@"private\deeper\b.jpg")!.IsMissing);
        Assert.True(harness.Asset(@"private-not\c.jpg")!.IsMissing);
        Assert.False(harness.Asset("open.jpg")!.IsMissing);

        // Readable again: nothing to redo.
        harness.Hasher.Reset();
        var after = await harness.RunAsync(Token);
        Assert.Equal((3, 3, 0), (after.Discovered, after.Unchanged, harness.Hasher.Calls));
    }

    [Fact]
    public async Task A_missing_file_that_returns_as_a_cloud_placeholder_is_no_longer_missing()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var path = harness.Photos.WriteFile("synced.jpg", seed: 1);
        await harness.RunAsync(Token);
        var before = harness.Asset("synced.jpg")!;

        File.Move(path, path + ".parked");
        await harness.RunAsync(Token);
        Assert.True(harness.Asset("synced.jpg")!.IsMissing);

        // Back, but as a placeholder whose content is in the cloud. Reading it would download it.
        File.Move(path + ".parked", path);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Offline);
        harness.Hasher.Reset();
        var result = await harness.RunAsync(Token);

        var after = harness.Asset("synced.jpg")!;
        Assert.Equal((1, 1, 0), (result.CloudOnly, result.Restored, harness.Hasher.Calls));
        Assert.False(after.IsMissing);
        Assert.Equal(before.ContentHash, after.ContentHash);
        Assert.Equal(PipelineState.Hashed, after.PipelineState);
    }

    [Fact]
    public async Task An_interrupted_run_is_resumed_where_it_stopped()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        const int Total = 40;
        for (var i = 0; i < Total; i++)
        {
            harness.Photos.WriteFile($"{i:D2}.jpg", seed: i);
        }

        // Pull the plug while the tenth file is being hashed.
        harness.Hasher.BeforeHash = call =>
        {
            if (call == 10)
            {
                harness.Service.CancelCurrentRun();
            }
        };

        var interrupted = await harness.RunAsync(Token);

        Assert.True(interrupted.Canceled);
        var counts = harness.Counts();
        var hashedBefore = (int)(counts.Assets - counts.Pending);
        Assert.InRange(hashedBefore, 1, Total - 1);
        Assert.Equal(interrupted.Hashed, hashedBefore);

        harness.Hasher.BeforeHash = null;
        harness.Hasher.Reset();
        var resumed = await harness.RunAsync(Token);

        // Only what was left: nothing already hashed is read again.
        Assert.False(resumed.Canceled);
        Assert.Equal((int)counts.Pending, harness.Hasher.Calls);
        Assert.Equal((int)counts.Pending, resumed.Hashed);
        Assert.Equal(0, harness.Counts().Pending);
        Assert.Equal(Total, harness.Counts().Assets);
    }

    [Fact]
    public async Task An_offline_volume_is_left_alone_not_marked_missing()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        harness.Photos.WriteFile("a.jpg", seed: 1);
        await harness.RunAsync(Token);

        harness.Probe.Online = false;
        var result = await harness.RunAsync(Token);

        Assert.Equal((1, 0, 0), (result.OfflineRoots, result.Discovered, result.Missing));
        Assert.False(harness.Asset("a.jpg")!.IsMissing);
    }

    [Fact]
    public async Task Removing_a_root_drops_only_the_assets_no_other_root_covers()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        harness.Photos.WriteFile(@"keep\a.jpg", seed: 1);
        harness.Photos.WriteFile(@"keep_too\b.jpg", seed: 2);   // '_' must not act as a wildcard
        harness.Photos.WriteFile(@"drop\c.jpg", seed: 3);
        var inner = await harness.AddRootAsync(harness.Photos.Combine("keep"), Token);
        await harness.RunAsync(Token);
        Assert.Equal(3, harness.Counts().Assets);

        var removedOuter = await harness.Database.WriteAsync(
            (connection, transaction) => VolumeStore.RemoveRoot(connection, transaction, harness.Root.RootId), Token);

        Assert.True(removedOuter);
        Assert.NotNull(harness.Asset(@"keep\a.jpg"));
        Assert.Null(harness.Asset(@"keep_too\b.jpg"));
        Assert.Null(harness.Asset(@"drop\c.jpg"));
        Assert.True(File.Exists(harness.Photos.Combine(@"drop\c.jpg")), "Removing a root must never delete files.");

        await harness.Database.WriteAsync(
            (connection, transaction) => VolumeStore.RemoveRoot(connection, transaction, inner.RootId), Token);
        Assert.Equal(0, harness.Counts().Assets);
    }

    [Fact]
    public async Task Status_updates_reach_subscribers_and_end_idle()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        for (var i = 0; i < 10; i++)
        {
            harness.Photos.WriteFile($"{i}.jpg", seed: i);
        }

        var seen = new List<IngestionStatus>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var subscription = Task.Run(
            async () =>
            {
                await foreach (var status in harness.Hub.SubscribeAsync(stop.Token))
                {
                    seen.Add(status);
                    if (status is Idle { Assets: 10 })
                    {
                        return;
                    }
                }
            },
            Token);

        await harness.RunAsync(Token);
        await subscription.WaitAsync(TimeSpan.FromSeconds(10), Token);

        // The subscriber may join before or after the run starts, so only the end is certain.
        Assert.Equal(new Idle(10, 0, 0, Changes: 1), seen[^1]);
    }

    [Fact]
    public async Task The_scan_at_start_up_waits_for_the_search_index_and_one_that_is_asked_for_does_not()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var indexRead = new TaskCompletionSource();

        var first = harness.Service.RequestFirstScanAsync(indexRead.Task, TimeSpan.FromMinutes(5), Token);
        Assert.False(harness.Service.IsBusy);

        harness.Service.RequestScan();
        Assert.True(harness.Service.IsBusy);
        Assert.False(first.IsCompleted);

        indexRead.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    [Fact]
    public async Task The_scan_at_start_up_comes_by_itself_once_the_index_is_read()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var indexRead = new TaskCompletionSource();
        var first = harness.Service.RequestFirstScanAsync(indexRead.Task, TimeSpan.FromMinutes(5), Token);

        indexRead.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.True(harness.Service.IsBusy);
    }

    [Fact]
    public async Task An_index_that_takes_too_long_does_not_put_the_scan_off_for_good()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);

        await harness.Service.RequestFirstScanAsync(new TaskCompletionSource().Task, TimeSpan.FromMilliseconds(20), Token).WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.True(harness.Service.IsBusy);
    }

    [Fact]
    public async Task An_engine_that_closes_while_the_index_is_read_scans_nothing()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        using var closing = new CancellationTokenSource();
        var first = harness.Service.RequestFirstScanAsync(new TaskCompletionSource().Task, TimeSpan.FromMinutes(5), closing.Token);

        await closing.CancelAsync();
        await first.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.False(harness.Service.IsBusy);
    }
}
