using System.Globalization;
using Microsoft.Data.Sqlite;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// Hashes new and changed files, and recognises a file that was moved or renamed: when the
/// hash belongs to a catalog entry on the same volume whose own file is gone, that entry is
/// pointed at the new location instead of the file being processed again.
/// </summary>
internal sealed partial class HashStage(CatalogDatabase database, IFileHasher hasher, ILogger<HashStage> logger) : IPipelineStage
{
    public string Name => "hash";

    // Mostly I/O bound; a few readers keep an SSD busy without thrashing a hard disk.
    public int Concurrency { get; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    public IReadOnlyList<long> FindPending(SqliteConnection connection) => AssetStore.ListAwaitingHash(connection);

    public async ValueTask<long?> ProcessAsync(long assetId, PipelineRun run, CancellationToken cancellationToken)
    {
        var asset = database.Read(connection => AssetStore.Get(connection, assetId));
        var awaitingHash = asset is { IsMissing: false } &&
            (asset.PipelineState == PipelineState.Discovered ||
             (asset.PipelineState == PipelineState.Failed && asset.ContentHash is null));

        if (!awaitingHash || !run.TryGetMount(asset!.VolumeId, out var mountPath))
        {
            // Already handled, gone, or on an offline volume (it stays pending for a later run).
            return null;
        }

        var path = Path.Join(mountPath, asset.RelativePath);
        byte[] hash;
        try
        {
            hash = await hasher.HashAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (run.IsVolumeGone(asset.VolumeId))
            {
                // Unplugged mid-run: the asset is neither missing nor damaged. It stays
                // pending and is picked up when the volume comes back.
                return null;
            }

            if (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Deleted or moved between the walk and now.
                var marked = await database.WriteAsync(
                    (connection, transaction) => AssetStore.MarkMissing(connection, transaction, [(asset.AssetId, asset.RelativePath)]),
                    cancellationToken).ConfigureAwait(false);
                run.Counters.AddMissing(marked);
                return null;
            }

            // Locked or unreadable. Record it and carry on with the next file; the next run
            // tries this one again. No path in the stored reason.
            var reason = string.Create(CultureInfo.InvariantCulture, $"{Name}: {ex.GetType().Name} (0x{ex.HResult:X8})");
            await database.WriteAsync(
                (connection, transaction) => AssetStore.SetFailed(connection, transaction, asset.AssetId, reason),
                cancellationToken).ConfigureAwait(false);
            run.Counters.AddFailed();
            LogHashFailed(ex, asset.AssetId);
            return null;
        }

        // A moved file: same content as an entry whose own file is no longer where it was.
        // The scan may not have reached the old location yet, so look at the disk as well.
        var relinkTo = database
            .Read(connection => AssetStore.FindByHash(connection, asset.VolumeId, hash, asset.AssetId))
            .FirstOrDefault(other => other.IsMissing || !File.Exists(Path.Join(mountPath, other.RelativePath)));

        var outcome = await database.WriteAsync(
            (connection, transaction) => AssetStore.CompleteHash(connection, transaction, asset, hash, relinkTo),
            cancellationToken).ConfigureAwait(false);

        switch (outcome)
        {
            case HashOutcome.Relinked:
                run.Counters.AddHashed();
                run.Counters.AddRelinked();
                LogRelinked(relinkTo!.AssetId);
                return relinkTo.AssetId;

            case HashOutcome.Hashed:
                run.Counters.AddHashed();
                return asset.AssetId;

            default:
                return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not hash asset {AssetId}; it is skipped until the next run")]
    private partial void LogHashFailed(Exception exception, long assetId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Asset {AssetId} was moved or renamed; relinked without reprocessing")]
    private partial void LogRelinked(long assetId);
}
