using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Api;

/// <summary>
/// Albums and tags as a file, and read back in (F2.14, #174). The engine is given no path and
/// opens no file: it answers with the file's text, and is sent a file's text. The app, on the
/// engine's machine, saves it and opens it where the person says. Both are for the person at
/// the computer only: not a paired device (they are not on the list in
/// <see cref="TokenGate.DeviceMay"/>), and not a web page open in a browser there.
/// </summary>
internal static partial class KeepEndpoints
{
    /// <summary>The largest file read in. 200,000 photos with long paths are under half of it.</summary>
    internal const long MaxFileBytes = 64 * 1024 * 1024;

    private static readonly string TooMuch = string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"There are more albums and tags than fit in one file NeonSift could read back in: at most {KeepFile.MaxPhotos:N0} photos in them, {KeepFile.MaxNames:N0} albums and as many tags. Nothing was saved.");

    private const string OnlyHere = "Albums and tags can only be exported and read back in from the machine the engine runs on.";

    // As the file is written: the names of the format, lines a person can read, and letters as they are, not as escapes.
    private static readonly NeonSiftJsonContext s_readable = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static IEndpointRouteBuilder MapKeepEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/keep/export", Export).WithName("ExportAlbumsAndTags");
        routes.MapPost("/keep/import", ImportAsync).WithName("ImportAlbumsAndTags");
        return routes;
    }

    private static Results<FileContentHttpResult, JsonHttpResult<ApiError>> Export(HttpContext http, CatalogDatabase database, TimeProvider time)
    {
        if (!SystemEndpoints.AtTheComputer(http))
        {
            return Refused("local_only", OnlyHere, StatusCodes.Status403Forbidden);
        }

        // No file is given out that could not be read back in: a backup that fails when it is needed is worse than none.
        var file = database.Read(connection => KeepStore.Export(connection, time.GetUtcNow()));
        var text = KeepStore.TooMuch(file) ? null : JsonSerializer.SerializeToUtf8Bytes(file, s_readable.KeepFile);
        return text is null || text.LongLength > MaxFileBytes
            ? Refused("too_much", TooMuch, StatusCodes.Status409Conflict)
            : TypedResults.Bytes(text, "application/json; charset=utf-8");
    }

    private static async Task<Results<Ok<KeepImportResult>, JsonHttpResult<ApiError>>> ImportAsync(
        HttpContext http, CatalogDatabase database, TimeProvider time, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (!SystemEndpoints.AtTheComputer(http))
        {
            return Refused("local_only", OnlyHere, StatusCodes.Status403Forbidden);
        }

        if (http.Request.ContentLength > MaxFileBytes)
        {
            return Refused("invalid_file", "The file is larger than NeonSift reads in.", StatusCodes.Status413PayloadTooLarge);
        }

        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = MaxFileBytes;
        }

        KeepFile? file;
        try
        {
            file = await JsonSerializer.DeserializeAsync(http.Request.Body, NeonSiftJsonContext.Default.KeepFile, cancellationToken);
        }
        catch (JsonException ex)
        {
            LogNotRead(loggers.CreateLogger(typeof(KeepEndpoints).FullName!), ex);
            return Refused("invalid_file", "This is not a file of albums and tags that NeonSift wrote, or it is damaged.", StatusCodes.Status400BadRequest);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Refused("invalid_file", "The file is larger than NeonSift reads in.", StatusCodes.Status413PayloadTooLarge);
        }

        if (KeepStore.Problem(file) is { } problem)
        {
            return Refused("invalid_file", problem, StatusCodes.Status400BadRequest);
        }

        var result = await database.WriteDurablyAsync(
            (connection, transaction) => KeepStore.Import(connection, transaction, file!, time.GetUtcNow()), cancellationToken);
        return TypedResults.Ok(result);
    }

    private static JsonHttpResult<ApiError> Refused(string code, string message, int status) =>
        TypedResults.Json(new ApiError(code, message), NeonSiftJsonContext.Default.ApiError, statusCode: status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A file of albums and tags could not be read: it is not the JSON NeonSift writes")]
    private static partial void LogNotRead(ILogger logger, Exception exception);
}
