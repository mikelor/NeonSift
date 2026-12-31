using Microsoft.AspNetCore.Http.HttpResults;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Api;

/// <summary>
/// Tags (F2.13). Listing them is for anyone who may list photos, and a photo's own tags come
/// with its details; everything that changes one is the owner's, and is not on the list of
/// what a paired device may ask (<see cref="TokenGate.DeviceMay"/>). The photos of a tag are
/// the photo list with <see cref="PhotoFilter.Tags"/>. Every change is written durably before
/// it is answered. Nothing is written to a photo's file or beside it.
/// </summary>
internal static class TagEndpoints
{
    public static IEndpointRouteBuilder MapTagEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/tags", ListTags).WithName("ListTags");
        routes.MapPost("/tags/of", ListTagsOf).WithName("ListTagsOfPhotos");
        routes.MapPost("/tags/photos", AddPhotosAsync).WithName("AddTagPhotos");
        routes.MapPost("/tags/{tagId:long}/photos/remove", RemovePhotosAsync).WithName("RemoveTagPhotos");
        routes.MapPut("/tags/{tagId:long}", RenameTagAsync).WithName("RenameTag");
        routes.MapDelete("/tags/{tagId:long}", DeleteTagAsync).WithName("DeleteTag");
        return routes;
    }

    private static Ok<IReadOnlyList<TagInfo>> ListTags(CatalogDatabase database) =>
        TypedResults.Ok<IReadOnlyList<TagInfo>>(database.Read(connection => TagStore.List(connection).Select(ToInfo).ToList()));

    /// <summary>The tags on the photos named, each with how many of them it is on: what a selection can have taken off.</summary>
    private static Results<Ok<IReadOnlyList<TagInfo>>, JsonHttpResult<ApiError>> ListTagsOf(TagPhotosRequest request, CatalogDatabase database) =>
        TooMany(request) is { } refused
            ? refused
            : TypedResults.Ok<IReadOnlyList<TagInfo>>(database.Read(connection => TagStore.Of(connection, request.AssetIds).Select(ToInfo).ToList()));

    private static async Task<Results<Ok<TagPhotosResult>, JsonHttpResult<ApiError>>> AddPhotosAsync(
        TagPhotosRequest request, CatalogDatabase database, CancellationToken cancellationToken)
    {
        if (TooMany(request) is { } refused)
        {
            return refused;
        }

        if (NameProblem(request.Name) is { } problem)
        {
            return Refused("invalid_name", problem, StatusCodes.Status400BadRequest);
        }

        var name = Clean(request.Name)!;
        var (tagId, added, already, notFound) = await database.WriteDurablyAsync(
            (connection, transaction) => TagStore.Add(connection, transaction, name, request.AssetIds), cancellationToken);
        return TypedResults.Ok(new TagPhotosResult(added, already, notFound, Find(database, tagId)));
    }

    private static async Task<Results<Ok<TagPhotosResult>, NotFound, JsonHttpResult<ApiError>>> RemovePhotosAsync(
        long tagId, TagPhotosRequest request, CatalogDatabase database, CancellationToken cancellationToken)
    {
        if (TooMany(request) is { } refused)
        {
            return refused;
        }

        var done = await database.WriteDurablyAsync(
            (connection, transaction) => TagStore.Remove(connection, transaction, tagId, request.AssetIds), cancellationToken);
        return done is var (removed, notOn, notFound)
            ? TypedResults.Ok(new TagPhotosResult(removed, notOn, notFound, Find(database, tagId)))
            : TypedResults.NotFound();
    }

    private static async Task<Results<Ok<TagInfo>, NotFound, JsonHttpResult<ApiError>>> RenameTagAsync(
        long tagId, TagNameRequest request, CatalogDatabase database, CancellationToken cancellationToken)
    {
        if (NameProblem(request.Name) is { } problem)
        {
            return Refused("invalid_name", problem, StatusCodes.Status400BadRequest);
        }

        var name = Clean(request.Name)!;
        var renamed = await database.WriteDurablyAsync(
            (connection, transaction) => TagStore.Rename(connection, transaction, tagId, name), cancellationToken);
        return renamed switch
        {
            null => TypedResults.NotFound(),
            false => Refused("name_taken", $"There is a tag \"{name}\" already.", StatusCodes.Status409Conflict),
            _ => Find(database, tagId) is { } tag ? TypedResults.Ok(tag) : TypedResults.NotFound(),
        };
    }

    /// <summary>Removes the tag from every photo. No photo and no file is touched.</summary>
    private static async Task<Results<NoContent, NotFound>> DeleteTagAsync(long tagId, CatalogDatabase database, CancellationToken cancellationToken) =>
        await database.WriteDurablyAsync((connection, transaction) => TagStore.Delete(connection, transaction, tagId), cancellationToken)
            ? TypedResults.NoContent()
            : TypedResults.NotFound();

    private static TagInfo? Find(CatalogDatabase database, long? tagId) =>
        tagId is { } id && database.Read(connection => TagStore.Get(connection, id)) is { } tag ? ToInfo(tag) : null;

    internal static TagInfo ToInfo(TagRow tag) => new(tag.TagId, tag.Name, tag.Photos);

    /// <summary>Why a word cannot be a tag, as a sentence for a person; null when it can.</summary>
    // shortcut: the length is counted as .NET counts characters, so a tag of emoji is full at
    // about 25. A tag of nothing that shows (a zero-width space alone) is refused: it would be
    // an empty row nobody can tell from another. One that shows nothing between letters is let
    // through, since it is also what holds some emoji together.
    internal static string? NameProblem(string? name) => Clean(name) switch
    {
        null or "" => "A tag needs a word.",
        { Length: > TagInfo.MaxNameLength } => $"A tag can be up to {TagInfo.MaxNameLength} characters long.",
        var trimmed when trimmed.Any(char.IsControl) => "A tag cannot have line breaks or other control characters in it.",
        var trimmed when !trimmed.EnumerateRunes().Any(Shows) => "A tag needs a letter, a number or a sign that shows.",
        _ => null,
    };

    private static bool Shows(System.Text.Rune rune) =>
        System.Text.Rune.IsLetterOrDigit(rune) || System.Text.Rune.IsPunctuation(rune) || System.Text.Rune.IsSymbol(rune);

    /// <summary>A tag as it is stored: without the spaces around it, and each letter with an accent written the one way (NFC).</summary>
    internal static string? Clean(string? name) => name?.Trim().Normalize(System.Text.NormalizationForm.FormC);

    private static JsonHttpResult<ApiError>? TooMany(TagPhotosRequest request) =>
        request.AssetIds is null || request.AssetIds.Count > TagPhotosRequest.MaxPhotos
            ? Refused("too_many_photos", $"One request names at most {TagPhotosRequest.MaxPhotos} photos.", StatusCodes.Status400BadRequest)
            : null;

    private static JsonHttpResult<ApiError> Refused(string code, string message, int status) =>
        TypedResults.Json(new ApiError(code, message), NeonSiftJsonContext.Default.ApiError, statusCode: status);
}
