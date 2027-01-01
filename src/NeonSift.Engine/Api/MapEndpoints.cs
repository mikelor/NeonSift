using System.IO.Hashing;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Map;

namespace NeonSift.Engine.Api;

internal static class MapEndpoints
{
    public static IEndpointRouteBuilder MapMapEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/map", (HttpContext http, MapTiles map) => map.Status(withAddress: SystemEndpoints.AtTheComputer(http))).WithName("GetMap");
        routes.MapPost("/map", TurnOn).WithName("TurnMapOn");
        routes.MapDelete("/map", TurnOff).WithName("TurnMapOff");
        routes.MapPut("/map/server", UseServer).WithName("UseMapServer");
        routes.MapDelete("/map/server", UseOpenStreetMap).WithName("UseOpenStreetMap");
        routes.MapGet("/map/tiles/{zoom:int}/{x:int}/{y:int}", GetTileAsync).WithName("GetMapTile");
        routes.MapPost("/map/groups", ListGroups).WithName("ListMapGroups").WithMetadata(new SearchEndpoints.BodyLimit(SearchEndpoints.MaxRequestBytes));
        return routes;
    }

    /// <summary>The person at the computer agrees to the map's pictures being fetched. From then on a map that is looked at has the engine ask the server.</summary>
    private static Results<Ok<MapSetup>, JsonHttpResult<ApiError>> TurnOn(HttpContext http, MapTiles map) =>
        Change(http, map, () => map.TurnOn(), () => "The map was not turned on: NeonSift could not write to its data folder.");

    private static Results<Ok<MapSetup>, JsonHttpResult<ApiError>> TurnOff(HttpContext http, MapTiles map) =>
        Change(http, map, () => map.TurnOff(), () => "The map is off for now, but NeonSift could not write that to its data folder, so it may be on again at the next start.");

    /// <summary>
    /// The person at the computer chooses another server, for when OpenStreetMap's turns NeonSift
    /// away or they run their own. The map is then off until they say yes to that one. Nothing but
    /// this changes the address: NeonSift never does by itself, nor on anybody else's word.
    /// </summary>
    private static Results<Ok<MapSetup>, JsonHttpResult<ApiError>> UseServer(MapServerChoice choice, HttpContext http, MapTiles map) =>
        MapServer.Read(choice.Address, choice.Credit) switch
        {
            { Server: { } server } => Use(http, map, server),
            _ when !SystemEndpoints.AtTheComputer(http) => NotHere(),
            var (_, problem) => Refuse("invalid_server", problem!, StatusCodes.Status400BadRequest),
        };

    private static Results<Ok<MapSetup>, JsonHttpResult<ApiError>> UseOpenStreetMap(HttpContext http, MapTiles map) =>
        Use(http, map, MapServer.OpenStreetMap);

    private static Results<Ok<MapSetup>, JsonHttpResult<ApiError>> Use(HttpContext http, MapTiles map, MapServer server) =>
        Change(http, map, () => map.Use(server), () => map.IsUsing(server)
            ? "The map's server was changed and the map is off for now, but NeonSift could not write all of that to its data folder, so the map may be on again at the next start."
            : "The map's server was not changed: NeonSift could not write to its data folder.");

    private static Results<Ok<MapSetup>, JsonHttpResult<ApiError>> Change(HttpContext http, MapTiles map, Action change, Func<string> notSaved)
    {
        if (!SystemEndpoints.AtTheComputer(http))
        {
            return NotHere();
        }

        try
        {
            change();
            return TypedResults.Ok(map.Status(withAddress: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Refuse("not_saved", notSaved(), StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// One picture of the map. 409 (<c>map_off</c>) while the map is off; 503 when there is none
    /// to give for now, and <c>GET /map</c> says why.
    /// </summary>
    private static async Task<Results<FileContentHttpResult, NotFound, StatusCodeHttpResult, JsonHttpResult<ApiError>>> GetTileAsync(
        int zoom, int x, int y, HttpContext http, MapTiles map, CancellationToken cancellationToken)
    {
        if (!TileKey.TryCreate(zoom, x, y, out var key))
        {
            return TypedResults.NotFound();
        }

        if (await map.GetAsync(key, cancellationToken) is not { } tile)
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!map.IsOn)
            {
                return Refuse("map_off", "The map is off. It is turned on at the computer NeonSift runs on.", StatusCodes.Status409Conflict);
            }

            http.Response.Headers.RetryAfter = "10";
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        // A client may keep the picture and has to ask before it shows it again. The engine is on
        // the same network, the answer is then a short "not changed", and once the map is turned
        // off it is off on every device.
        http.Response.Headers.CacheControl = "private, no-cache";
        return TypedResults.File(tile.Picture, tile.MediaType, entityTag: new EntityTagHeaderValue($"\"{XxHash128.HashToUInt128(tile.Picture):x32}\""));
    }

    /// <summary>
    /// The photos of a view of the map, in groups. A POST because what is asked is too long for an address, and
    /// not because anything changes. It asks nothing of the map's server, so it answers whether or not the map is on.
    /// </summary>
    private static Results<Ok<MapGroups>, JsonHttpResult<ApiError>> ListGroups(MapView view, PlaceGroupLists groups)
    {
        var (answer, problem) = groups.Get(view);
        return answer is null ? Refuse("invalid_view", problem!, StatusCodes.Status400BadRequest) : TypedResults.Ok(answer);
    }

    private static JsonHttpResult<ApiError> NotHere() =>
        Refuse("local_only", "The map can only be turned on or off, or given another server, from the machine the engine runs on.", StatusCodes.Status403Forbidden);

    private static JsonHttpResult<ApiError> Refuse(string code, string message, int status) =>
        TypedResults.Json(new ApiError(code, message), NeonSiftJsonContext.Default.ApiError, statusCode: status);
}
