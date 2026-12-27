using Microsoft.Data.Sqlite;
using NeonSift.Engine.Data;
using NeonSift.Engine.Media;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// Makes an asset browsable: one decode of the original yields its metadata and both
/// thumbnails. Content that already has thumbnails (a duplicate) is not decoded again.
/// <para>
/// Decoding is the most expensive step of ingestion (spike #26 measured it at roughly ten
/// times the NPU inference), so this stage sets the pace and runs on several workers. The
/// embedding stage (sprint 6) reads the cached preview, not the original, so each original is
/// still read only once.
/// </para>
/// </summary>
internal sealed partial class ThumbnailStage(
    CatalogDatabase database, IImageCodec codec, ThumbnailCache cache, ILogger<ThumbnailStage> logger) : IPipelineStage
{
    public string Name => "thumbnail";

    // CPU bound. Half the cores leaves room for the UI, searches and the other stages.
    public int Concurrency { get; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    public IReadOnlyList<long> FindPending(SqliteConnection connection) =>
        AssetStore.ListAwaitingThumbnail(connection, codec.DecodableMediaTypes);

    public async ValueTask<long?> ProcessAsync(long assetId, PipelineRun run, CancellationToken cancellationToken)
    {
        var asset = database.Read(connection => AssetStore.Get(connection, assetId));
        var awaiting = asset is { IsMissing: false, ContentHash: not null } &&
            (asset.PipelineState == PipelineState.Hashed ||
             (asset.PipelineState == PipelineState.Failed &&
              ThumbnailFailure.IsWorthRetrying(asset.FailureReason, codec.DecodableMediaTypes.Contains(asset.MediaType))));

        if (!awaiting || !run.TryGetMount(asset!.VolumeId, out var mountPath))
        {
            return null;
        }

        var hash = asset.ContentHash!;

        // Same content as an asset that is already browsable: share its thumbnails and metadata.
        if (cache.Contains(hash))
        {
            var copied = await database.WriteAsync(
                (connection, transaction) => AssetStore.CopyThumbnailed(connection, transaction, asset.AssetId, hash),
                cancellationToken).ConfigureAwait(false);
            if (copied)
            {
                run.Counters.AddThumbnailed();
                return asset.AssetId;
            }
        }

        DecodedImage image;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            image = codec.Decode(Path.Join(mountPath, asset.RelativePath), asset.MediaType, ThumbnailSize.Preview.LongEdge());
        }
        catch (ImageDecodeException ex)
        {
            // This file cannot be decoded here. Say why and carry on with the next one.
            await FailAsync(asset.AssetId, ThumbnailFailure.Describe(ex), run, cancellationToken).ConfigureAwait(false);
            LogCannotDecode(asset.AssetId, asset.MediaType, ex.Failure);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (run.IsVolumeGone(asset.VolumeId))
            {
                // Unplugged mid-run: the asset simply waits for the volume to come back.
                return null;
            }

            if (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                var marked = await database.WriteAsync(
                    (connection, transaction) => AssetStore.MarkMissing(connection, transaction, [(asset.AssetId, asset.RelativePath)]),
                    cancellationToken).ConfigureAwait(false);
                run.Counters.AddMissing(marked);
                return null;
            }

            await FailAsync(asset.AssetId, ThumbnailFailure.Describe(ex), run, cancellationToken).ConfigureAwait(false);
            LogUnreadable(ex, asset.AssetId);
            return null;
        }

        // Kept apart from the decode: a failure here is about the engine's own disk, and must
        // never be read as the photo being missing or unreadable.
        try
        {
            foreach (var size in ThumbnailSizes.All)
            {
                cache.Store(hash, size, codec.EncodeJpeg(image.Pixels, size.LongEdge()));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await FailAsync(asset.AssetId, ThumbnailFailure.DescribeNotStored(ex), run, cancellationToken).ConfigureAwait(false);
            LogNotStored(ex, asset.AssetId);
            return null;
        }

        var stored = await database.WriteAsync(
            (connection, transaction) => AssetStore.CompleteThumbnail(connection, transaction, asset.AssetId, hash, image),
            cancellationToken).ConfigureAwait(false);
        if (!stored)
        {
            // The file changed while it was being decoded; the scanner has sent it round again.
            return null;
        }

        run.Counters.AddThumbnailed();
        return asset.AssetId;
    }

    private async Task FailAsync(long assetId, string reason, PipelineRun run, CancellationToken cancellationToken)
    {
        await database.WriteAsync(
            (connection, transaction) => AssetStore.SetFailed(connection, transaction, assetId, reason),
            cancellationToken).ConfigureAwait(false);
        run.Counters.AddFailed();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "No thumbnail for asset {AssetId} ({MediaType}): {Failure}")]
    private partial void LogCannotDecode(long assetId, string mediaType, ImageDecodeFailure failure);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not write the thumbnail for asset {AssetId} to the cache; it is tried again on the next run")]
    private partial void LogNotStored(Exception exception, long assetId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read asset {AssetId} for its thumbnail; it is tried again on the next run")]
    private partial void LogUnreadable(Exception exception, long assetId);
}
