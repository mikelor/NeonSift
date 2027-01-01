using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using NeonSift.Contracts;
using NeonSift.Engine.Search;

namespace NeonSift.Engine.Api;

internal static class SearchEndpoints
{
    public static IEndpointRouteBuilder MapSearchEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/search", SearchAsync).WithName("Search").WithMetadata(new BodyLimit(MaxRequestBytes));
        return routes;
    }

    /// <summary>
    /// The longest search allowed is 500 characters, and a folder to search in 2,000 more, each
    /// up to six bytes when written as an escape. Kestrel's own limit is 30 MB, all of which
    /// would be read and parsed before the length check could refuse it.
    /// </summary>
    internal const long MaxRequestBytes = 32 * 1024;

    internal sealed record BodyLimit(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;

    /// <summary>
    /// Text or look-alike search. A POST because the query is a document of its own, not
    /// because anything changes: the request is only read, and nothing in it is a path.
    /// </summary>
    private static async Task<Results<Ok<SearchResponse>, JsonHttpResult<ApiError>>> SearchAsync(
        SearchRequest request, SearchService search, CancellationToken cancellationToken)
    {
        var outcome = await search.SearchAsync(request, cancellationToken);
        return outcome.Response is { } response
            ? TypedResults.Ok(response with { ByPlace = request.Filter is { IsByPlace: true } })
            : TypedResults.Json(outcome.Error!, NeonSiftJsonContext.Default.ApiError, statusCode: outcome.Status);
    }
}
