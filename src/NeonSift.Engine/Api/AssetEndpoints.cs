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
        routes.MapGet("/assets/ids", ListAssetIds).WithName("ListAssetIds");
        routes.MapGet("/assets/batch", GetAssetBatchAsync).WithName("GetAssetBatch");
        routes.MapGet("/assets/filters", GetFilterChoices).WithName("GetFilterChoices");
        routes.MapGet("/assets/folders", GetSubfolders).WithName("GetSubfolders");
        routes.MapGet("/assets/{assetId:long}", GetAssetAsync).WithName("GetAsset");
        routes.MapGet("/duplicates", ListDuplicatesAsync).WithName("ListDuplicates");
        routes.MapGet("/thumbs/{key}", GetThumbnailAsync).WithName("GetThumbnail");
        return routes;
    }

    private static async Task<Results<Ok<AssetPage>, JsonHttpResult<ApiError>>> ListAssetsAsync(
        CatalogDatabase database, FilteredLists filtered, VolumeCatalog volumes, CancellationToken cancellationToken,
        int skip = 0, int take = 100, Guid[]? volumeId = null, string? folder = null, string[]? camera = null, string[]? fileType = null,
        DateOnly? capturedFrom = null, DateOnly? capturedTo = null, long? album = null, long[]? tag = null,
        double? west = null, double? south = null, double? east = null, double? north = null, string? group = null)
    {
        var filter = PhotoFilterRules.Normalize(new PhotoFilter(volumeId, folder, camera, fileType, capturedFrom, capturedTo, album, tag, Area(west, south, east, north), group));
        if (PhotoFilterRules.Problem(filter) is { } problem)
        {
            return Refused(problem);
        }

        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, MaxPageSize);

        var mounts = await volumes.GetMountsAsync(cancellationToken);
        var (rows, total, behind) = database.Read(connection =>
        {
            var (page, all) = filter == PhotoFilter.None
                ? (AssetStore.List(connection, skip, take), AssetStore.CountAll(connection))
                : filtered.Page(connection, filter, skip, take);
            return (page, all, PairStore.FilesBehind(connection, [.. page.Select(row => row.AssetId)]));
        });

        return TypedResults.Ok(new AssetPage([.. rows.Select(row => ToInfo(row, mounts.ContainsKey(row.VolumeId), behind.GetValueOrDefault(row.AssetId)))], total, skip, filter.IsByPlace));
    }

    /// <summary>
    /// The identifiers of a stretch of the list <see cref="ListAssetsAsync"/> pages, with the
    /// same filter and in the same order: for a selection made from one photo to another, which
    /// holds which photos they are and needs nothing else about them.
    /// <para>
    /// With <paramref name="from"/> and <paramref name="to"/> the stretch is the photos from the
    /// one to the other, both included, wherever the two are in the list now and whichever comes
    /// first; <paramref name="skip"/> and the total are then counted within it. Where the two
    /// are is looked up in the same reading as the identifiers, so a photo that moved since it
    /// was clicked is still the one the stretch ends at.
    /// </para>
    /// </summary>
    private static Results<Ok<AssetIdPage>, JsonHttpResult<ApiError>> ListAssetIds(
        CatalogDatabase database, FilteredLists filtered,
        int skip = 0, int take = 100, long? from = null, long? to = null,
        Guid[]? volumeId = null, string? folder = null, string[]? camera = null, string[]? fileType = null,
        DateOnly? capturedFrom = null, DateOnly? capturedTo = null, long? album = null, long[]? tag = null,
        double? west = null, double? south = null, double? east = null, double? north = null, string? group = null)
    {
        var filter = PhotoFilterRules.Normalize(new PhotoFilter(volumeId, folder, camera, fileType, capturedFrom, capturedTo, album, tag, Area(west, south, east, north), group));
        if (PhotoFilterRules.Problem(filter) is { } problem)
        {
            return Refused(problem);
        }

        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, AssetIdPage.MaxIds);

        long[] ends = [.. new[] { from, to }.OfType<long>().Distinct()];
        return TypedResults.Ok(database.Read(connection =>
        {
            if (filter != PhotoFilter.None)
            {
                // The whole filtered list is one reading already, and is kept between requests.
                var all = filtered.All(connection, filter);
                var (first, length, gone) = Between(ends, id => Array.IndexOf(all, id) is >= 0 and var place ? place : null, all.Length);
                return new AssetIdPage(
                    all.AsSpan((int)Math.Min(first + skip, all.Length), (int)Math.Clamp(length - skip, 0, take)).ToArray(), length, skip, Mark(all), gone, filter.IsByPlace);
            }

            // One reading for where the two photos are, the identifiers and the mark.
            using var snapshot = connection.BeginTransaction(deferred: true);
            var (count, mark) = AssetStore.ListMark(connection, snapshot);
            var stretch = Between(ends, id => AssetStore.PlaceOf(connection, id, snapshot), count);
            var ids = stretch.Length - skip > 0
                ? AssetStore.ListIds(connection, (int)(stretch.First + skip), (int)Math.Min(take, stretch.Length - skip), snapshot)
                : [];
            return new AssetIdPage(ids, stretch.Length, skip, mark, stretch.Gone);
        }));
    }

    // One with an edge missing is refused, as no number: answering with photos from everywhere would be worse.
    private static MapArea? Area(double? west, double? south, double? east, double? north) =>
        (west ?? south ?? east ?? north) is null ? null : new MapArea(west ?? double.NaN, south ?? double.NaN, east ?? double.NaN, north ?? double.NaN);

    // The stretch between two photos of a list, or the whole of it when none is named: where it
    // begins, how long it is, and which of the two the list does not hold (then it has no length).
    private static (long First, long Length, long[]? Gone) Between(long[] ends, Func<long, long?> placeOf, long total)
    {
        if (ends.Length == 0)
        {
            return (0, total, null);
        }

        var places = ends.Select(id => (Id: id, Place: placeOf(id))).ToArray();
        return places.Any(end => end.Place is null)
            ? (0, 0, [.. places.Where(end => end.Place is null).Select(end => end.Id)])
            : (places.Min(end => end.Place!.Value), places.Max(end => end.Place!.Value) - places.Min(end => end.Place!.Value) + 1, null);
    }

    // Another mark for another list: every identifier and where it stands goes into it.
    private static string Mark(long[] ids)
    {
        var hash = 14695981039346656037UL;
        foreach (var id in ids)
        {
            hash = unchecked((hash ^ (ulong)id) * 1099511628211UL);
        }

        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{ids.Length}.{hash:x}");
    }

    /// <summary>
    /// Photos by their identifiers, as the list gives them: what a command for selected photos
    /// needs to know of the ones the app holds only by identifier. At most
    /// <see cref="AssetBatch.MaxIds"/> at once.
    /// </summary>
    private static async Task<Ok<AssetBatch>> GetAssetBatchAsync(
        CatalogDatabase database, VolumeCatalog volumes, CancellationToken cancellationToken, long[]? id = null)
    {
        long[] asked = [.. (id ?? []).Take(AssetBatch.MaxIds)];
        var mounts = await volumes.GetMountsAsync(cancellationToken);
        var (rows, behind) = database.Read(connection => (AssetStore.ListByIds(connection, asked), PairStore.FilesBehind(connection, asked)));
        return TypedResults.Ok(new AssetBatch([.. rows.Select(row => ToInfo(row, mounts.ContainsKey(row.VolumeId), behind.GetValueOrDefault(row.AssetId)))]));
    }

    private static JsonHttpResult<ApiError> Refused(string problem) => TypedResults.Json(
        new ApiError("invalid_filter", problem), NeonSiftJsonContext.Default.ApiError, statusCode: StatusCodes.Status400BadRequest);

    /// <summary>The cameras and file types the library has, for a person to choose from.</summary>
    private static Ok<FilterChoices> GetFilterChoices(CatalogDatabase database) =>
        TypedResults.Ok(database.Read(AssetStore.ListFilterChoices));

    /// <summary>
    /// The folders directly inside a folder of a volume. Read from the catalog, never from the
    /// disk: a path that holds no cataloged photo, whatever it names, has no folders in it.
    /// </summary>
    private static Results<Ok<IReadOnlyList<string>>, JsonHttpResult<ApiError>> GetSubfolders(
        CatalogDatabase database, Guid volumeId, string? folder = null)
    {
        // The filter is made only to hold the folder to the same rules as one that is browsed.
        var filter = PhotoFilterRules.Normalize(new PhotoFilter([volumeId], folder));
        return PhotoFilterRules.Problem(filter) is { } problem
            ? Refused(problem)
            : TypedResults.Ok<IReadOnlyList<string>>(database.Read(c => AssetStore.ListSubfolders(c, volumeId, filter.Folder ?? string.Empty)));
    }

    private static async Task<Results<Ok<AssetDetail>, NotFound>> GetAssetAsync(
        long assetId, CatalogDatabase database, VolumeCatalog volumes, CancellationToken cancellationToken)
    {
        var mounts = await volumes.GetMountsAsync(cancellationToken);
        var found = database.Read(connection =>
        {
            var row = AssetStore.GetListing(connection, assetId);
            var label = row is null ? null : VolumeStore.ListVolumes(connection).FirstOrDefault(v => v.VolumeId == row.VolumeId)?.Label;
            IReadOnlyList<TagInfo> tags = row is null ? [] : [.. TagStore.OfAsset(connection, assetId).Select(TagEndpoints.ToInfo)];
            return (row, label, tags, behind: PairStore.FilesBehind(connection, [assetId]).GetValueOrDefault(assetId));
        });

        if (found.row is not { } asset)
        {
            return TypedResults.NotFound();
        }

        // The folder is relative to the volume: enough to find the file once the volume is
        // connected, without telling a client where on the engine's machine it is mounted.
        return TypedResults.Ok(new AssetDetail(
            ToInfo(asset, mounts.ContainsKey(asset.VolumeId), found.behind),
            found.label ?? string.Empty,
            Path.GetDirectoryName(asset.RelativePath) ?? string.Empty,
            asset.FileSizeBytes,
            found.tags));
    }

    /// <summary>
    /// The files whose contents are identical, in groups. The owner's only: it is not in the
    /// list of what a paired device may call (<see cref="TokenGate"/>), since what it is for,
    /// getting to each file, is done on the computer that holds them.
    /// </summary>
    private static async Task<Ok<DuplicatePage>> ListDuplicatesAsync(
        CatalogDatabase database, VolumeCatalog volumes, CancellationToken cancellationToken, int skip = 0, int take = 50)
    {
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, DuplicatePage.MaxGroups);

        var mounts = await volumes.GetMountsAsync(cancellationToken);
        // One snapshot for the three: a scan that commits between them would otherwise give
        // totals that are not those of the groups listed.
        var (groups, totals, labels) = database.Read(connection =>
        {
            using var snapshot = connection.BeginTransaction(deferred: true);
            return (
                AssetStore.ListDuplicates(connection, skip, take, snapshot),
                AssetStore.CountDuplicates(connection, snapshot),
                VolumeStore.ListVolumes(connection, snapshot).ToDictionary(volume => volume.VolumeId, volume => volume.Label));
        });

        // The folder is relative to the volume, as for one photo's details. What is listed here is files and not
        // photos, so nothing is said of a RAW beside one of them: neither that it is there nor its position.
        DuplicateCopy Copy((AssetListing File, string Modified) copy) => new(
            ToInfo(copy.File, mounts.ContainsKey(copy.File.VolumeId)),
            labels.GetValueOrDefault(copy.File.VolumeId) ?? string.Empty,
            Path.GetDirectoryName(copy.File.RelativePath) ?? string.Empty,
            DateTimeOffset.TryParse(copy.Modified, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var modified) ? modified : null);

        return TypedResults.Ok(new DuplicatePage(
            [.. groups.Select(group => new DuplicateGroup(group[0].File.FileSizeBytes, [.. group.Select(Copy)]))],
            totals.Groups, skip, totals.ExtraFiles, totals.ExtraBytes,
            string.Create(CultureInfo.InvariantCulture, $"{totals.Groups}.{totals.ExtraFiles}.{totals.ExtraBytes}.{totals.Mark}")));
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
        VolumeCatalog volumes,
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
        var (holders, requeued) = await database.WriteAsync(
            (connection, transaction) => AssetStore.RequeueThumbnails(connection, transaction, contentHash),
            cancellationToken);

        // "Come back shortly" is only true if an original is within reach. When every copy is
        // on a volume that is not connected, there is nothing to wait for: the thumbnail is
        // made when the volume returns, and until then the honest answer is that there is none.
        var mounts = await volumes.GetMountsAsync(cancellationToken);
        if (!holders.Exists(mounts.ContainsKey))
        {
            return TypedResults.NotFound();
        }

        // Only the request that queued it starts a scan; retries while it is being made do not.
        if (requeued > 0)
        {
            ingestion.RequestScan();
        }

        http.Response.Headers.RetryAfter = "5";
        return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>Where a photo's picture of one size is, or null while it has none.</summary>
    internal static string? PictureKey(AssetListing row, ThumbnailSize size) =>
        row.ContentHash is not null && row.PipelineState is (PipelineState.Thumbnailed or PipelineState.Embedded) ? ThumbnailCache.Key(row.ContentHash, size) : null;

    /// <param name="behind">The files kept behind this photo (the RAW of a RAW+JPEG pair), when it has any.</param>
    internal static AssetInfo ToInfo(AssetListing row, bool isVolumeOnline, List<BehindFile>? behind = null)
    {

        DateTime? capturedAt = null;
        if (row.CapturedAt is not null &&
            DateTime.TryParseExact(row.CapturedAt, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            capturedAt = parsed;    // camera wall-clock; Kind stays Unspecified, so the JSON carries no zone
        }

        // As on the map: what is no real position is none, and a pair has that of whichever file has one.
        var place = PhotoPlaces.Real(row.Latitude, row.Longitude)
            ?? behind?.OrderBy(file => file.AssetId).Select(file => PhotoPlaces.Real(file.Latitude, file.Longitude)).FirstOrDefault(real => real is not null);

        return new AssetInfo(
            row.AssetId,
            row.VolumeId,
            Path.GetFileName(row.RelativePath),
            row.MediaType,
            PictureKey(row, ThumbnailSize.Grid),
            PictureKey(row, ThumbnailSize.Preview),
            isVolumeOnline,
            row.IsMissing,
            capturedAt,
            row.CapturedAtOffsetMinutes,
            row.Width,
            row.Height,
            row.CameraMake,
            row.CameraModel,
            row.LensModel,
            place?.Latitude,
            place?.Longitude,
            row.FailureReason,
            IsSearchable: row.ContentHash is not null && row.PipelineState is PipelineState.Embedded,
            Paired: behind is null ? null : [.. behind.Select(file => new PairedFile(file.AssetId, Path.GetFileName(file.RelativePath), file.MediaType, file.FileSizeBytes, file.IsMissing))]);
    }
}
