using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Media;
using NeonSift.Engine.Power;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// Makes a browsable asset searchable: reads its cached preview, runs the image encoder and
/// stores the vector against the content hash. It never opens the original, so it works for
/// photos on an unplugged drive, and content that already has an embedding (a duplicate, a
/// moved file) is not embedded again.
/// <para>
/// Without a usable model the stage does nothing and the assets wait at "browsable"; that is
/// a normal state, not a failure.
/// </para>
/// </summary>
internal sealed partial class EmbedStage(
    CatalogDatabase database, Embedder embedder, IImageCodec codec, ThumbnailCache cache, EmbedThrottle throttle, ILogger<EmbedStage> logger) : IPipelineStage
{
    public const string PreviewUnreadable = EmbeddingStore.FailurePrefix + "preview unreadable";
    public const string InferenceFailed = EmbeddingStore.FailurePrefix + "inference failed";

    // Content being embedded right now, so two copies of one photo arriving together cost one inference.
    private readonly ConcurrentDictionary<UInt128, bool> _inFlight = new();
    private readonly SemaphoreSlim _modelLookup = new(1, 1);

    /// <summary>
    /// Inference failures in a row, with no success yet, after which the model is taken to be
    /// at fault rather than the photos. One is too few: the first photo tried may simply be
    /// one the model rejects, and that must not leave the whole library waiting for a restart.
    /// </summary>
    public const int FailuresBeforeGivingUp = 3;

    // Content that failed before anything had succeeded. Whether to blame it or the model is not known yet.
    private readonly Lock _verdict = new();
    private readonly List<byte[]> _undecided = [];
    private bool _hasEmbedded;
    private int _notLoaded;

    private long? _modelId;

    public string Name => "embed";

    // The backend runs one inference at a time, itself across several cores. The second
    // worker decodes and resizes the next preview meanwhile.
    public int Concurrency => 2;

    // Embedding is the slowest step. Browsing must not wait for it, so its queue takes
    // whatever the thumbnail stage hands over (an id is eight bytes).
    public bool HoldsBackEarlierStages => false;

    // The NPU may still be starting. A photo let past now would be left "browsable" until the next run.
    public Task ReadyAsync(CancellationToken cancellationToken) => embedder.Settled.WaitAsync(cancellationToken);

    public IReadOnlyList<long> FindPending(SqliteConnection connection) =>
        embedder.IsReady && throttle.Current.Pace != EmbedPace.Held ? EmbeddingStore.ListAwaitingEmbedding(connection) : [];

    public async ValueTask<long?> ProcessAsync(long assetId, PipelineRun run, CancellationToken cancellationToken)
    {
        // On battery saver, or with the machine too hot, the photo waits at "browsable" like
        // one with no model: the run that follows the change picks it up.
        if (!embedder.IsReady || throttle.Current.Pace == EmbedPace.Held)
        {
            return null;
        }

        var asset = database.Read(connection => AssetStore.Get(connection, assetId));
        if (asset is not { ContentHash: { } hash, PipelineState: PipelineState.Thumbnailed } ||
            asset.FailureReason?.StartsWith(EmbeddingStore.FailurePrefix, StringComparison.Ordinal) == true)
        {
            return null;
        }

        var modelId = await ModelIdAsync(cancellationToken).ConfigureAwait(false);

        if (database.Read(connection => EmbeddingStore.Has(connection, hash, modelId)))
        {
            var shared = await database.WriteAsync(
                (connection, transaction) => EmbeddingStore.MarkEmbedded(connection, transaction, hash), cancellationToken).ConfigureAwait(false);
            run.Counters.AddEmbedded(shared);
            return asset.AssetId;
        }

        var key = new UInt128(BitConverter.ToUInt64(hash, 0), BitConverter.ToUInt64(hash, 8));
        if (!_inFlight.TryAdd(key, true))
        {
            // Another worker has this content; when it stores the vector this asset becomes searchable with it.
            return null;
        }

        try
        {
            // Looked at again now that the content is this worker's: the other copy's worker
            // may have stored the vector and let go between the look above and the claim,
            // and embedding it a second time would be wasted work.
            if (database.Read(connection => EmbeddingStore.Has(connection, hash, modelId)))
            {
                var shared = await database.WriteAsync(
                    (connection, transaction) => EmbeddingStore.MarkEmbedded(connection, transaction, hash), cancellationToken).ConfigureAwait(false);
                run.Counters.AddEmbedded(shared);
                return asset.AssetId;
            }

            var started = Stopwatch.GetTimestamp();
            DecodedImage preview;
            try
            {
                preview = codec.Decode(cache.PathFor(hash, ThumbnailSize.Preview), "jpeg", ThumbnailSize.Preview.LongEdge());
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // The cache lost the preview. Send the content round the thumbnail stage again.
                await database.WriteAsync(
                    (connection, transaction) => AssetStore.RequeueThumbnails(connection, transaction, hash), cancellationToken).ConfigureAwait(false);
                LogPreviewLost(asset.AssetId);
                return null;
            }
            catch (ImageDecodeException ex) when (ex.InnerException is FileNotFoundException or DirectoryNotFoundException)
            {
                await database.WriteAsync(
                    (connection, transaction) => AssetStore.RequeueThumbnails(connection, transaction, hash), cancellationToken).ConfigureAwait(false);
                LogPreviewLost(asset.AssetId);
                return null;
            }
            catch (ImageDecodeException ex)
            {
                await FailAsync(hash, PreviewUnreadable, run, cancellationToken).ConfigureAwait(false);
                LogPreviewUnreadable(ex, asset.AssetId);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The engine's own disk had a problem; nothing is wrong with the photo. Next run tries again.
                LogPreviewNotRead(ex, asset.AssetId);
                return null;
            }

            var vector = new float[embedder.Dimensions];
            try
            {
                await embedder.EmbedImageAsync(preview.Pixels, vector, cancellationToken).ConfigureAwait(false);
            }
            catch (InferenceException ex)
            {
                bool blamePhoto, giveUp;
                lock (_verdict)
                {
                    // An encoder is let go of when it is not used and loaded again, so it can fail to load after
                    // many photos have gone well. That is no photo's doing, and a later success does not make it so.
                    blamePhoto = _hasEmbedded && !ex.IsLoadFailure;
                    if (ex.IsLoadFailure)
                    {
                        _notLoaded++;
                    }
                    else if (!blamePhoto)
                    {
                        _undecided.Add(hash);
                    }

                    giveUp = !blamePhoto && _undecided.Count + _notLoaded >= FailuresBeforeGivingUp;
                }

                LogInferenceFailed(ex, asset.AssetId);
                if (blamePhoto)
                {
                    await FailAsync(hash, InferenceFailed, run, cancellationToken).ConfigureAwait(false);
                }
                else if (giveUp)
                {
                    // Nothing has worked and several photos in a row have failed: the model or
                    // the backend is at fault. Say so once and stop, blaming no photo.
                    embedder.Disable(ex.Message);
                }

                return null;
            }

            // The model works, so whatever failed before this was the photo's doing.
            byte[][] blamed;
            lock (_verdict)
            {
                _hasEmbedded = true;
                _notLoaded = 0;
                blamed = [.. _undecided];
                _undecided.Clear();
            }

            foreach (var earlier in blamed)
            {
                await FailAsync(earlier, InferenceFailed, run, cancellationToken).ConfigureAwait(false);
            }

            var embedded = await database.WriteAsync(
                (connection, transaction) => EmbeddingStore.Save(connection, transaction, hash, modelId, vector), cancellationToken).ConfigureAwait(false);
            run.Counters.AddEmbedded(embedded);

            // On battery, or warm: as long again doing nothing, which halves the load. The
            // whole step is counted, not the model alone: on the NPU reading and resizing
            // the picture on the CPU is the larger part of it.
            await throttle.RestAsync(Stopwatch.GetElapsedTime(started), cancellationToken).ConfigureAwait(false);
            return asset.AssetId;
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }

    private async ValueTask<long> ModelIdAsync(CancellationToken cancellationToken)
    {
        if (_modelId is { } known)
        {
            return known;
        }

        await _modelLookup.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The start-up check (EmbeddingReconciler) settled which model is in use before the first run.
            _modelId ??= database.Read(connection => EmbeddingStore.ActiveModel(connection))?.ModelId
                ?? throw new InvalidOperationException("Photos cannot be embedded before the start-up check has recorded the model.");
            return _modelId.Value;
        }
        finally
        {
            _modelLookup.Release();
        }
    }

    private async Task FailAsync(byte[] hash, string reason, PipelineRun run, CancellationToken cancellationToken)
    {
        await database.WriteAsync(
            (connection, transaction) => EmbeddingStore.SetFailed(connection, transaction, hash, reason), cancellationToken).ConfigureAwait(false);
        run.Counters.AddFailed();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The cached preview of asset {AssetId} is gone; its thumbnail is made again before it is embedded")]
    private partial void LogPreviewLost(long assetId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The cached preview of asset {AssetId} cannot be decoded, so it is not embedded")]
    private partial void LogPreviewUnreadable(Exception exception, long assetId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the cached preview of asset {AssetId}; it is tried again on the next run")]
    private partial void LogPreviewNotRead(Exception exception, long assetId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The model could not embed asset {AssetId}")]
    private partial void LogInferenceFailed(Exception exception, long assetId);
}
