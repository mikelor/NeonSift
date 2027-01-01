using Microsoft.AspNetCore.Http.HttpResults;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Api;

/// <summary>
/// Albums (F2.12). Listing them is for anyone who may list photos; everything that changes one
/// is the owner's, and is not on the list of what a paired device may ask
/// (<see cref="TokenGate.DeviceMay"/>). The photos of an album are the photo list with
/// <see cref="PhotoFilter.Album"/>. Every change is written durably before it is answered.
/// </summary>
internal static class AlbumEndpoints
{
    public static IEndpointRouteBuilder MapAlbumEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/albums", ListAlbumsAsync).WithName("ListAlbums");
        routes.MapPost("/albums", CreateAlbumAsync).WithName("CreateAlbum");
        routes.MapPut("/albums/{albumId:long}", RenameAlbumAsync).WithName("RenameAlbum");
        routes.MapDelete("/albums/{albumId:long}", DeleteAlbumAsync).WithName("DeleteAlbum");
        routes.MapPost("/albums/{albumId:long}/photos", AddPhotosAsync).WithName("AddAlbumPhotos");
        routes.MapPost("/albums/{albumId:long}/photos/remove", RemovePhotosAsync).WithName("RemoveAlbumPhotos");
        return routes;
    }

    private static async Task<Ok<IReadOnlyList<AlbumInfo>>> ListAlbumsAsync(
        CatalogDatabase database, VolumeCatalog volumes, CancellationToken cancellationToken)
    {
        var mounts = await volumes.GetMountsAsync(cancellationToken);
        IReadOnlyList<AlbumInfo> albums = database.Read(connection =>
            AlbumStore.List(connection).Select(album => ToInfo(connection, album, mounts)).ToList());
        return TypedResults.Ok(albums);
    }

    private static async Task<Results<Created<AlbumInfo>, JsonHttpResult<ApiError>>> CreateAlbumAsync(
        AlbumNameRequest request, CatalogDatabase database, VolumeCatalog volumes, TimeProvider time, CancellationToken cancellationToken)
    {
        if (NameProblem(request.Name) is { } problem)
        {
            return Refused("invalid_name", problem, StatusCodes.Status400BadRequest);
        }

        var name = Clean(request.Name)!;
        var albumId = await database.WriteDurablyAsync(
            (connection, transaction) => AlbumStore.Create(connection, transaction, name, time.GetUtcNow()), cancellationToken);
        return albumId is { } made && await FindAsync(database, volumes, made, cancellationToken) is { } album
            ? TypedResults.Created(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"/api/v1/albums/{made}"), album)
            : NameTaken(name);
    }

    private static async Task<Results<Ok<AlbumInfo>, NotFound, JsonHttpResult<ApiError>>> RenameAlbumAsync(
        long albumId, AlbumNameRequest request, CatalogDatabase database, VolumeCatalog volumes, CancellationToken cancellationToken)
    {
        if (NameProblem(request.Name) is { } problem)
        {
            return Refused("invalid_name", problem, StatusCodes.Status400BadRequest);
        }

        var name = Clean(request.Name)!;
        var renamed = await database.WriteDurablyAsync(
            (connection, transaction) => AlbumStore.Rename(connection, transaction, albumId, name), cancellationToken);
        return renamed switch
        {
            null => TypedResults.NotFound(),
            false => NameTaken(name),
            _ => await FindAsync(database, volumes, albumId, cancellationToken) is { } album ? TypedResults.Ok(album) : TypedResults.NotFound(),
        };
    }

    /// <summary>Deletes the album. No photo and no file is touched.</summary>
    private static async Task<Results<NoContent, NotFound>> DeleteAlbumAsync(long albumId, CatalogDatabase database, CancellationToken cancellationToken) =>
        await database.WriteDurablyAsync((connection, transaction) => AlbumStore.Delete(connection, transaction, albumId), cancellationToken)
            ? TypedResults.NoContent()
            : TypedResults.NotFound();

    private static async Task<Results<Ok<AlbumPhotosResult>, NotFound, JsonHttpResult<ApiError>>> AddPhotosAsync(
        long albumId, AlbumPhotosRequest request, CatalogDatabase database, VolumeCatalog volumes, TimeProvider time, CancellationToken cancellationToken)
    {
        if (TooMany(request) is { } refused)
        {
            return refused;
        }

        var done = await database.WriteDurablyAsync(
            (connection, transaction) => AlbumStore.Add(connection, transaction, albumId, request.AssetIds, time.GetUtcNow()), cancellationToken);
        return done is var (added, already, notFound) && await FindAsync(database, volumes, albumId, cancellationToken) is { } album
            ? TypedResults.Ok(new AlbumPhotosResult(added, already, notFound, album))
            : TypedResults.NotFound();
    }

    private static async Task<Results<Ok<AlbumPhotosResult>, NotFound, JsonHttpResult<ApiError>>> RemovePhotosAsync(
        long albumId, AlbumPhotosRequest request, CatalogDatabase database, VolumeCatalog volumes, CancellationToken cancellationToken)
    {
        if (TooMany(request) is { } refused)
        {
            return refused;
        }

        var done = await database.WriteDurablyAsync(
            (connection, transaction) => AlbumStore.Remove(connection, transaction, albumId, request.AssetIds), cancellationToken);
        return done is var (removed, notIn, notFound) && await FindAsync(database, volumes, albumId, cancellationToken) is { } album
            ? TypedResults.Ok(new AlbumPhotosResult(removed, notIn, notFound, album))
            : TypedResults.NotFound();
    }

    private static async Task<AlbumInfo?> FindAsync(CatalogDatabase database, VolumeCatalog volumes, long albumId, CancellationToken cancellationToken)
    {
        var mounts = await volumes.GetMountsAsync(cancellationToken);
        return database.Read(connection => AlbumStore.Get(connection, albumId) is { } album ? ToInfo(connection, album, mounts) : null);
    }

    private static AlbumInfo ToInfo(Microsoft.Data.Sqlite.SqliteConnection connection, AlbumRow album, IReadOnlyDictionary<Guid, string> mounts) => new(
        album.AlbumId,
        album.Name,
        album.Photos,
        album.CoverAssetId is { } cover && AssetStore.GetListing(connection, cover) is { } row ? AssetEndpoints.ToInfo(row, mounts.ContainsKey(row.VolumeId), PairStore.FilesBehind(connection, [cover]).GetValueOrDefault(cover)) : null,
        album.CreatedUtc);

    /// <summary>Why a name cannot be an album's, as a sentence for a person; null when it can.</summary>
    // shortcut: the length is counted as .NET counts characters, so a name of emoji is full at
    // about 50; and characters that show nothing (a zero-width joiner) are let through, since
    // they are also what holds some emoji together. Two names can then look alike and differ.
    internal static string? NameProblem(string? name) => Clean(name) switch
    {
        null or "" => "An album needs a name.",
        { Length: > AlbumInfo.MaxNameLength } => $"An album's name can be up to {AlbumInfo.MaxNameLength} characters long.",
        var trimmed when trimmed.Any(char.IsControl) => "An album's name cannot have line breaks or other control characters in it.",
        _ => null,
    };

    /// <summary>A name as it is stored: without the spaces around it, and each letter with an accent written the one way (NFC).</summary>
    internal static string? Clean(string? name) => name?.Trim().Normalize(System.Text.NormalizationForm.FormC);

    private static JsonHttpResult<ApiError>? TooMany(AlbumPhotosRequest request) =>
        request.AssetIds is null || request.AssetIds.Count > AlbumPhotosRequest.MaxPhotos
            ? Refused("too_many_photos", $"One request names at most {AlbumPhotosRequest.MaxPhotos} photos.", StatusCodes.Status400BadRequest)
            : null;

    private static JsonHttpResult<ApiError> NameTaken(string name) =>
        Refused("name_taken", $"There is an album named \"{name}\" already.", StatusCodes.Status409Conflict);

    private static JsonHttpResult<ApiError> Refused(string code, string message, int status) =>
        TypedResults.Json(new ApiError(code, message), NeonSiftJsonContext.Default.ApiError, statusCode: status);
}
