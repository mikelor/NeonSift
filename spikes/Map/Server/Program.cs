using System.Diagnostics;
using System.Text.Json.Serialization;
using MapSpike;
using MapSpike.Server;
using Microsoft.Extensions.FileProviders;

string? Argument(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;

var index = new ClusterIndex(MadeUp.Places(int.Parse(Argument("--photos") ?? "100000")));
if (args.Contains("--bench"))
{
    Bench(index);
    return;
}

// osm asks OpenStreetMap; fake makes its own; off is a person who has not said yes.
var source = Argument("--tiles") ?? "off";
using var store = new TileStore(
    Argument("--keep") ?? Path.Combine(AppContext.BaseDirectory, "tiles"),
    Argument("--address") ?? "https://tile.openstreetmap.org/{z}/{x}/{y}.png",
    int.Parse(Argument("--budget") ?? "300"));

var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseUrls($"http://127.0.0.1:{Argument("--port") ?? "7399"}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, SpikeJson.Default));
var app = builder.Build();

app.MapGet("/map/tiles/{z:int}/{x:int}/{y:int}", async (int z, int x, int y, HttpContext context) =>
{
    if (z is < 0 or > 19 || x < 0 || y < 0 || x >= 1 << z || y >= 1 << z)
    {
        return Results.NotFound();
    }

    var key = new TileKey(z, x, y);
    var tile = source switch
    {
        "osm" => await store.GetAsync(key, context.RequestAborted),
        "fake" => new Tile(FakeTiles.Make(key), "made"),
        _ => null,
    };
    if (tile is null)
    {
        return Results.StatusCode(source == "off" ? StatusCodes.Status403Forbidden : StatusCodes.Status503ServiceUnavailable);
    }

    context.Response.Headers["X-Tile"] = tile.From;
    context.Response.Headers.CacheControl = "private, max-age=3600";
    return Results.Bytes(tile.Bytes, "image/png");
});

app.MapGet("/map/clusters", (double west, double south, double east, double north, int zoom, int? perTile) =>
{
    var (nw, se) = (WorldPoint.From(north, west), WorldPoint.From(south, east));
    return Results.Json(index.In(nw.X, nw.Y, se.X, se.Y, Math.Clamp(zoom, 0, 19), Math.Clamp(perTile ?? 4, 1, 16)), SpikeJson.Default.ClusterPage);
});

app.MapGet("/map/group", (string cells, int? take) =>
    index.Photos(cells, Math.Clamp(take ?? 200, 0, 1000)) is { } page ? Results.Json(page, SpikeJson.Default.PhotoPage) : Results.BadRequest());

app.MapGet("/map/photos", (double west, double south, double east, double north, int? take) =>
{
    var (nw, se) = (WorldPoint.From(north, west), WorldPoint.From(south, east));
    return Results.Json(index.Photos(nw.X, nw.Y, se.X, se.Y, Math.Clamp(take ?? 200, 0, 1000)), SpikeJson.Default.PhotoPage);
});

// Any folder of pictures, given out by number: the places are made up, so what is on them has nothing to do with where they are.
string[] pictures = Argument("--pictures") is { } folder ? [.. Directory.EnumerateFiles(folder, "*.jpg", SearchOption.AllDirectories).Take(5000).Order(StringComparer.Ordinal)] : [];
app.MapGet("/map/thumbs/{id:long}", (long id) => pictures.Length == 0 ? Results.NotFound() : Results.File(pictures[id * 7 % pictures.Length], "image/jpeg"));

app.MapGet("/map/source", () => $"{source}: {store.Asked} asked of the provider, {store.NotChanged} not changed, {store.BytesIn / 1024} KB in");

if (Argument("--web") is { } web)
{
    app.UseFileServer(new FileServerOptions { FileProvider = new PhysicalFileProvider(Path.GetFullPath(web)) });
}

app.Run();

static void Bench(ClusterIndex index)
{
    foreach (var (zoom, perTile) in ((int, int)[])[(2, 3), (2, 4), (7, 3), (12, 4)])
    {
        var (w, e) = zoom < 5 ? (-0.3, 1.2) : (0.155, 0.165);
        var groups = index.In(w, 0.3, e, 0.4, zoom, perTile);
        var wrong = groups.Clusters.Count(cluster => index.Photos(cluster.Cells, 0)!.Total != cluster.Count);
        Console.WriteLine($"zoom {zoom}, {perTile} a tile: {groups.Clusters.Count} groups, {wrong} whose photos do not add up; {groups.InView} in view, {groups.Clusters.Sum(cluster => cluster.Count)} in groups");
    }

    (string Name, double Lat, double Lon, double Zoom)[] views =
        [("whole world", 20, 0, 2.3), ("a continent", 48, 10, 5), ("a region", 47.6, -122.3, 8), ("the largest city", 47.61, -122.33, 11), ("its streets", 47.61, -122.33, 15), ("across the date line", -17, 180, 5)];
    foreach (var (name, latitude, longitude, zoom) in views)
    {
        // With half a view of room on each side, as a view asks.
        var view = new Viewport(WorldPoint.From(latitude, longitude), zoom, 2 * 1600, 2 * 1000);
        List<double> times = [];
        ClusterPage page = null!;
        var json = 0;
        for (var i = 0; i < 300; i++)
        {
            var started = Stopwatch.GetTimestamp();
            page = index.In(view.West, Math.Max(0, view.North), view.East, Math.Min(1, view.South), (int)zoom);
            json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(page, SpikeJson.Default.ClusterPage).Length;
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        times.Sort();
        Console.WriteLine($"{index.Count} places, {name}: median {times[150]:F2} ms, 95 in 100 {times[285]:F2} ms; {page.InView} photos in {page.Clusters.Count} markers, {json / 1024} KB");
    }
}

[JsonSerializable(typeof(ClusterPage))]
[JsonSerializable(typeof(PhotoPage))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class SpikeJson : JsonSerializerContext;
