using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Client;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Tests.Support;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Tests;

/// <summary>
/// Folders kept up to date while the engine runs (F2.15, #153): when a scan follows a change,
/// which changes count, which folders are watched, and a photo copied into a watched folder
/// appearing with nobody asking for a scan.
/// </summary>
public sealed class LiveFolderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TimeSpan s_second = TimeSpan.FromSeconds(1);

    [Fact]
    public void A_run_of_changes_is_acted_on_once_when_it_has_been_quiet()
    {
        var clock = new ManualClock();
        var settling = new Settling(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30));
        Assert.False(settling.Due(clock.GetTimestamp(), clock));        // nothing changed

        settling.Changed(clock.GetTimestamp());
        clock.Advance(s_second);
        settling.Changed(clock.GetTimestamp());
        clock.Advance(s_second);
        Assert.False(settling.Due(clock.GetTimestamp(), clock));        // one second since the last of them

        clock.Advance(s_second);
        Assert.True(settling.Due(clock.GetTimestamp(), clock));
        Assert.False(settling.Due(clock.GetTimestamp(), clock));        // once
    }

    [Fact]
    public void Changes_that_never_go_quiet_are_acted_on_after_the_longest_wait_and_then_start_over()
    {
        var clock = new ManualClock();
        var settling = new Settling(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30));
        for (var second = 0; second < 30; second++)
        {
            settling.Changed(clock.GetTimestamp());
            Assert.False(settling.Due(clock.GetTimestamp(), clock));
            clock.Advance(s_second);
        }

        settling.Changed(clock.GetTimestamp());
        Assert.True(settling.Due(clock.GetTimestamp(), clock));

        // The copy goes on: the next scan is the same wait away, not at once.
        settling.Changed(clock.GetTimestamp());
        clock.Advance(s_second);
        Assert.False(settling.Due(clock.GetTimestamp(), clock));
    }

    [Theory]
    [InlineData(WatcherChangeTypes.Created, "trip/IMG_0001.JPG", false, true)]
    [InlineData(WatcherChangeTypes.Changed, "trip/IMG_0001.cr2", false, true)]
    [InlineData(WatcherChangeTypes.Deleted, "IMG_0001.heic", false, true)]
    [InlineData(WatcherChangeTypes.Changed, "trip/IMG_0001.xmp", false, false)]    // a sidecar written beside the photo
    [InlineData(WatcherChangeTypes.Changed, "trip", true, false)]                  // a folder's date, moved by a file in it
    [InlineData(WatcherChangeTypes.Created, "notes.txt", false, false)]
    [InlineData(WatcherChangeTypes.Created, "2026.05", true, true)]                // a folder moved in says nothing of its photos
    [InlineData(WatcherChangeTypes.Deleted, "2026.05", false, true)]               // gone: it may have been a folder
    [InlineData(WatcherChangeTypes.Renamed, "old", false, true)]
    [InlineData(WatcherChangeTypes.Changed, null, false, true)]                    // Windows gave no name
    public void A_change_counts_when_it_could_change_what_the_library_shows(WatcherChangeTypes change, string? name, bool isFolder, bool expected) =>
        Assert.Equal(expected, FolderChange.Matters(change, name, () => isFolder));

    [Fact]
    public async Task A_change_under_a_watched_folder_is_followed_by_a_scan_once_it_has_settled()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, clock) = Live(harness);
        await live.LookAsync(Token);
        Assert.Equal([harness.Photos.Path], live.Watched, StringComparer.OrdinalIgnoreCase);

        // Watching from now on: what changed before, nobody saw, so the first watch is followed by a scan too.
        clock.Advance(LiveFolders.Quiet);
        live.Act();
        Assert.True(harness.Service.IsBusy);
        await harness.Service.StartAsync(Token);
        await IdleAsync(harness);

        watching.Change(harness.Photos.Path);
        live.Act();
        Assert.False(harness.Service.IsBusy);       // not yet quiet

        clock.Advance(LiveFolders.Quiet);
        live.Act();
        Assert.True(harness.Service.IsBusy);
        await IdleAsync(harness);
        await harness.Service.StopAsync(Token);
    }

    [Fact]
    public async Task A_folder_that_may_not_be_watched_is_scanned_now_and_then_and_a_watched_one_is_not()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, clock) = Live(harness, minutes: 15);
        await live.LookAsync(Token);
        clock.Advance(TimeSpan.FromMinutes(16));
        live.Act();     // the scan for the first watch
        await harness.Service.StartAsync(Token);
        await IdleAsync(harness);

        clock.Advance(TimeSpan.FromMinutes(16));
        live.Act();
        Assert.False(harness.Service.IsBusy);       // watched: nothing to scan for

        // The same folder, on a drive that could be unplugged.
        watching.MayWatch = false;
        await live.LookAsync(Token);
        Assert.Empty(live.Watched);
        Assert.Equal(0, watching.Open);

        clock.Advance(TimeSpan.FromMinutes(14));
        live.Act();
        Assert.False(harness.Service.IsBusy);

        clock.Advance(TimeSpan.FromMinutes(2));
        live.Act();
        Assert.True(harness.Service.IsBusy);
        await IdleAsync(harness);
        await harness.Service.StopAsync(Token);
    }

    [Fact]
    public async Task A_drive_that_leaves_is_let_go_of_and_watched_again_when_it_is_back()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, _) = Live(harness);
        await live.LookAsync(Token);
        Assert.Equal(1, watching.Open);

        harness.Probe.Online = false;
        await harness.Volumes.RefreshMountsAsync(Token);
        await live.LookAsync(Token);
        Assert.Equal(0, watching.Open);

        harness.Probe.Online = true;
        await harness.Volumes.RefreshMountsAsync(Token);
        await live.LookAsync(Token);
        Assert.Equal(1, watching.Open);
    }

    [Fact]
    public async Task A_watch_that_is_lost_is_followed_by_a_scan_and_taken_up_again()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, clock) = Live(harness);
        await live.LookAsync(Token);
        clock.Advance(LiveFolders.Quiet);
        live.Act();
        await harness.Service.StartAsync(Token);
        await IdleAsync(harness);

        watching.Lose(harness.Photos.Path);
        live.Act();
        Assert.True(harness.Service.IsBusy);
        Assert.Equal(0, watching.Open);

        await live.LookAsync(Token);
        Assert.Equal(1, watching.Open);
        await IdleAsync(harness);
        await harness.Service.StopAsync(Token);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_opened_stops_nothing_and_is_scanned_now_and_then()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, clock) = Live(harness, minutes: 15);
        watching.Refuses = true;
        await live.LookAsync(Token);
        await live.LookAsync(Token);
        Assert.Empty(live.Watched);

        clock.Advance(TimeSpan.FromMinutes(16));
        live.Act();
        Assert.True(harness.Service.IsBusy);
    }

    [Fact]
    public async Task A_folder_that_is_no_longer_watched_is_let_go_of()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, _) = Live(harness);
        await live.LookAsync(Token);
        Assert.Equal(1, watching.Open);

        await harness.Database.WriteAsync((connection, transaction) => NeonSift.Engine.Data.VolumeStore.RemoveRoot(connection, transaction, harness.Root.RootId), Token);
        await live.LookAsync(Token);
        Assert.Equal(0, watching.Open);
    }

    [Fact]
    public async Task A_photo_copied_into_a_watched_folder_appears_by_itself_and_nothing_is_written_there()
    {
        using var photos = new TempFolder("neonsift-live");
        using var elsewhere = new TempFolder("neonsift-live-from");
        await using var factory = new EngineFactory { Watching = new AnyDisk(), Settings = { [LiveFolders.EnabledKey] = "true" } };
        TestImages.WriteJpeg(photos.Combine("first.jpg"), TestImages.Quadrants(64, 48), null);
        var source = TestImages.WriteJpeg(elsewhere.Combine("second.jpg"), TestImages.Quadrants(72, 48), null);
        var client = factory.CreateNeonSiftClient();
        await client.AddRootAsync(photos.Path, Token);
        await ListedAsync(client, "first.jpg");

        // Wait until the folder is watched, then copy as Explorer does: a new file, written, then given the date of its source.
        var live = factory.Services.GetRequiredService<LiveFolders>();
        await UntilAsync(() => live.Watched.Count == 1);
        Directory.CreateDirectory(photos.Combine("trip"));
        File.Copy(source, photos.Combine("trip/second.jpg"));

        await ListedAsync(client, "first.jpg", "second.jpg");

        File.Delete(photos.Combine("first.jpg"));
        await ListedAsync(client, "second.jpg");

        Assert.Equal(["second.jpg"], Directory.EnumerateFileSystemEntries(photos.Path, "*", SearchOption.AllDirectories).Where(File.Exists).Select(Path.GetFileName));
        await factory.DisposeAsync();
        SqliteConnection.ClearAllPools();
    }

    /// <summary>The photos listed and not missing, by name, with nobody asking for a scan.</summary>
    private static Task ListedAsync(INeonSiftClient client, params string[] expected) => UntilAsync(async () =>
    {
        var page = await client.GetAssetsAsync(cancellationToken: Token);
        return page.Items.Where(photo => !photo.IsMissing).Select(photo => photo.FileName).Order().SequenceEqual(expected.Order());
    });

    private static Task UntilAsync(Func<bool> met) => UntilAsync(() => Task.FromResult(met()));

    private static async Task UntilAsync(Func<Task<bool>> met)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await met())
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    private static Task IdleAsync(IngestionHarness harness) => UntilAsync(() => !harness.Service.IsBusy);

    private static (LiveFolders Live, FakeWatching Watching, ManualClock Clock) Live(IngestionHarness harness, double minutes = 0)
    {
        var watching = new FakeWatching();
        var clock = new ManualClock();
        var settings = new Dictionary<string, string?> { [LiveFolders.UnwatchedScanMinutesKey] = minutes.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        var live = new LiveFolders(
            harness.Volumes, harness.Database, harness.Service, watching, clock,
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), NullLogger<LiveFolders>.Instance);
        return (live, watching, clock);
    }

    /// <summary>Watches that a test opens, changes and loses by hand.</summary>
    private sealed class FakeWatching : IFolderWatching
    {
        private readonly Dictionary<string, (Action Changed, Action Lost)> _open = new(StringComparer.OrdinalIgnoreCase);

        public bool MayWatch { get; set; } = true;

        public bool Refuses { get; set; }

        public int Open => _open.Count;

        public bool MayBeWatched(VolumeRecord volume) => MayWatch;

        public IDisposable Watch(string directory, Action changed, Action lost)
        {
            if (Refuses)
            {
                throw new FileNotFoundException("The folder is gone.");
            }

            _open.Add(directory, (changed, lost));
            return new Closing(() => _open.Remove(directory));
        }

        public void Change(string directory) => _open[directory].Changed();

        public void Lose(string directory) => _open[directory].Lost();

        private sealed class Closing(Action close) : IDisposable
        {
            public void Dispose() => close();
        }
    }

    /// <summary>
    /// The watch Windows offers, on whatever disk the test runs on: whether that disk may be
    /// watched is not asked, since a build machine's disk can be one that could be unplugged.
    /// </summary>
    private sealed class AnyDisk : IFolderWatching
    {
        private readonly IFolderWatching _windows = OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600)
            ? new WindowsFolderWatching()
            : throw new PlatformNotSupportedException();

        public bool MayBeWatched(VolumeRecord volume) => true;

        public IDisposable Watch(string directory, Action changed, Action lost) => _windows.Watch(directory, changed, lost);
    }
}
