using System.Collections.Concurrent;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// Keeps the watched folders up to date while the engine runs (F2.15): a scan follows by itself
/// once changes under one of them have settled.
/// <para>
/// A change only ever asks for the scan there already is. The scan reads folder listings and
/// compares sizes and dates, so nothing has to be worked out from the changes themselves, and a
/// change that was missed, or reported twice, costs nothing: a rescan of 100,000 unchanged
/// files takes under a second. A file still being copied is read as it is; when the copy ends
/// its size or date changes, which is another change and another scan, and it is read again.
/// </para>
/// <para>
/// Only disks fixed in the machine are watched. A watch is an open handle, which stops Windows
/// from ejecting a drive, and a network share may report nothing. So that those are kept up to
/// date as well, and so that a change no watch reported is found, every connected folder is
/// scanned every <see cref="ScanEveryMinutesKey"/> minutes, watched or not.
/// </para>
/// <para>
/// The person can turn the watches off (<see cref="TurnAsync"/>); those scans go on.
/// </para>
/// </summary>
internal sealed partial class LiveFolders(
    VolumeCatalog volumes,
    CatalogDatabase database,
    IngestionService ingestion,
    IFolderWatching watching,
    FolderWatchingChoice choice,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<LiveFolders> logger) : BackgroundService
{
    /// <summary>"false" switches this off: folders are then scanned at start, when a drive returns and when asked.</summary>
    public const string EnabledKey = "Engine:LiveFolders";

    /// <summary>Minutes between scans of every connected folder, watched or not; zero or less for never. 15 unless set.</summary>
    public const string ScanEveryMinutesKey = "Engine:ScanEveryMinutes";

    private const double ScanEveryMinutes = 15;

    /// <summary>How long changes must have been quiet before the scan.</summary>
    internal static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    /// <summary>The longest a scan waits for changes that never go quiet.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(1);
    private const int TicksBetweenLooks = 5;

    private readonly Dictionary<string, IFolderWatch> _watches = new(StringComparer.OrdinalIgnoreCase);

    // Whether a volume may be watched, for as long as it stays connected: asked once, since asking opens the volume.
    private readonly Dictionary<Guid, bool> _mayBeWatched = [];
    private readonly TimeSpan _scanEvery = ScanEvery(configuration, logger);
    private readonly HashSet<string> _refused = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _lost = new();
    private readonly Settling _settling = new(Quiet, Longest);
    private readonly SemaphoreSlim _one = new(1, 1);        // the service's own looks, and a person's choice
    private readonly bool _offBySetting = string.Equals(configuration[EnabledKey], "false", StringComparison.OrdinalIgnoreCase);
    private bool _ended;
    private long _scanned = time.GetTimestamp();        // the scan at start-up is the first
    private bool _connected;
    private bool _scanNow;

    /// <summary>The folders watched now. For tests.</summary>
    internal IReadOnlyCollection<string> Watched => [.. _watches.Keys];

    /// <summary>Whether the folders are watched, and whether it is the setting that says they are not.</summary>
    public FolderWatching State => new(!_offBySetting && !choice.IsOff, _offBySetting, _offBySetting ? 0 : _scanEvery.TotalMinutes);

    /// <summary>
    /// Keeps the person's choice and carries it out before it returns: turned off, no folder is held open
    /// any longer, and one above a watched folder can be renamed.
    /// </summary>
    /// <exception cref="IOException">The choice could not be written down, and nothing changed. Or <see cref="UnauthorizedAccessException"/>.</exception>
    public async Task<FolderWatching> TurnAsync(bool on, CancellationToken cancellationToken)
    {
        await _one.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            choice.Set(on);
            if (!on)
            {
                ReleaseAll();
            }
            else if (!_offBySetting && !_ended)
            {
                await TryLookAsync(cancellationToken).ConfigureAwait(false);
            }

            return State;
        }
        finally
        {
            _one.Release();
        }
    }

    private void ReleaseAll()
    {
        foreach (var watch in _watches.Values)
        {
            watch.Dispose();
        }

        _watches.Clear();
    }

    public override void Dispose()
    {
        base.Dispose();
        _one.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_offBySetting)
        {
            return;
        }

        _scanned = time.GetTimestamp();
        try
        {
            using var timer = new PeriodicTimer(s_tick, time);
            for (var tick = 0; ; tick++)
            {
                await _one.WaitAsync(stoppingToken).ConfigureAwait(false);
                try
                {
                    if (tick % TicksBetweenLooks == 0)
                    {
                        await TryLookAsync(stoppingToken).ConfigureAwait(false);
                    }

                    Act();
                }
                finally
                {
                    _one.Release();
                }

                await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            await _one.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            _ended = true;
            ReleaseAll();
            _one.Release();
        }
    }

    /// <summary>A look that cannot end the service: a drive in a strange state is tried again at the next one.</summary>
    private async Task TryLookAsync(CancellationToken cancellationToken)
    {
        try
        {
            await LookAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLookFailed(ex);
        }
    }

    /// <summary>
    /// Brings the watches in line with the watched folders that are connected now: one that was
    /// added or whose drive returned is watched, one that was removed or whose drive left is let go.
    /// Internal so tests need not wait for the timer.
    /// </summary>
    internal async Task LookAsync(CancellationToken cancellationToken)
    {
        var mounts = await volumes.GetMountsAsync(cancellationToken).ConfigureAwait(false);
        var known = database.Read(connection => VolumeStore.ListVolumes(connection)).ToDictionary(volume => volume.VolumeId);
        var roots = database.Read(connection => VolumeStore.ListRoots(connection));

        foreach (var left in _mayBeWatched.Keys.Where(volume => !mounts.ContainsKey(volume)).ToList())
        {
            _mayBeWatched.Remove(left);
        }

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var connected = false;
        foreach (var root in roots)
        {
            if (!mounts.TryGetValue(root.VolumeId, out var mount) || !known.TryGetValue(root.VolumeId, out var volume))
            {
                continue;       // away: watched again when it is back
            }

            connected = true;
            if (choice.IsOff)
            {
                continue;
            }

            if (!_mayBeWatched.TryGetValue(root.VolumeId, out var may))
            {
                _mayBeWatched[root.VolumeId] = may = watching.MayBeWatched(volume);
            }

            if (may)
            {
                wanted.Add(Path.Join(mount, root.RelativePath));
            }
        }

        _connected = connected;

        foreach (var gone in _watches.Keys.Where(directory => !wanted.Contains(directory)).ToList())
        {
            Release(gone);
        }

        _refused.IntersectWith(wanted);
        foreach (var directory in wanted)
        {
            if (_watches.TryGetValue(directory, out var kept))
            {
                if (kept.IsStillThere())
                {
                    continue;
                }

                // Renamed, moved or replaced, and Windows said nothing: the watch is on some other
                // folder now. Its photos are no longer here, whatever is at this path instead.
                Release(directory);
                _scanNow = true;
                LogFolderMoved();
            }

            try
            {
                _watches[directory] = watching.Watch(directory, () => _settling.Changed(time.GetTimestamp()), () => _lost.Enqueue(directory));
                _refused.Remove(directory);

                // What changed between the last scan and now was seen by nobody.
                _settling.Changed(time.GetTimestamp());
                LogWatching(_watches.Count);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // The folder is gone or may not be opened. Said once; scanned with the others meanwhile.
                if (_refused.Add(directory))
                {
                    LogNotWatched(ex);
                }
            }
        }
    }

    /// <summary>Asks for a scan when one is due. Internal so tests need not wait for the timer.</summary>
    internal void Act()
    {
        if (!ingestion.StartUpScanAsked.IsCompleted)
        {
            // The scan at start-up is waiting for the search index, and one from here would run beside it after all.
            // What was seen is kept, and acted on when that scan has been asked for.
            return;
        }

        var now = time.GetTimestamp();
        var scan = _scanNow;
        _scanNow = false;
        while (_lost.TryDequeue(out var directory))
        {
            // What happened since the watch was lost is not known. The next look watches it again, if it is still there.
            if (_watches.ContainsKey(directory))
            {
                Release(directory);
                LogWatchLost();
                scan = true;
            }
        }

        scan |= _settling.Due(now, time);

        if (_scanEvery > TimeSpan.Zero && time.GetElapsedTime(_scanned, now) >= _scanEvery)
        {
            scan |= _connected;
        }

        if (scan)
        {
            _scanned = now;
            ingestion.RequestScan();
        }
    }

    /// <summary>Read once: a setting that is not a number must not stop the engine a second after it starts.</summary>
    private static TimeSpan ScanEvery(IConfiguration configuration, ILogger logger)
    {
        var text = configuration[ScanEveryMinutesKey];
        if (string.IsNullOrWhiteSpace(text))
        {
            return TimeSpan.FromMinutes(ScanEveryMinutes);
        }

        if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var minutes) &&
            double.IsFinite(minutes) && minutes < TimeSpan.MaxValue.TotalMinutes)
        {
            return TimeSpan.FromMinutes(Math.Max(minutes, 0));
        }

        LogSettingNotANumber(logger, ScanEveryMinutesKey, ScanEveryMinutes);
        return TimeSpan.FromMinutes(ScanEveryMinutes);
    }

    private void Release(string directory)
    {
        if (_watches.Remove(directory, out var watch))
        {
            watch.Dispose();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Watching {Count} folder(s) for changes")]
    private partial void LogWatching(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A watched folder cannot be watched for changes; it is scanned now and then instead")]
    private partial void LogNotWatched(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The watch on a folder was lost; scanning, and watching again if it is still there")]
    private partial void LogWatchLost();

    [LoggerMessage(Level = LogLevel.Information, Message = "A watched folder is no longer the folder that was watched (renamed, moved or replaced); scanning")]
    private partial void LogFolderMoved();

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Key} is not a number of minutes; using {Minutes}")]
    private static partial void LogSettingNotANumber(ILogger logger, string key, double minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not check which folders to watch")]
    private partial void LogLookFailed(Exception exception);
}
