using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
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
    public async Task Beginning_to_watch_does_not_scan_while_the_scan_at_start_up_waits_for_the_search_index()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, clock) = Live(harness);
        using var _ = live;
        var indexRead = new TaskCompletionSource();
        var first = harness.Service.RequestFirstScanAsync(indexRead.Task, TimeSpan.FromMinutes(5), Token);

        // Every folder watched for the first time counts as changed, and is quiet two seconds later.
        await live.LookAsync(Token);
        Assert.Equal(1, watching.Open);
        clock.Advance(TimeSpan.FromSeconds(3));
        live.Act();
        Assert.False(harness.Service.IsBusy);

        indexRead.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.True(harness.Service.IsBusy);

        // What was seen meanwhile is not forgotten: it asks for its scan now.
        await harness.Service.StartAsync(Token);
        try
        {
            await harness.Service.StartUpScanAsked.WaitAsync(TimeSpan.FromSeconds(10), Token);
            await UntilAsync(() => harness.Service.LastRun is not null);
            await IdleAsync(harness);
            await ScannedAsync(harness, live);
        }
        finally
        {
            await harness.Service.StopAsync(CancellationToken.None);
        }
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
    [InlineData(WatcherChangeTypes.Created, "trip/IMG_0001.JPG", null, false, true)]
    [InlineData(WatcherChangeTypes.Changed, "trip/IMG_0001.cr2", null, false, true)]
    [InlineData(WatcherChangeTypes.Deleted, "IMG_0001.heic", null, false, true)]
    [InlineData(WatcherChangeTypes.Changed, "trip/IMG_0001.xmp", null, false, false)]      // a sidecar written beside the photo
    [InlineData(WatcherChangeTypes.Changed, "trip", null, true, false)]                    // a folder's date, moved by a file in it
    [InlineData(WatcherChangeTypes.Created, "notes.txt", null, false, false)]
    [InlineData(WatcherChangeTypes.Created, "2026.05", null, true, true)]                  // a folder moved in says nothing of its photos
    [InlineData(WatcherChangeTypes.Deleted, "2026.05", null, false, true)]                 // gone: it may have been a folder
    [InlineData(WatcherChangeTypes.Deleted, "Trip v1.2", null, false, true)]
    [InlineData(WatcherChangeTypes.Deleted, "trip", null, false, true)]
    [InlineData(WatcherChangeTypes.Deleted, "cache/a81f.tmp", null, false, false)]         // what other programs delete all day
    [InlineData(WatcherChangeTypes.Deleted, "IMG_0001.xmp", null, false, false)]
    [InlineData(WatcherChangeTypes.Renamed, "new", "old", true, true)]                     // a folder under a new name
    [InlineData(WatcherChangeTypes.Renamed, "notes.txt", "notes.tmp", false, false)]       // how programs save a file
    [InlineData(WatcherChangeTypes.Renamed, "IMG_0001.jpg", "IMG_0001.tmp", false, true)]  // a photo saved that way
    [InlineData(WatcherChangeTypes.Renamed, "IMG_0001.bak", "IMG_0001.jpg", false, true)]  // a photo that is one no longer
    [InlineData(WatcherChangeTypes.Changed, null, null, false, true)]                      // Windows gave no name
    public void A_change_counts_when_it_could_change_what_the_library_shows(WatcherChangeTypes change, string? name, string? from, bool isFolder, bool expected) =>
        Assert.Equal(expected, FolderChange.Matters(change, name, from, () => isFolder));

    [Theory]
    [InlineData(@"C:\Users\a\AppData\Local\NeonSift\thumbs\ab\x_256.jpg", true)]
    [InlineData(@"C:\Users\a\AppData\Local\NeonSift", true)]
    [InlineData(@"c:\users\a\appdata\local\neonsift\catalog.db-wal", true)]
    [InlineData(@"C:\Users\a\AppData\Local\NeonSift photos\x.jpg", false)]             // a name that only begins the same
    [InlineData(@"C:\Users\a\Pictures\x.jpg", false)]
    public void What_the_engine_writes_in_its_own_folder_is_told_apart_from_the_photos(string path, bool expected) =>
        Assert.Equal(expected, FolderChange.IsWithin(path, @"C:\Users\a\AppData\Local\NeonSift\"));

    [Fact]
    public async Task A_scan_of_a_folder_that_holds_the_engines_own_folder_lists_none_of_its_thumbnails()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        TestImages.WriteJpeg(Path.Combine(harness.DataDirectory, "mine.jpg"), TestImages.Quadrants(64, 48), null);
        TestImages.WriteJpeg(Path.Combine(harness.DataDirectory, "thumbs", "ab", "abcd_256.jpg"), TestImages.Quadrants(64, 48), null);
        using var around = new TempFolder("neonsift-around");
        TestImages.WriteJpeg(around.Combine("photo.jpg"), TestImages.Quadrants(72, 48), null);

        // The nearest thing to a watched user profile that a test can make: the data folder itself, as a watched folder.
        await harness.AddRootAsync(harness.DataDirectory, Token);
        var result = await harness.RunAsync(Token);

        // The photo beside the catalog is a photo; what is under the engine's folders is not looked at.
        Assert.Contains(harness.Listing(), photo => photo.RelativePath.EndsWith("mine.jpg", StringComparison.Ordinal));
        Assert.DoesNotContain(harness.Listing(), photo => photo.RelativePath.EndsWith("abcd_256.jpg", StringComparison.Ordinal));
        Assert.Equal(0, result.Failed);
    }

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
        await StartedAsync(harness);

        watching.Change(harness.Photos.Path);
        live.Act();
        Assert.False(harness.Service.IsBusy);       // not yet quiet

        clock.Advance(LiveFolders.Quiet);
        await ScannedAsync(harness, live);
        await harness.Service.StopAsync(Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]     // on a drive that could be unplugged, or a share
    public async Task Every_connected_folder_is_scanned_now_and_then_watched_or_not(bool mayBeWatched)
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, clock) = Live(harness, minutes: "15");
        watching.MayWatch = mayBeWatched;
        Assert.Equal(15, live.State.ScanEveryMinutes);      // said, so that a screen does not promise what is not done
        await live.LookAsync(Token);
        Assert.Equal(mayBeWatched ? 1 : 0, watching.Open);
        clock.Advance(LiveFolders.Quiet);
        live.Act();     // the scan for the first watch, where there is one
        await StartedAsync(harness);

        clock.Advance(TimeSpan.FromMinutes(14));
        live.Act();
        Assert.False(harness.Service.IsBusy);

        clock.Advance(TimeSpan.FromMinutes(2));
        await ScannedAsync(harness, live);

        // Counted from the last scan, whoever asked for it; and not at all while nothing is connected.
        clock.Advance(TimeSpan.FromMinutes(14));
        live.Act();
        Assert.False(harness.Service.IsBusy);

        harness.Probe.Online = false;
        await harness.Volumes.RefreshMountsAsync(Token);
        await live.LookAsync(Token);
        clock.Advance(TimeSpan.FromMinutes(20));
        live.Act();
        Assert.False(harness.Service.IsBusy);
        await harness.Service.StopAsync(Token);
    }

    [Theory]
    [InlineData("never", 15)]       // not a number: the engine goes on, with what it would use unasked
    [InlineData("", 15)]
    [InlineData("0", 0)]            // never
    [InlineData("-3", 0)]
    [InlineData("0.5", 0.5)]
    public async Task A_setting_that_is_not_a_number_of_minutes_stops_nothing(string setting, double minutes)
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, _, clock) = Live(harness, minutes: setting);
        await live.LookAsync(Token);
        clock.Advance(LiveFolders.Quiet);
        live.Act();
        await StartedAsync(harness);

        clock.Advance(TimeSpan.FromMinutes(minutes > 0 ? minutes : 600) - TimeSpan.FromSeconds(1));
        live.Act();
        Assert.False(harness.Service.IsBusy);

        clock.Advance(TimeSpan.FromSeconds(2));
        if (minutes > 0)
        {
            await ScannedAsync(harness, live);
        }
        else
        {
            live.Act();
            Assert.False(harness.Service.IsBusy);
        }

        await IdleAsync(harness);
        await harness.Service.StopAsync(Token);
    }

    [Fact]
    public async Task A_watched_folder_that_was_renamed_or_replaced_with_nothing_said_is_scanned_and_watched_anew()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, clock) = Live(harness);
        await live.LookAsync(Token);
        clock.Advance(LiveFolders.Quiet);
        live.Act();
        await StartedAsync(harness);

        // Windows reports neither a change nor an error: the watch is silently on another folder.
        watching.Moved.Add(harness.Photos.Path);
        await live.LookAsync(Token);
        Assert.Equal(1, watching.Closed);
        Assert.Equal(1, watching.Open);         // on whatever is at the path now
        await ScannedAsync(harness, live);

        // Gone and not replaced: scanned, so its photos are marked, and tried again at each look.
        watching.Moved.Add(harness.Photos.Path);
        watching.Refuses = true;
        await live.LookAsync(Token);
        Assert.Equal(0, watching.Open);
        await ScannedAsync(harness, live);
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
        await StartedAsync(harness);

        watching.Lose(harness.Photos.Path);
        await ScannedAsync(harness, live);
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
        var (live, watching, clock) = Live(harness, minutes: "15");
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
    public async Task Turned_off_every_folder_is_let_go_of_at_once_and_turned_on_it_is_watched_again()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, _) = Live(harness);
        await live.LookAsync(Token);
        Assert.Equal(new FolderWatching(IsOn: true, ScanEveryMinutes: 0), live.State);

        Assert.Equal(new FolderWatching(IsOn: false, ScanEveryMinutes: 0), await live.TurnAsync(on: false, Token));
        Assert.Equal(0, watching.Open);
        await live.LookAsync(Token);        // the next look does not take it up again
        Assert.Equal(0, watching.Open);

        Assert.Equal(new FolderWatching(IsOn: true, ScanEveryMinutes: 0), await live.TurnAsync(on: true, Token));
        Assert.Equal(1, watching.Open);
    }

    [Fact]
    public async Task The_choice_is_kept_for_the_next_start()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        await Live(harness).Live.TurnAsync(on: false, Token);

        var (next, watching, _) = Live(harness);
        await next.LookAsync(Token);
        Assert.False(next.State.IsOn);
        Assert.Equal(0, watching.Open);

        await next.TurnAsync(on: true, Token);
        Assert.True(Live(harness).Live.State.IsOn);
    }

    [Fact]
    public async Task With_watching_off_the_folders_are_still_scanned_every_few_minutes()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, _, clock) = Live(harness, minutes: "15");
        await live.TurnAsync(on: false, Token);
        await live.LookAsync(Token);
        live.Act();
        Assert.False(harness.Service.IsBusy);

        clock.Advance(TimeSpan.FromMinutes(15));
        live.Act();
        Assert.True(harness.Service.IsBusy);
    }

    [Fact]
    public async Task Where_the_setting_turned_it_off_it_says_so_and_a_choice_waits_until_that_is_gone()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        var (live, watching, _) = Live(harness, enabled: "false");

        Assert.Equal(new FolderWatching(IsOn: false, IsOffBySetting: true, ScanEveryMinutes: 0), live.State);
        Assert.Equal(new FolderWatching(IsOn: false, IsOffBySetting: true, ScanEveryMinutes: 0), await live.TurnAsync(on: true, Token));
        Assert.Equal(0, watching.Open);
    }

    [Fact]
    public async Task A_folder_above_a_watched_one_can_be_renamed_once_watching_is_off_and_on_again_a_new_photo_appears_by_itself()
    {
        using var around = new TempFolder("neonsift-around");
        var above = Directory.CreateDirectory(around.Combine("Photos")).FullName;
        var year = Directory.CreateDirectory(Path.Combine(above, "2024")).FullName;
        TestImages.WriteJpeg(Path.Combine(year, "one.jpg"), TestImages.Quadrants(64, 48), null);
        await using var factory = new EngineFactory { Settings = { [LiveFolders.EnabledKey] = "true" } };
        factory.Watching = new AnyDisk(factory.DataDirectory);
        var client = factory.CreateNeonSiftClient();
        await client.AddRootAsync(year, Token);
        await ListedAsync(client, "one.jpg");
        var live = factory.Services.GetRequiredService<LiveFolders>();
        await UntilAsync(() => live.Watched.Count == 1);

        Assert.False((await client.TurnFolderWatchingAsync(on: false, Token)).IsOn);
        Assert.Empty(live.Watched);
        Assert.False((await client.GetFolderWatchingAsync(Token)).IsOn);
        var renamed = around.Combine("Pictures");
        await RenamedAsync(above, renamed);
        await RenamedAsync(renamed, above);

        Assert.True((await client.TurnFolderWatchingAsync(on: true, Token)).IsOn);
        Assert.Single(live.Watched);
        TestImages.WriteJpeg(Path.Combine(year, "two.jpg"), TestImages.Quadrants(72, 48), null);
        await ListedAsync(client, "one.jpg", "two.jpg");
        await factory.DisposeAsync();
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task A_photo_copied_into_a_watched_folder_appears_by_itself_and_nothing_is_written_there()
    {
        using var photos = new TempFolder("neonsift-live");
        using var elsewhere = new TempFolder("neonsift-live-from");
        await using var factory = new EngineFactory { Settings = { [LiveFolders.EnabledKey] = "true" } };
        factory.Watching = new AnyDisk(factory.DataDirectory);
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

        // A file gone moves no count: the status says by itself that a scan found something changed.
        // The list shows a photo before the scan that found it has ended and counted it, so each
        // status is waited for, not read as it happens to be.
        var before = await RestedAsync(client, idle => idle.Assets == 2);
        File.Delete(photos.Combine("first.jpg"));
        await ListedAsync(client, "second.jpg");
        var after = await RestedAsync(client, idle => idle.Changes > before.Changes);
        Assert.Equal((before.Assets, before.Browsable), (after.Assets, after.Browsable));
        Assert.True(after.Changes > before.Changes);

        Assert.Equal(["second.jpg"], Directory.EnumerateFileSystemEntries(photos.Path, "*", SearchOption.AllDirectories).Where(File.Exists).Select(Path.GetFileName));
        await factory.DisposeAsync();
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task A_watched_folder_renamed_away_and_made_again_is_noticed_though_Windows_says_nothing()
    {
        using var parent = new TempFolder("neonsift-live-parent");
        using var elsewhere = new TempFolder("neonsift-live-from");
        await using var factory = new EngineFactory { Settings = { [LiveFolders.EnabledKey] = "true" } };
        factory.Watching = new AnyDisk(factory.DataDirectory);
        var photos = parent.Combine("Photos");
        TestImages.WriteJpeg(Path.Combine(photos, "first.jpg"), TestImages.Quadrants(64, 48), null);
        var source = TestImages.WriteJpeg(elsewhere.Combine("second.jpg"), TestImages.Quadrants(72, 48), null);
        var client = factory.CreateNeonSiftClient();
        await client.AddRootAsync(photos, Token);
        await ListedAsync(client, "first.jpg");
        var live = factory.Services.GetRequiredService<LiveFolders>();
        await UntilAsync(() => live.Watched.Count == 1);

        // The watch goes with the folder to its new name; nothing is reported.
        await RenamedAsync(photos, parent.Combine("Photos-old"));
        await ListedAsync(client);

        // And a new folder under the old name is watched like the first was.
        Directory.CreateDirectory(photos);
        await Task.Delay(TimeSpan.FromSeconds(6), Token);       // past a look, so that only a watch can report what comes next
        File.Copy(source, Path.Combine(photos, "second.jpg"));
        await ListedAsync(client, "second.jpg");

        await factory.DisposeAsync();
        SqliteConnection.ClearAllPools();
    }

    /// <summary>The photos listed and not missing, by name, with nobody asking for a scan.</summary>
    private static Task ListedAsync(INeonSiftClient client, params string[] expected) => UntilAsync(async () =>
    {
        var page = await client.GetAssetsAsync(cancellationToken: Token);
        return page.Items.Where(photo => !photo.IsMissing).Select(photo => photo.FileName).Order().SequenceEqual(expected.Order());
    });

    private static async Task<NeonSift.Contracts.Idle> RestedAsync(INeonSiftClient client, Func<NeonSift.Contracts.Idle, bool> met)
    {
        NeonSift.Contracts.Idle? idle = null;
        await UntilAsync(async () => (idle = await client.GetIngestionStatusAsync(Token) as NeonSift.Contracts.Idle) is not null && met(idle));
        return idle!;
    }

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

    /// <summary>
    /// Renames a folder once Windows lets it: a photo is listed before its preview is made, and
    /// a folder with a file open in it cannot be renamed.
    /// </summary>
    private static Task RenamedAsync(string from, string to) => UntilAsync(() =>
    {
        try
        {
            Directory.Move(from, to);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    });

    /// <summary>Starts the service and sees its first scan through. It is asked for a moment after the start, so "not busy" alone could be too early.</summary>
    private static async Task StartedAsync(IngestionHarness harness)
    {
        await harness.Service.StartAsync(Token);
        await harness.Service.StartUpScanAsked.WaitAsync(TimeSpan.FromSeconds(30), Token);
        await IdleAsync(harness);
    }

    private static Task IdleAsync(IngestionHarness harness) => UntilAsync(() => !harness.Service.IsBusy);

    /// <summary>
    /// Acts, and waits for the scan that has to follow. The service is running, so a scan that was asked for
    /// may be over before it can be seen to be busy: that it ran is what is waited for.
    /// </summary>
    private static async Task ScannedAsync(IngestionHarness harness, LiveFolders live)
    {
        var before = harness.Service.LastRun;
        live.Act();
        await UntilAsync(() => !ReferenceEquals(harness.Service.LastRun, before));
        await IdleAsync(harness);
    }

    private static (LiveFolders Live, FakeWatching Watching, ManualClock Clock) Live(IngestionHarness harness, string minutes = "0", string? enabled = null)
    {
        var watching = new FakeWatching();
        var clock = new ManualClock();
        var settings = new Dictionary<string, string?> { [LiveFolders.ScanEveryMinutesKey] = minutes, [LiveFolders.EnabledKey] = enabled };
        var live = new LiveFolders(
            harness.Volumes, harness.Database, harness.Service, watching, new FolderWatchingChoice(new CatalogOptions(harness.DataDirectory)), clock,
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

        public int Closed { get; private set; }

        /// <summary>Folders whose watch is no longer on what is at their path, until it is opened again.</summary>
        public HashSet<string> Moved { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool MayBeWatched(VolumeRecord volume) => MayWatch;

        public IFolderWatch Watch(string directory, Action changed, Action lost)
        {
            if (Refuses)
            {
                throw new FileNotFoundException("The folder is gone.");
            }

            Moved.Remove(directory);
            _open.Add(directory, (changed, lost));
            return new Closing(() => !Moved.Contains(directory), () =>
            {
                _open.Remove(directory);
                Closed++;
            });
        }

        public void Change(string directory) => _open[directory].Changed();

        public void Lose(string directory) => _open[directory].Lost();

        private sealed class Closing(Func<bool> there, Action close) : IFolderWatch
        {
            public bool IsStillThere() => there();

            public void Dispose() => close();
        }
    }

    /// <summary>
    /// The watch Windows offers, on whatever disk the test runs on: whether that disk may be
    /// watched is not asked, since a build machine's disk can be one that could be unplugged.
    /// </summary>
    private sealed class AnyDisk(string dataDirectory) : IFolderWatching
    {
        private readonly IFolderWatching _windows = OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600)
            ? new WindowsFolderWatching(new NeonSift.Engine.Data.CatalogOptions(dataDirectory))
            : throw new PlatformNotSupportedException();

        public bool MayBeWatched(VolumeRecord volume) => true;

        public IFolderWatch Watch(string directory, Action changed, Action lost) => _windows.Watch(directory, changed, lost);
    }
}
