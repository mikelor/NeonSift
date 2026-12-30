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
    public async Task A_volume_coming_or_going_tells_the_grid_and_a_failed_look_does_not_end_the_watch()
    {
        var client = new LibraryClient();
        await using var watcher = new LibraryWatcher(client, TimeProvider.System, TimeSpan.FromMilliseconds(20));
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
        await using var watcher = new LibraryWatcher(client, clock);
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
}

/// <summary>A desktop shell that does what the test says.</summary>
