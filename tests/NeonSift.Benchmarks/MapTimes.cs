using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Map;

namespace NeonSift.Benchmarks;

/// <summary>
/// How long the groups of a view of the map take at 100,000 photos, with each kind of filter and
/// while a scan writes, and the grid within an area (design 5.2, F2.4, #248). "First" is the first
/// view after the catalog changed, which reads the positions and the filter again; "zoomed" is the
/// first at another zoom; "moved" is the same zoom a little to the side, which is what dragging
/// asks for. The catalog is made up and written to the temp folder.
/// <para>Run with: <c>dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-map [--count 100000]</c></para>
/// </summary>
internal static class MapTimes
{
    private const int Rounds = 21;

    public static async Task<int> RunAsync(string[] args)
    {
        var count = args is ["--count", var text] ? int.Parse(text, CultureInfo.InvariantCulture) : 100_000;
        var data = Path.Combine(Path.GetTempPath(), $"neonsift-map-{Guid.NewGuid():N}");
        try
        {
            await using var database = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
            var volume = Guid.NewGuid();
            await FilterPages.FillAsync(database, [volume, Guid.NewGuid(), Guid.NewGuid()], count);
            await PlaceAsync(database);
            var (album, tag) = await MarkAsync(database);

            var europe = new MapArea(-12, 35, 32, 60);
            (string Name, PhotoFilter Filter)[] filters =
            [
                ("no filter", PhotoFilter.None),
                ("volume", new([volume])),
                ("folder, one year", new([volume], @"Users\someone\Pictures\2018")),
                ("camera", new(Cameras: ["Canon EOS R5"])),
                ("any RAW", new(FileTypes: [PhotoFilter.AnyRaw])),
                ("dates, 8 years", new(CapturedFrom: new DateOnly(2012, 1, 1), CapturedTo: new DateOnly(2019, 12, 31))),
                ("album of 20,000", new(Album: album)),
                ("tag on 20,000", new(Tags: [tag])),
                ("area", new(Area: europe)),
                ("every filter", new([volume], @"Users\someone\Pictures", ["Canon EOS R5", "Apple iPhone 12"], ["jpeg", PhotoFilter.AnyRaw], new DateOnly(2012, 1, 1), new DateOnly(2019, 12, 31), album, [tag], europe)),
            ];

            Console.WriteLine($"{count:N0} photos, milliseconds: median (slowest) of {Rounds}");
            Console.WriteLine($"{"filter",-20}{"photos",9}{"groups",8}{"first",16}{"zoomed",16}{"moved",16}");
            foreach (var (name, filter) in filters)
            {
                var (_, _, lists) = Fresh(database);
                var all = lists.Get(View(europe, 4, filter)).Answer!;
                var zoom = 0;
                var step = 0;
                Console.WriteLine($"{name,-20}{all.Placed,9:N0}{all.Groups.Count,8:N0}" +
                    $"{FilterPages.Time(() => Fresh(database).Groups.Get(View(europe, 4, filter))),16}" +
                    $"{FilterPages.Time(() => lists.Get(View(europe, 3 + (zoom++ % 3), filter))),16}" +
                    $"{FilterPages.Time(() => lists.Get(View(europe with { West = europe.West + (++step * 0.1) }, 4, filter))),16}");
            }

            Console.WriteLine($"{"zoom",-20}{"all groups",17}{"in view",8}{"zoomed",16}");
            foreach (var zoom in new[] { 1, 4, 8, 12, 16, 19, 22 })
            {
                var (places, filtered, lists) = Fresh(database);
                var (wide, high) = (360 * 7.5 / (1 << zoom), 180 * 4.2 / (1 << zoom));
                var area = wide >= 360 ? MapArea.World : new MapArea(8 - (wide / 2), 48 - (high / 2), 8 + (wide / 2), 48 + (high / 2));
                var all = database.Read(c => new PlaceGroups(places.Get(c), filtered.All(c, PhotoFilter.None), 3L << zoom)).Count;
                Console.WriteLine($"{zoom,-20}{all,17:N0}{lists.Get(View(area, zoom, null)).Answer!.Groups.Count,8:N0}" +
                    $"{FilterPages.Time(() => new PlaceGroupLists(database, filtered, places).Get(View(area, zoom, null))),16}");
            }

            Parts(database);
            Grid(database, europe);
            Within(database, europe);
            InView(database, europe);
            await WhileWritingAsync(database, europe);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(data))
            {
                Directory.Delete(data, recursive: true);
            }
        }

        return 0;
    }

    private static MapView View(MapArea area, int zoom, PhotoFilter? filter) => new(area, zoom, filter);

    private static (PhotoPlaces Places, FilteredLists Filtered, PlaceGroupLists Groups) Fresh(CatalogDatabase database)
    {
        var places = new PhotoPlaces(database);
        var filtered = new FilteredLists(database, places);
        return (places, filtered, new PlaceGroupLists(database, filtered, places));
    }

    private static void Parts(CatalogDatabase database)
    {
        var (places, filtered, _) = Fresh(database);
        Console.WriteLine($"of a first view: the positions {FilterPages.Time(() => database.Read(c => new PhotoPlaces(database).Get(c)))}, " +
            $"the library's list {FilterPages.Time(() => database.Read(c => new FilteredLists(database, places).All(c, PhotoFilter.None)))}, " +
            $"the groups {FilterPages.Time(() => database.Read(c => new PlaceGroups(places.Get(c), filtered.All(c, PhotoFilter.None), 3 << 4)))}");
    }

    private static void Grid(CatalogDatabase database, MapArea area)
    {
        var (places, kept, lists) = Fresh(database);
        var group = lists.Get(View(area, 4, null)).Answer!.Groups[0];
        foreach (var (name, filter) in new[] { ("an area", new PhotoFilter(Area: area)), ("a group", new PhotoFilter(Group: group.Id)), ("an area and a camera", new PhotoFilter(Cameras: ["Canon EOS R5"], Area: area)) })
        {
            var total = (int)database.Read(c => kept.Page(c, filter, 0, 100)).Total;
            string Page(Func<FilteredLists> from, int skip) => FilterPages.Time(() => database.Read(c => from().Page(c, filter, skip, 100)));
            Console.WriteLine($"grid, {name}, {total:N0} photos: first {Page(() => new FilteredLists(database, new PhotoPlaces(database)), 0)}, start {Page(() => kept, 0)}, middle {Page(() => kept, total / 2)}, end {Page(() => kept, Math.Max(0, total - 100))}");
        }
    }

    // What an area adds to a search: which photos are in it. Comparing them is the search's own cost, and less with fewer to compare.
    private static void Within(CatalogDatabase database, MapArea area)
    {
        var (places, filtered, _) = Fresh(database);
        var (table, all) = database.Read(c => (places.Get(c), filtered.All(c, PhotoFilter.None)));
        foreach (var (name, filter) in new[] { ("an area", new PhotoFilter(Area: area)), ("the whole world", new PhotoFilter(Area: MapArea.World)) })
        {
            Console.WriteLine($"which photos are in {name}: for a search, {table.Within(filter).Count:N0} photos {FilterPages.Time(() => table.Within(filter))}; of the library's list, in its order {FilterPages.Time(() => table.Within(filter, all))}");
        }
    }

    // What the strip that follows the map asks for each time the map rests: the first page of an area never asked for before.
    private static void InView(CatalogDatabase database, MapArea area)
    {
        foreach (var (name, filter) in new[] { ("no filter", PhotoFilter.None), ("a camera", new PhotoFilter(Cameras: ["Canon EOS R5"])) })
        {
            foreach (var (size, wide, high) in new[] { ("the world", 340.0, 150.0), ("Europe", area.East - area.West, area.North - area.South), ("a town", 0.1, 0.05) })
            {
                var (_, kept, _) = Fresh(database);
                var step = 0;
                PhotoFilter Next()
                {
                    var (west, south) = (size == "the world" ? -175 : size == "Europe" ? area.West : 8, size == "the world" ? -75 : size == "Europe" ? area.South : 48);
                    var by = ++step * wide / 1000;
                    return filter with { Area = new MapArea(west + by, south, west + by + wide, south + high) };
                }

                (List<AssetListing> Rows, long Total) Page(FilteredLists lists) => database.Read(c => lists.Page(c, Next(), 0, 100));
                var photos = Page(kept).Total;
                Console.WriteLine($"in view at rest, {name}, {size}, {photos:N0} photos: after a drag {FilterPages.Time(() => Page(kept))}, after a change {FilterPages.Time(() => Page(Fresh(database).Filtered))}");
            }
        }
    }

    // As a scan writes: a piece of work for every few photos, each with what was read from the file.
    private static async Task WhileWritingAsync(CatalogDatabase database, MapArea area)
    {
        using var stop = new CancellationTokenSource();
        var written = 0;
        var writing = Task.Run(async () =>
        {
            var random = new Random(9);
            while (!stop.IsCancellationRequested)
            {
                await database.WriteAsync((connection, transaction) =>
                {
                    using var update = connection.Command("UPDATE Assets SET Latitude = Latitude + 0.00001, CapturedAt = CapturedAt WHERE AssetId = @id;", transaction);
                    update.With("@id", random.Next(1, 90_000)).ExecuteNonQuery();
                }, CancellationToken.None);
                written++;
                await Task.Delay(1);
            }
        });

        var (_, filtered, lists) = Fresh(database);
        var step = 0;
        foreach (var (name, filter) in new[] { ("no filter", PhotoFilter.None), ("one camera", new PhotoFilter(Cameras: ["Canon EOS R5"])) })
        {
            var (before, started) = (written, Stopwatch.GetTimestamp());
            var moved = FilterPages.Time(() => lists.Get(View(area with { West = area.West + (++step * 0.1) }, 4, filter)));
            Console.WriteLine($"while a scan writes ({(written - before) / Stopwatch.GetElapsedTime(started).TotalSeconds:N0} writes a second), {name}: {moved}");
        }

        Console.WriteLine($"while a scan writes, a page of the grid in an area: {FilterPages.Time(() => database.Read(c => filtered.Page(c, new PhotoFilter(Area: area), 0, 100)))}");
        await stop.CancelAsync();
        await writing;
    }

    // As people take photos: nine in ten around some sixty places, most at a few of them, and one in ten anywhere; one in eight has no position.
    private static Task PlaceAsync(CatalogDatabase database) => database.WriteAsync((connection, transaction) =>
    {
        var random = new Random(3);
        var homes = Enumerable.Range(0, 60).Select(i => i < 40
            ? (Latitude: 36 + (random.NextDouble() * 23), Longitude: -9 + (random.NextDouble() * 38))
            : (Latitude: -45 + (random.NextDouble() * 105), Longitude: -180 + (random.NextDouble() * 360))).ToArray();
        long[] ids;
        using (var all = connection.Command("SELECT AssetId FROM Assets ORDER BY AssetId;", transaction))
        {
            using var reader = all.ExecuteReader();
            var found = new List<long>();
            while (reader.Read())
            {
                found.Add(reader.GetInt64(0));
            }

            ids = [.. found];
        }

        using var place = connection.Command("UPDATE Assets SET Latitude = @latitude, Longitude = @longitude WHERE AssetId = @id;", transaction);
        var (latitude, longitude, row) = (place.Parameters.Add("@latitude", SqliteType.Real), place.Parameters.Add("@longitude", SqliteType.Real), place.Parameters.Add("@id", SqliteType.Integer));
        foreach (var id in ids)
        {
            if (random.Next(8) == 0)
            {
                continue;
            }

            var home = homes[(int)(homes.Length * Math.Pow(random.NextDouble(), 3))];
            var spread = Math.Pow(random.NextDouble(), 4) * 1.5;
            var turn = random.NextDouble() * 2 * Math.PI;
            (latitude.Value, longitude.Value, row.Value) = random.Next(10) == 0
                ? (-50 + (random.NextDouble() * 110), -180 + (random.NextDouble() * 360), id)
                : (home.Latitude + (spread * Math.Sin(turn)), Math.Clamp(home.Longitude + (spread * Math.Cos(turn)), -180, 180), id);
            place.ExecuteNonQuery();
        }
    }, CancellationToken.None);

    private static Task<(long Album, long Tag)> MarkAsync(CatalogDatabase database) => database.WriteAsync((connection, transaction) =>
    {
        connection.Command(
            """
            INSERT INTO MarkedPhotos (AssetId, VolumeId, RelativePath, ContentHash) SELECT AssetId, VolumeId, RelativePath, ContentHash FROM Assets WHERE AssetId % 5 = 0;
            INSERT INTO Albums (Name, CreatedUtc) VALUES ('Bench', 'now');
            INSERT INTO Tags (Name) VALUES ('Bench');
            INSERT INTO AlbumPhotos (AlbumId, PhotoId, AddedUtc) SELECT (SELECT MAX(AlbumId) FROM Albums), PhotoId, 'now' FROM MarkedPhotos;
            INSERT INTO PhotoTags (TagId, PhotoId) SELECT (SELECT MAX(TagId) FROM Tags), PhotoId FROM MarkedPhotos;
            """, transaction).ExecuteNonQuery();
        return ((long)connection.Command("SELECT MAX(AlbumId) FROM Albums;", transaction).ExecuteScalar()!, (long)connection.Command("SELECT MAX(TagId) FROM Tags;", transaction).ExecuteScalar()!);
    }, CancellationToken.None);
}
