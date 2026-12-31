using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class LibraryWatcherTests
{
    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    [Fact]
    public async Task A_folder_added_or_removed_tells_the_tree_although_no_count_and_no_drive_changed()
    {
        var client = new LibraryClient();
        await using var watcher = new LibraryWatcher(client, TimeProvider.System, NullLogger.Instance, TimeSpan.FromMilliseconds(20));
        var content = 0;
        watcher.ContentChanged += () => Interlocked.Increment(ref content);

        // An empty folder on a drive already known: the engine reports nothing that differs.
        watcher.FoldersChanged();

        Assert.Equal(1, content);
    }

    [Fact]
    public async Task A_volume_coming_or_going_tells_the_grid_and_a_failed_look_does_not_end_the_watch()
    {
        var client = new LibraryClient();
        await using var watcher = new LibraryWatcher(client, TimeProvider.System, NullLogger.Instance, TimeSpan.FromMilliseconds(20));
        var content = 0;
        watcher.ContentChanged += () => Interlocked.Increment(ref content);
        watcher.Start();

        // The first look, at an empty catalog, is not news.
        await UntilAsync(() => client.VolumeLooks >= 2);
        Assert.Equal(0, content);

        // The first volume appearing is.
        lock (client.Volumes)
        {
            client.Volumes.Add(LibraryClient.Volume(online: true, DateTimeOffset.UtcNow));
        }

        await UntilAsync(() => Volatile.Read(ref content) == 1);
        Assert.True(Assert.Single(watcher.Volumes).IsOnline);

        // A look that times out, then one that cannot connect: the watch carries on with the last answer.
        var looks = client.VolumeLooks;
        client.NextVolumesFailure = new TaskCanceledException("The request timed out.");
        await UntilAsync(() => client.VolumeLooks >= looks + 2);
        client.NextVolumesFailure = new HttpRequestException("connection refused");
        await UntilAsync(() => client.VolumeLooks >= looks + 4);
        Assert.Equal(1, Volatile.Read(ref content));
        Assert.Single(watcher.Volumes);

        // Unplugged: the grid is told, so its offline marks appear.
        lock (client.Volumes)
        {
            client.Volumes[0] = LibraryClient.Volume(online: false, DateTimeOffset.UtcNow);
        }

        await UntilAsync(() => Volatile.Read(ref content) == 2);
        Assert.False(Assert.Single(watcher.Volumes).IsOnline);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task The_grid_is_told_of_new_content_at_a_steady_pace_and_always_when_a_scan_ends()
    {
        var client = new LibraryClient();
        var clock = new Clock();
        await using var watcher = new LibraryWatcher(client, clock, NullLogger<LibraryWatcher>.Instance);
        var content = 0;
        var seen = new SemaphoreSlim(0);
        watcher.ContentChanged += () => Interlocked.Increment(ref content);
        watcher.StatusChanged += () => seen.Release();
        watcher.Start();
        watcher.Start();        // a second component asking changes nothing

        async Task SendAsync(IngestionStatus? status)
        {
            client.Statuses.Writer.TryWrite(status);
            Assert.True(await seen.WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken));
        }

        await SendAsync(new Idle(0, 0, 0));
        Assert.Equal(0, content);                               // nothing to show yet

        await SendAsync(new Processing(100, 10, 10, 0, 5, "none"));
        Assert.Equal(1, content);

        await SendAsync(new Processing(100, 20, 20, 0, 5, "none"));
        await SendAsync(new Processing(100, 30, 30, 0, 5, "none"));
        Assert.Equal(1, content);                               // too soon after the last one

        clock.Now += TimeSpan.FromSeconds(3);
        await SendAsync(new Processing(100, 40, 40, 0, 5, "none"));
        Assert.Equal(2, content);

        await SendAsync(new Idle(100, 100, 0));
        Assert.Equal(3, content);                               // the end of a scan is never held back

        await SendAsync(new Idle(100, 100, 0));
        Assert.Equal(3, content);                               // nothing changed

        await SendAsync(null);
        Assert.False(watcher.IsConnected);
        Assert.Equal(new Idle(100, 100, 0), watcher.Status);    // the last answer stays on screen

        await SendAsync(new Idle(100, 100, 0));
        Assert.True(watcher.IsConnected);
    }

    [Fact]
    public async Task The_grid_is_told_when_a_scan_found_a_file_gone_though_no_count_moved()
    {
        var client = new LibraryClient();
        await using var watcher = new LibraryWatcher(client, new Clock(), NullLogger<LibraryWatcher>.Instance);
        var content = 0;
        var seen = new SemaphoreSlim(0);
        watcher.ContentChanged += () => Interlocked.Increment(ref content);
        watcher.StatusChanged += () => seen.Release();
        watcher.Start();

        async Task SendAsync(IngestionStatus status)
        {
            client.Statuses.Writer.TryWrite(status);
            Assert.True(await seen.WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken));
        }

        await SendAsync(new Idle(1, 1, 0));
        Assert.Equal(1, content);

        // A photo's file is deleted: it stays in the catalog, marked missing, and nothing is thumbnailed.
        await SendAsync(new Scanning("Photos", 0));
        await SendAsync(new Processing(0, 0, 0, 0, 0, "none"));
        await SendAsync(new Idle(1, 1, 0, Changes: 1));
        Assert.Equal(2, content);

        await SendAsync(new Idle(1, 1, 0, Changes: 1));
        Assert.Equal(2, content);       // a scan that found nothing changed
    }

    [Fact]
    public async Task A_listener_that_throws_is_logged_once_and_neither_ends_the_watch_nor_keeps_the_others_from_hearing()
    {
        var client = new LibraryClient();
        var log = new ErrorLog();
        await using var watcher = new LibraryWatcher(client, TimeProvider.System, log, TimeSpan.FromMilliseconds(20));
        var (statuses, contents) = (0, 0);
        watcher.StatusChanged += () => throw new InvalidOperationException("touched from the wrong thread");
        watcher.StatusChanged += () => Interlocked.Increment(ref statuses);
        watcher.ContentChanged += () => throw new InvalidOperationException("touched from the wrong thread");
        watcher.ContentChanged += () => Interlocked.Increment(ref contents);
        watcher.Start();

        client.Statuses.Writer.TryWrite(new Idle(5, 5, 0));
        client.Statuses.Writer.TryWrite(new Idle(6, 6, 0));
        await UntilAsync(() => Volatile.Read(ref statuses) == 2);
        Assert.Equal(2, Volatile.Read(ref contents));
        Assert.Equal(new Idle(6, 6, 0), watcher.Status);

        // The other watch, of the volumes, goes on too.
        var looks = client.VolumeLooks;
        await UntilAsync(() => client.VolumeLooks >= looks + 2);
        foreach (var online in (bool[])[true, false])
        {
            lock (client.Volumes)
            {
                client.Volumes.Clear();
                client.Volumes.Add(LibraryClient.Volume(online, DateTimeOffset.UtcNow));
            }

            var before = Volatile.Read(ref contents);
            await UntilAsync(() => Volatile.Read(ref contents) == before + 1);
        }

        Assert.Equal(2, log.Errors);        // once for each that fails, however often it does
    }

    private sealed class FailingScreen
    {
        public void OnChanged() => throw new InvalidOperationException("this screen always fails");
    }

    // On its own, so that nothing in the test's frame still holds the screen afterwards.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference Screen, Action Leave) Open(LibraryWatcher watcher)
    {
        var screen = new FailingScreen();
        watcher.StatusChanged += screen.OnChanged;
        watcher.ContentChanged += screen.OnChanged;
        var weak = new WeakReference(screen);
        return (weak, () => Leave(watcher, weak));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Leave(LibraryWatcher watcher, WeakReference weak)
    {
        var screen = (FailingScreen)weak.Target!;
        watcher.StatusChanged -= screen.OnChanged;
        watcher.ContentChanged -= screen.OnChanged;
    }

    [Fact]
    public async Task A_screen_that_failed_is_let_go_of_once_it_stops_listening()
    {
        var client = new LibraryClient();
        var log = new ErrorLog();
        await using var watcher = new LibraryWatcher(client, TimeProvider.System, log, TimeSpan.FromMilliseconds(20));
        var (screen, leave) = Open(watcher);
        var statuses = 0;
        watcher.StatusChanged += () => Interlocked.Increment(ref statuses);
        watcher.Start();

        // The same method on both events is one listener that fails, and is logged once.
        client.Statuses.Writer.TryWrite(new Idle(5, 5, 0));
        client.Statuses.Writer.TryWrite(new Idle(6, 6, 0));
        await UntilAsync(() => Volatile.Read(ref statuses) == 2);
        Assert.Equal(1, log.Errors);

        leave();
        await UntilAsync(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return !screen.IsAlive;
        });

        // The others still hear.
        client.Statuses.Writer.TryWrite(new Idle(7, 7, 0));
        await UntilAsync(() => Volatile.Read(ref statuses) == 3);
        Assert.Equal(1, log.Errors);
    }

    private sealed class ErrorLog : ILogger
    {
        private int _errors;

        public int Errors => Volatile.Read(ref _errors);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error && exception is InvalidOperationException)
            {
                Interlocked.Increment(ref _errors);
            }
        }
    }
}
