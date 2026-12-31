using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Benchmarks;

/// <summary>
/// How long albums take in the engine (F2.12, #170), in a made-up catalog: a write that waits
/// for the disk against one that does not, putting many photos in at once, listing the albums,
/// and an album as a filter. Read from and written to the catalog directly: the request and
/// its JSON are not in these figures. The disk is the one the temporary folder is on.
/// </summary>
internal static class AlbumTimes
{
    public static async Task<int> RunAsync(string[] args)
    {
        var count = args is ["--count", var text] ? int.Parse(text, CultureInfo.InvariantCulture) : 100_000;
        var data = Path.Combine(Path.GetTempPath(), $"neonsift-albums-{Guid.NewGuid():N}");
        try
        {
            await using var database = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
            await FilterPages.FillAsync(database, [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()], count);
            var all = database.Read(c => AssetStore.ListIds(c, 0, count));
            var now = DateTimeOffset.UtcNow;
            Console.WriteLine($"{all.Length:N0} photos; milliseconds");

            var names = 0;
            long Make() => database.WriteDurablyAsync((c, t) => AlbumStore.Create(c, t, $"Album {++names}", now)!.Value, CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine($"a small write that does not wait for the disk: {FilterPages.Time(() => database.WriteAsync((c, t) => AlbumStore.Get(c, 0, t), CancellationToken.None).GetAwaiter().GetResult())}  (median (slowest) of 15)");
            Console.WriteLine($"make an album, waiting for the disk:           {FilterPages.Time(() => Make())}");

            // Each once, into an album of its own, every photo marked for the first time: the dearest case.
            long big = 0, small = 0;
            foreach (var many in new[] { 200, 5_000, Math.Min(AlbumPhotosRequest.MaxPhotos, count) })
            {
                var album = Make();
                long[] photos = [.. all.Where((_, index) => index % (count / many) == 0).Take(many)];
                var watch = Stopwatch.StartNew();
                await database.WriteDurablyAsync((c, t) => AlbumStore.Add(c, t, album, photos, now), CancellationToken.None);
                Console.WriteLine($"put {photos.Length,6:N0} photos in an album, one request:     {watch.Elapsed.TotalMilliseconds:F0}  (once)");
                (small, big) = (small == 0 ? album : small, album);
                if (many == 200)
                {
                    watch.Restart();
                    await database.WriteDurablyAsync((c, t) => AlbumStore.Add(c, t, album, photos, now), CancellationToken.None);
                    Console.WriteLine($"the same 200 again, all in it already:         {watch.Elapsed.TotalMilliseconds:F0}  (once)");
                }
            }

            for (var i = 0; i < 17; i++)
            {
                var album = Make();
                long[] photos = [.. all.Skip(i * 500).Take(500)];
                await database.WriteDurablyAsync((c, t) => AlbumStore.Add(c, t, album, photos, now), CancellationToken.None);
            }

            var albums = database.Read(c => AlbumStore.List(c));
            Console.WriteLine($"list {albums.Count} albums (one of {albums.Max(album => album.Photos):N0}, most of 500), with counts and covers: {FilterPages.Time(() => database.Read(c => AlbumStore.List(c)))}  (median (slowest) of 15, as below)");
            Console.WriteLine($"one album of 50,000 with its count and cover:  {FilterPages.Time(() => database.Read(c => AlbumStore.Get(c, big)))}");
            Console.WriteLine($"the photo list of the album of 200:            {FilterPages.Time(() => database.Read(c => AssetStore.ListFiltered(c, new PhotoFilter(Album: small))))}");
            Console.WriteLine($"the photo list of the album of 50,000:         {FilterPages.Time(() => database.Read(c => AssetStore.ListFiltered(c, new PhotoFilter(Album: big))))}");
            var camera = database.Read(AssetStore.ListFilterChoices).Cameras[0];
            Console.WriteLine($"the album of 200 and one camera:               {FilterPages.Time(() => database.Read(c => AssetStore.ListFiltered(c, new PhotoFilter(Cameras: [camera], Album: small))))}");
            Console.WriteLine($"which photos a search in the album of 50,000 may return: {FilterPages.Time(() => database.Read(c => AlbumStore.AssetIds(c, big)))}");
            var plan = database.Read(c =>
            {
                using var explain = AssetStore.FilteredCommand(c, new PhotoFilter(Album: small));
                explain.CommandText = "EXPLAIN QUERY PLAN " + explain.CommandText;
                using var reader = explain.ExecuteReader();
                var steps = new List<string>();
                while (reader.Read())
                {
                    steps.Add(reader.GetString(3));
                }

                return string.Join("; ", steps);
            });
            Console.WriteLine($"how SQLite reads an album's photo list: {plan}");

            var taken = Stopwatch.StartNew();
            await database.WriteDurablyAsync((c, t) => AlbumStore.Remove(c, t, big, all), CancellationToken.None);
            Console.WriteLine($"take all {all.Length:N0} photos out of the album of 50,000 (half are not in it): {taken.Elapsed.TotalMilliseconds:F0}  (once)");
            taken.Restart();
            await database.WriteDurablyAsync((c, t) => AlbumStore.Delete(c, t, small), CancellationToken.None);
            Console.WriteLine($"delete an album of 200:                        {taken.Elapsed.TotalMilliseconds:F0}  (once)");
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
}
