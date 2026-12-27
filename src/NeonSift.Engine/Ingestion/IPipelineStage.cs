using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Ingestion;

/// <summary>What a stage needs to know about the run it is part of.</summary>
/// <param name="Mounts">Where each online volume is mounted. A volume not listed is offline.</param>
/// <param name="Counters">Totals for the run.</param>
internal sealed record PipelineRun(IReadOnlyDictionary<Guid, string> Mounts, IngestionCounters Counters);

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

    /// <summary>The assets left for this stage by earlier runs. Called once when a run starts.</summary>
    IReadOnlyList<long> FindPending(SqliteConnection connection);

    /// <summary>
    /// Processes one asset. A problem with the file is recorded on the asset and must not
    /// throw; only cancellation and faults that stop the whole run may.
    /// </summary>
    /// <returns>The asset to hand to the next stage, or null when this asset stops here.</returns>
    ValueTask<long?> ProcessAsync(long assetId, PipelineRun run, CancellationToken cancellationToken);
}
