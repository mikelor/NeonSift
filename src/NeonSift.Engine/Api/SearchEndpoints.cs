using Microsoft.AspNetCore.Http.HttpResults;
using NeonSift.Contracts;
using NeonSift.Engine.Search;

namespace NeonSift.Engine.Api;

internal static class SearchEndpoints
{
    public static IEndpointRouteBuilder MapSearchEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/search", SearchAsync).WithName("Search");
        return routes;
    }

    /// <summary>
    /// Text or look-alike search. A POST because the query is a document of its own, not
    /// because anything changes: the request is only read, and nothing in it is a path.
    /// </summary>
    private static async Task<Results<Ok<SearchResponse>, JsonHttpResult<ApiError>>> SearchAsync(
        SearchRequest request, SearchService search, CancellationToken cancellationToken)
    {
        var outcome = await search.SearchAsync(request, cancellationToken);
        return outcome.Response is { } response
            ? TypedResults.Ok(response)
            : TypedResults.Json(outcome.Error!, NeonSiftJsonContext.Default.ApiError, statusCode: outcome.Status);
    }
}
