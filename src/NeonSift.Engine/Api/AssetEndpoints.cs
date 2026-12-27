using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Media;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Api;

internal static class AssetEndpoints
{
    private const int MaxPageSize = 500;

    public static IEndpointRouteBuilder MapAssetEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/assets", ListAssetsAsync).WithName("ListAssets");
        routes.MapGet("/thumbs/{key}", GetThumbnailAsync).WithName("GetThumbnail");
        return routes;
    }

    private static async Task<Ok<AssetPage>> ListAssetsAsync(
        CatalogDatabase database, VolumeCatalog volumes, CancellationToken cancellationToken, int skip = 0, int take = 100)
    {
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, MaxPageSize);

        var mounts = await volumes.GetMountsAsync(cancellationToken);
        var (rows, total) = database.Read(connection => (AssetStore.List(connection, skip, take), AssetStore.Count(connection).Assets));

        return TypedResults.Ok(new AssetPage([.. rows.Select(row => ToInfo(row, mounts.ContainsKey(row.VolumeId)))], total, skip));
    }

    /// <summary>
    /// Serves a cached thumbnail. The key is the only client input and is accepted only in the
    /// exact form the engine hands out (hex digits, underscore, size name), so no part of a
    /// request can steer the file path.
    /// </summary>
    private static async Task<Results<PhysicalFileHttpResult, NotFound, StatusCodeHttpResult>> GetThumbnailAsync(
        string key,
        HttpContext http,
        ThumbnailCache cache,
        CatalogDatabase database,
        IngestionService ingestion,
        CancellationToken cancellationToken)
    {
        if (!ThumbnailCache.TryParseKey(key, out var contentHash, out var size))
        {
            return TypedResults.NotFound();
        }

        var path = cache.PathFor(contentHash, size);
        if (File.Exists(path))
        {
            // A key names content, so what it returns never changes.
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            return TypedResults.PhysicalFile(path, "image/jpeg", entityTag: new EntityTagHeaderValue($"\"{key}\""));
        }

        // No file. If the catalog says this content has a thumbnail, the cache has lost it
        // (cleared by hand, disk trouble): make it again and tell the client to come back.
        var owners = await database.WriteAsync(
            (connection, transaction) => AssetStore.RequeueThumbnails(connection, transaction, contentHash),
            cancellationToken);
        if (owners == 0)
        {
            return TypedResults.NotFound();
        }

        ingestion.RequestScan();
        http.Response.Headers.RetryAfter = "5";
        return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    private static AssetInfo ToInfo(AssetListing row, bool isVolumeOnline)
    {
        var browsable = row.ContentHash is not null && row.PipelineState is (PipelineState.Thumbnailed or PipelineState.Embedded);

        DateTime? capturedAt = null;
        if (row.CapturedAt is not null &&
            DateTime.TryParseExact(row.CapturedAt, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            capturedAt = parsed;    // camera wall-clock; Kind stays Unspecified, so the JSON carries no zone
        }

        return new AssetInfo(
            row.AssetId,
            row.VolumeId,
            Path.GetFileName(row.RelativePath),
            row.MediaType,
            browsable ? ThumbnailCache.Key(row.ContentHash, ThumbnailSize.Grid) : null,
            browsable ? ThumbnailCache.Key(row.ContentHash, ThumbnailSize.Preview) : null,
            isVolumeOnline,
            row.IsMissing,
            capturedAt,
            row.CapturedAtOffsetMinutes,
            row.Width,
            row.Height,
            row.CameraMake,
            row.CameraModel,
            row.LensModel,
            row.Latitude,
            row.Longitude,
            row.FailureReason);
    }
}
