using System.Collections.Concurrent;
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
/// from ejecting a drive, and a network share may report nothing. Folders on those are scanned
/// every <see cref="UnwatchedScanMinutesKey"/> minutes while they are connected.
/// </para>
/// </summary>
internal sealed partial class LiveFolders(
    VolumeCatalog volumes,
    CatalogDatabase database,
    IngestionService ingestion,
    IFolderWatching watching,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<LiveFolders> logger) : BackgroundService
{
    /// <summary>"false" switches this off: folders are then scanned at start, when a drive returns and when asked.</summary>
    public const string EnabledKey = "Engine:LiveFolders";

    /// <summary>Minutes between scans for folders that are not watched; zero or less for never. 15 unless set.</summary>
    public const string UnwatchedScanMinutesKey = "Engine:UnwatchedScanMinutes";

    /// <summary>How long changes must have been quiet before the scan.</summary>
    internal static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    /// <summary>The longest a scan waits for changes that never go quiet.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(1);
    private const int TicksBetweenLooks = 5;

    private readonly Dictionary<string, IDisposable> _watches = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _refused = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _lost = new();
    private readonly Settling _settling = new(Quiet, Longest);
    private long _unwatchedScanned;
    private bool _unwatched;

    /// <summary>The folders watched now. For tests.</summary>
    internal IReadOnlyCollection<string> Watched => [.. _watches.Keys];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.Equals(configuration[EnabledKey], "false", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _unwatchedScanned = time.GetTimestamp();     // the scan at start-up covers them
        try
        {
            using var timer = new PeriodicTimer(s_tick, time);
            for (var tick = 0; ; tick++)
            {
                if (tick % TicksBetweenLooks == 0)
                {
                    await TryLookAsync(stoppingToken).ConfigureAwait(false);
                }

                Act();
                await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            foreach (var watch in _watches.Values)
            {
                watch.Dispose();
            }

            _watches.Clear();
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

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mayBeWatched = new Dictionary<Guid, bool>();
        var unwatched = false;
        foreach (var root in roots)
        {
            if (!mounts.TryGetValue(root.VolumeId, out var mount) || !known.TryGetValue(root.VolumeId, out var volume))
            {
                continue;       // away: watched again when it is back
            }

            if (!mayBeWatched.TryGetValue(root.VolumeId, out var may))
            {
                mayBeWatched[root.VolumeId] = may = watching.MayBeWatched(volume);
            }

            if (may)
            {
                wanted.Add(Path.Join(mount, root.RelativePath));
            }
            else
            {
                unwatched = true;
            }
        }

        foreach (var gone in _watches.Keys.Where(directory => !wanted.Contains(directory)).ToList())
        {
            Release(gone);
        }

        _refused.IntersectWith(wanted);
        foreach (var directory in wanted)
        {
            if (_watches.ContainsKey(directory))
            {
                continue;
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
                unwatched = true;
                if (_refused.Add(directory))
                {
                    LogNotWatched(ex);
                }
            }
        }

        _unwatched = unwatched;
    }

    /// <summary>Asks for a scan when one is due. Internal so tests need not wait for the timer.</summary>
    internal void Act()
    {
        var now = time.GetTimestamp();
        var scan = false;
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

        var minutes = configuration.GetValue(UnwatchedScanMinutesKey, 15.0);
        if (minutes > 0 && time.GetElapsedTime(_unwatchedScanned, now) >= TimeSpan.FromMinutes(minutes))
        {
            _unwatchedScanned = now;
            scan |= _unwatched;
        }

        if (scan)
        {
            ingestion.RequestScan();
        }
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not check which folders to watch")]
    private partial void LogLookFailed(Exception exception);
}
