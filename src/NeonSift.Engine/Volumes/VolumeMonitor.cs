using NeonSift.Engine.Data;
using NeonSift.Engine.Ingestion;

namespace NeonSift.Engine.Volumes;

/// <summary>
/// Notices volumes arriving and leaving while the engine runs, and starts a scan when one
/// with watched folders comes back, so work that stopped when it was unplugged resumes.
/// <para>
/// This polls. Windows announces device changes through window messages
/// (<c>WM_DEVICECHANGE</c>) or <c>CM_Register_Notification</c>; the engine has no window, and
/// both report devices rather than volumes: a card reader keeps its drive letter and its
/// device when the card is pulled, and a network share never raises either. Asking "which
/// volumes are mounted" every few seconds covers all three cases with the code that already
/// identifies volumes, at the price of noticing a change a few seconds late.
/// </para>
/// </summary>
internal sealed partial class VolumeMonitor(
    VolumeCatalog volumes,
    CatalogDatabase database,
    IngestionService ingestion,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<VolumeMonitor> logger) : BackgroundService
{
    public const string PollSecondsKey = "Engine:VolumePollSeconds";

    private IReadOnlyDictionary<Guid, string>? _last;
    private HashSet<Guid> _knownLast = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Zero or less switches the watch off: returning volumes are then picked up only by
        // the next scan someone asks for. Online flags stay right either way, because
        // VolumeCatalog looks again by itself when its last look is old.
        var seconds = configuration.GetValue(PollSecondsKey, 5.0);
        if (seconds <= 0)
        {
            return;
        }

        try
        {
            // The first look only sets the baseline: the scan at start-up covers what is mounted now.
            await TryCheckAsync(stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds), time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await TryCheckAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    /// <summary>
    /// A look that cannot end the watch. A background service that throws stops the whole
    /// engine, and a drive or share in a strange state, at start-up as much as later, must
    /// not do that; the next look tries again.
    /// </summary>
    private async Task TryCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCheckFailed(ex);
        }
    }

    /// <summary>One look at the mounted volumes. Internal so tests need not wait for the timer.</summary>
    internal async Task CheckAsync(CancellationToken cancellationToken)
    {
        var now = await volumes.RefreshMountsAsync(cancellationToken).ConfigureAwait(false);
        var known = database.Read(connection => VolumeStore.ListVolumes(connection)).Select(volume => volume.VolumeId).ToHashSet();
        var (before, knownBefore) = (_last, _knownLast);
        (_last, _knownLast) = (now, known);
        if (before is null)
        {
            return;
        }

        // Arrived means it was known and away. A volume the catalog has only just learned of
        // (its first folder was added) is being scanned already.
        var arrived = now.Keys.Where(id => !before.ContainsKey(id) && knownBefore.Contains(id)).ToList();
        var left = before.Keys.Count(id => !now.ContainsKey(id));
        if (left > 0)
        {
            LogVolumesLeft(left);
        }

        if (arrived.Count == 0)
        {
            return;
        }

        LogVolumesArrived(arrived.Count);
        var watched = database.Read(connection => VolumeStore.ListRoots(connection)).Select(root => root.VolumeId).ToHashSet();
        if (arrived.Exists(watched.Contains))
        {
            ingestion.RequestScan();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} known volume(s) came online")]
    private partial void LogVolumesArrived(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} known volume(s) went offline; their photos stay browsable")]
    private partial void LogVolumesLeft(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not check which volumes are mounted")]
    private partial void LogCheckFailed(Exception exception);
}
