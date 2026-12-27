using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Media;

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
    CatalogDatabase database, Embedder embedder, IImageCodec codec, ThumbnailCache cache, ILogger<EmbedStage> logger) : IPipelineStage
{
    public const string PreviewUnreadable = EmbeddingStore.FailurePrefix + "preview unreadable";
    public const string InferenceFailed = EmbeddingStore.FailurePrefix + "inference failed";

    // Content being embedded right now, so two copies of one photo arriving together cost one inference.
    private readonly ConcurrentDictionary<UInt128, bool> _inFlight = new();
    private readonly SemaphoreSlim _modelLookup = new(1, 1);

    private long? _modelId;
    private volatile bool _hasEmbedded;

    public string Name => "embed";

    // The backend runs one inference at a time, itself across several cores. The second
    // worker decodes and resizes the next preview meanwhile.
    public int Concurrency => 2;

    // Embedding is the slowest step. Browsing must not wait for it, so its queue takes
    // whatever the thumbnail stage hands over (an id is eight bytes).
    public bool HoldsBackEarlierStages => false;

    public IReadOnlyList<long> FindPending(SqliteConnection connection) =>
        embedder.IsReady ? EmbeddingStore.ListAwaitingEmbedding(connection) : [];

    public async ValueTask<long?> ProcessAsync(long assetId, PipelineRun run, CancellationToken cancellationToken)
    {
        if (!embedder.IsReady)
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
                if (!_hasEmbedded)
                {
                    // Nothing has worked yet: the model or the backend is at fault, not this
                    // photo. Say so once and stop, leaving every photo to wait.
                    embedder.Disable(ex.Message);
                    return null;
                }

                await FailAsync(hash, InferenceFailed, run, cancellationToken).ConfigureAwait(false);
                LogInferenceFailed(ex, asset.AssetId);
                return null;
            }

            _hasEmbedded = true;
            var embedded = await database.WriteAsync(
                (connection, transaction) => EmbeddingStore.Save(connection, transaction, hash, modelId, vector), cancellationToken).ConfigureAwait(false);
            run.Counters.AddEmbedded(embedded);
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
            var model = embedder.Model!;
            _modelId ??= await database.WriteAsync(
                (connection, transaction) => EmbeddingStore.EnsureActiveModel(connection, transaction, model.Id, model.Version, model.Dimensions),
                cancellationToken).ConfigureAwait(false);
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
