using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Ingestion;

/// <summary>What a stage needs to know about the run it is part of.</summary>
internal sealed class PipelineRun(
    IReadOnlyDictionary<Guid, string> mounts, IngestionCounters counters, Func<Guid, string, bool> isStillMounted)
{
    private readonly ConcurrentDictionary<Guid, bool> _gone = new();

    /// <summary>Totals for the run.</summary>
    public IngestionCounters Counters { get; } = counters;

    /// <summary>Where a volume was mounted when the run started; false when it is offline.</summary>
    public bool TryGetMount(Guid volumeId, out string mountPath)
    {
        mountPath = string.Empty;
        return !_gone.ContainsKey(volumeId) && mounts.TryGetValue(volumeId, out mountPath!);
    }

    /// <summary>
    /// Call when reading a file failed, before blaming the file: if the volume itself has
    /// gone (unplugged mid-run), the file is neither missing nor damaged. Once a volume is
    /// found gone, the rest of the run leaves it alone.
    /// </summary>
    public bool IsVolumeGone(Guid volumeId)
    {
        if (_gone.ContainsKey(volumeId))
        {
            return true;
        }

        if (mounts.TryGetValue(volumeId, out var mountPath) && isStillMounted(volumeId, mountPath))
        {
            return false;
        }

        _gone[volumeId] = true;
        return true;
    }
}

/// <summary>
/// One step of the ingestion pipeline after discovery. The host gives each stage a bounded
/// queue and <see cref="Concurrency"/> workers. A stage stores its result before it returns,
/// so an interrupted run loses at most the assets that were in flight.
/// </summary>
internal interface IPipelineStage
{
    /// <summary>Short name for logs and failure reasons, for example "hash".</summary>
    string Name { get; }

    /// <summary>How many assets to work on at once.</summary>
    int Concurrency { get; }

    /// <summary>
    /// True (the default) when a full queue in front of this stage should slow the stages
    /// before it. A stage much slower than those before it, whose work is not needed for
    /// their result to be useful, says false and gets a queue without a bound.
    /// </summary>
    bool HoldsBackEarlierStages => true;

    /// <summary>
    /// Ends when the stage can be given work. Only this stage waits: the ones before it go on, and what
    /// they hand over waits in its queue.
    /// </summary>
    Task ReadyAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>The assets left for this stage by earlier runs. Called once in a run, when the stage is ready.</summary>
    IReadOnlyList<long> FindPending(SqliteConnection connection);

    /// <summary>
    /// Processes one asset. A problem with the file is recorded on the asset and must not
    /// throw; only cancellation and faults that stop the whole run may.
    /// </summary>
    /// <returns>The asset to hand to the next stage, or null when this asset stops here.</returns>
    ValueTask<long?> ProcessAsync(long assetId, PipelineRun run, CancellationToken cancellationToken);
}
