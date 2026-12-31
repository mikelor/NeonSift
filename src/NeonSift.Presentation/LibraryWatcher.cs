using Microsoft.Extensions.Logging;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// One live view of the engine for a whole screen session: the ingestion status stream and
/// which volumes are online. The status bar, the grid and the folder list all listen here,
/// so there is one connection to the engine however many of them are on screen.
/// <para>
/// The events are raised on background threads, and two can be raised at the same time. A
/// listener moves to its own window's thread before it touches anything on screen
/// (<c>InvokeAsync</c> in Blazor, the <c>DispatcherQueue</c> in WinUI). One that throws is
/// logged, once; the watch goes on and the other listeners still hear.
/// </para>
/// </summary>
public sealed partial class LibraryWatcher : IAsyncDisposable
{
    private static readonly TimeSpan s_contentInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan s_retryDelay = TimeSpan.FromSeconds(2);

    private readonly INeonSiftClient client;
    private readonly TimeProvider time;
    private readonly ILogger logger;
    private readonly TimeSpan _volumePoll;

    public LibraryWatcher(INeonSiftClient client, TimeProvider time, ILogger<LibraryWatcher> logger)
        : this(client, time, logger, TimeSpan.FromSeconds(5))
    {
    }

    /// <summary>For tests, which cannot wait five seconds between looks at the volumes.</summary>
    internal LibraryWatcher(INeonSiftClient client, TimeProvider time, ILogger logger, TimeSpan volumePoll)
    {
        this.client = client;
        this.time = time;
        this.logger = logger;
        _volumePoll = volumePoll;
    }

    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly HashSet<Action> _saidFailed = [];      // only of those still listening
    private Action? _statusChanged;
    private Action? _contentChanged;
    private Task? _running;
    private DateTimeOffset _lastContentChange = DateTimeOffset.MinValue;
    private (long Assets, long Browsable, int Thumbnailed, long Changes) _seen;
    private string? _volumeState;

    /// <summary>The latest status, or null before the first one arrives.</summary>
    public IngestionStatus? Status { get; private set; }

    /// <summary>False while the connection to the engine is down and being retried.</summary>
    public bool IsConnected { get; private set; } = true;

    /// <summary>Every volume the catalog knows, as of the last look.</summary>
    public IReadOnlyList<VolumeInfo> Volumes { get; private set; } = [];

    /// <summary>The status or the connection changed. Raised a few times a second at most.</summary>
    public event Action? StatusChanged
    {
        add => Listen(ref _statusChanged, value);
        remove => StopListening(ref _statusChanged, value);
    }

    /// <summary>
    /// What the grid shows may have changed: photos were added or became browsable, or a
    /// volume came or went. Raised every two seconds at most while a scan runs.
    /// </summary>
    public event Action? ContentChanged
    {
        add => Listen(ref _contentChanged, value);
        remove => StopListening(ref _contentChanged, value);
    }

    /// <summary>
    /// For the screen that added or removed a watched folder: what the tree shows has changed,
    /// and nothing the engine reports need say so. An empty folder on a drive already known
    /// changes no count and no drive.
    /// </summary>
    public void FoldersChanged() => Tell(_contentChanged);

    /// <summary>Starts listening, once. Safe to call from every component that needs it.</summary>
    public void Start()
    {
        lock (_gate)
        {
            _running ??= Task.WhenAll(WatchStatusAsync(), WatchVolumesAsync());
        }
    }

    private void Listen(ref Action? listeners, Action? listener)
    {
        lock (_gate)
        {
            listeners += listener;
        }
    }

    // A screen that has gone is let go of whole: this lives longer than any screen.
    private void StopListening(ref Action? listeners, Action? listener)
    {
        lock (_gate)
        {
            listeners -= listener;
            _saidFailed.RemoveWhere(failed => !IsListening(failed));
        }
    }

    private bool IsListening(Action listener) =>
        Among(_statusChanged, listener) || Among(_contentChanged, listener);

    private static bool Among(Action? listeners, Action listener)
    {
        foreach (var one in Delegate.EnumerateInvocationList(listeners))
        {
            if (one == listener)
            {
                return true;
            }
        }

        return false;
    }

    // A listener's mistake must not end the watch: nothing on screen would say that it had.
    private void Tell(Action? listeners)
    {
        foreach (var listener in Delegate.EnumerateInvocationList(listeners))
        {
            try
            {
                listener();
            }
            catch (Exception ex)
            {
                // Once for each: one that fails on every status would fill the log during a scan.
                // One that stopped listening while it was being told is not remembered.
                bool first;
                lock (_gate)
                {
                    first = !IsListening(listener) || _saidFailed.Add(listener);
                }

                if (first)
                {
                    LogListenerFailed(ex);
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A screen failed to take in a change of the library.")]
    private partial void LogListenerFailed(Exception ex);

    private async Task WatchStatusAsync()
    {
        // The client reconnects by itself, so this loop normally runs once. It is a loop so
        // that a failure the client does not absorb (a timeout, a malformed event) shows as
        // "not connected" and is tried again, instead of ending the watch for the session.
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await foreach (var status in client.WatchIngestionAsync(_stop.Token).ConfigureAwait(false))
                {
                    IsConnected = status is not null;
                    if (status is not null)
                    {
                        Status = status;
                        NoteContent(status);
                    }

                    Tell(_statusChanged);
                }

                return;     // the stream ended on its own: nothing more will come
            }
            catch (Exception ex) when (IsEngineTrouble(ex))
            {
                IsConnected = false;
                Tell(_statusChanged);
            }
            catch (OperationCanceledException)
            {
                return;     // the screen went away
            }

            if (!await PauseAsync(s_retryDelay).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    // A timeout surfaces as a cancellation that nobody here asked for; it is the engine being
    // slow, not the screen closing, and must not end a watch.
    private bool IsEngineTrouble(Exception ex) =>
        ex is HttpRequestException or IOException or System.Text.Json.JsonException
        || (ex is OperationCanceledException && !_stop.IsCancellationRequested);

    /// <summary>Waits; false when the screen went away meanwhile.</summary>
    private async Task<bool> PauseAsync(TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, time, _stop.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void NoteContent(IngestionStatus status)
    {
        // No discard arm: IngestionStatus is closed, so a new case has to be decided here.
        var now = status switch
        {
            // A scan that found a file gone, back or renamed moves no count; it says so by itself.
            Idle idle => (idle.Assets, idle.Browsable, 0, idle.Changes),
            Processing processing => (_seen.Assets, _seen.Browsable, processing.Thumbnailed, _seen.Changes),
            Scanning => _seen,
            Paused => _seen,
            Faulted => _seen,
        };

        if (now == _seen)
        {
            return;
        }

        // While thumbnails pour in, refresh at a steady pace, not once per status event.
        var moment = time.GetUtcNow();
        if (status is Idle || moment - _lastContentChange >= s_contentInterval)
        {
            _seen = now;
            _lastContentChange = moment;
            Tell(_contentChanged);
        }
    }

    private async Task WatchVolumesAsync()
    {
        do
        {
            try
            {
                var volumes = await client.GetVolumesAsync(_stop.Token).ConfigureAwait(false);
                var state = string.Join('|', volumes.Select(v => $"{v.VolumeId}:{v.IsOnline}"));
                Volumes = volumes;
                if (state != _volumeState)
                {
                    // The first look only records what is there; every change after it,
                    // including the first volume appearing in an empty catalog, is news.
                    var first = _volumeState is null;
                    _volumeState = state;
                    if (!first)
                    {
                        Tell(_contentChanged);
                    }
                }
            }
            catch (Exception ex) when (IsEngineTrouble(ex))
            {
                // The engine is away or slow; the status stream reports that. Keep the last
                // answer and look again next time.
            }
            catch (OperationCanceledException)
            {
                return;     // the screen went away
            }
        }
        while (await PauseAsync(_volumePoll).ConfigureAwait(false));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_running is not null)
        {
            try
            {
                await _running.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopping is what was asked for.
            }
        }

        _stop.Dispose();
    }
}
