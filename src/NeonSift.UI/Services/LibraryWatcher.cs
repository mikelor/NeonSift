using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.UI.Services;

/// <summary>
/// One live view of the engine for a whole screen session: the ingestion status stream and
/// which volumes are online. The status bar, the grid and the folder list all listen here,
/// so there is one connection to the engine however many of them are on screen.
/// </summary>
public sealed class LibraryWatcher(INeonSiftClient client, TimeProvider time) : IAsyncDisposable
{
    private static readonly TimeSpan s_volumePoll = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_contentInterval = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private Task? _running;
    private DateTimeOffset _lastContentChange = DateTimeOffset.MinValue;
    private (long Assets, long Browsable, int Thumbnailed) _seen;
    private string _volumeState = string.Empty;

    /// <summary>The latest status, or null before the first one arrives.</summary>
    public IngestionStatus? Status { get; private set; }

    /// <summary>False while the connection to the engine is down and being retried.</summary>
    public bool IsConnected { get; private set; } = true;

    /// <summary>Every volume the catalog knows, as of the last look.</summary>
    public IReadOnlyList<VolumeInfo> Volumes { get; private set; } = [];

    /// <summary>The status or the connection changed. Raised a few times a second at most.</summary>
    public event Action? StatusChanged;

    /// <summary>
    /// What the grid shows may have changed: photos were added or became browsable, or a
    /// volume came or went. Raised every two seconds at most while a scan runs.
    /// </summary>
    public event Action? ContentChanged;

    /// <summary>Starts listening, once. Safe to call from every component that needs it.</summary>
    public void Start()
    {
        lock (_gate)
        {
            _running ??= Task.WhenAll(WatchStatusAsync(), WatchVolumesAsync());
        }
    }

    private async Task WatchStatusAsync()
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

                StatusChanged?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            // The screen went away.
        }
    }

    private void NoteContent(IngestionStatus status)
    {
        // No discard arm: IngestionStatus is closed, so a new case has to be decided here.
        var now = status switch
        {
            Idle idle => (idle.Assets, idle.Browsable, 0),
            Processing processing => (_seen.Assets, _seen.Browsable, processing.Thumbnailed),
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
            ContentChanged?.Invoke();
        }
    }

    private async Task WatchVolumesAsync()
    {
        try
        {
            while (true)
            {
                try
                {
                    var volumes = await client.GetVolumesAsync(_stop.Token).ConfigureAwait(false);
                    var state = string.Join('|', volumes.Select(v => $"{v.VolumeId}:{v.IsOnline}"));
                    Volumes = volumes;
                    if (state != _volumeState)
                    {
                        var first = _volumeState.Length == 0;
                        _volumeState = state;
                        if (!first)
                        {
                            ContentChanged?.Invoke();
                        }
                    }
                }
                catch (HttpRequestException)
                {
                    // The engine is away; the status stream reports that. Keep the last answer.
                }

                await Task.Delay(s_volumePoll, time, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The screen went away.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_running is not null)
        {
            await _running.ConfigureAwait(false);
        }

        _stop.Dispose();
    }
}
