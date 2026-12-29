using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Benchmarks;

/// <summary>
/// How long a page of 100 photos takes under each filter and under several together, at the
/// start, middle and end of what the filter lets through (design 5.2, F2.9). "First" is the
/// first page after the catalog changed, which also finds out what passes; the others are what
/// scrolling asks for. The catalog is made up and written to the temp folder.
/// </summary>
internal static class FilterPages
{
    private const int Rounds = 15;

    public static async Task<int> RunAsync(string[] args)
    {
        var count = args is ["--count", var text] ? int.Parse(text, CultureInfo.InvariantCulture) : 100_000;
        var data = Path.Combine(Path.GetTempPath(), $"neonsift-filters-{Guid.NewGuid():N}");
        try
        {
            await using var database = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
            var volume = Guid.NewGuid();
            await FillAsync(database, volume, count);

            var month = new PhotoFilter(Camera: "Canon EOS R5", CapturedFrom: new DateOnly(2018, 5, 1), CapturedTo: new DateOnly(2018, 5, 31));
            (string Name, PhotoFilter Filter)[] filters =
            [
                ("volume", new PhotoFilter(volume)),
                ("folder, all of a volume", new PhotoFilter(volume, @"Users\someone\Pictures")),
                ("folder, one year", new PhotoFilter(volume, @"Users\someone\Pictures\2018")),
                ("camera", new PhotoFilter(Camera: "Canon EOS R5")),
                ("file type", new PhotoFilter(FileType: "jpeg")),
                ("any RAW", new PhotoFilter(FileType: PhotoFilter.AnyRaw)),
                ("dates, 8 years", new PhotoFilter(CapturedFrom: new DateOnly(2012, 1, 1), CapturedTo: new DateOnly(2019, 12, 31))),
                ("one camera, one month", month),
                ("every filter", month with
                {
                    VolumeId = volume, Folder = @"Users\someone\Pictures", FileType = "jpeg",
                    CapturedFrom = new DateOnly(2012, 1, 1), CapturedTo = new DateOnly(2019, 12, 31),
                }),
            ];

            Console.WriteLine($"{count:N0} photos, milliseconds: median (slowest) of {Rounds}");
            Console.WriteLine($"{"filter",-26}{"photos",8}{"first",16}{"start",16}{"middle",16}{"end",16}");
            foreach (var (name, filter) in filters)
            {
                var kept = new FilteredLists(database);
                var total = (int)database.Read(connection => kept.Page(connection, filter, 0, 100)).Total;
                string Page(FilteredLists? lists, int skip) => Time(() =>
                    database.Read(connection => (lists ?? new FilteredLists(database)).Page(connection, filter, skip, 100)));
                Console.WriteLine($"{name,-26}{total,8:N0}{Page(null, 0),16}{Page(kept, 0),16}{Page(kept, total / 2),16}{Page(kept, Math.Max(0, total - 100)),16}");
            }

            Console.WriteLine($"{"no filter",-26}{count,8:N0}{"",16}{Unfiltered(0),16}{Unfiltered(count / 2),16}{Unfiltered(count - 100),16}");
            Console.WriteLine($"cameras and file types: {Time(() => database.Read(AssetStore.ListFilterChoices))}");
            Console.WriteLine($"folders inside a folder: {Time(() => database.Read(c => AssetStore.ListSubfolders(c, volume, @"Users\someone\Pictures")))}");

            string Unfiltered(int skip) => Time(() => database.Read(c => (AssetStore.List(c, skip, 100), AssetStore.CountAll(c))));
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

    private static string Time<T>(Func<T> work)
    {
        var times = new double[Rounds];
        for (var i = 0; i < Rounds; i++)
        {
            var started = Stopwatch.GetTimestamp();
            work();
            times[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        Array.Sort(times);
        return string.Create(CultureInfo.InvariantCulture, $"{times[Rounds / 2]:F1} ({times[^1]:F1})");
    }

    private static Task FillAsync(CatalogDatabase database, Guid volume, int count) => database.WriteAsync(
        (connection, transaction) =>
        {
            Guid[] volumes = [volume, Guid.NewGuid(), Guid.NewGuid()];
            foreach (var id in volumes)
            {
                using var add = connection.Command("INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES (@id, 'Bench', 0, 'now');", transaction);
                add.With("@id", id.ToDbText()).ExecuteNonQuery();
            }

            (string? Make, string? Model)[] cameras =
                [("Canon", "Canon EOS R5"), ("Canon", "Canon EOS R5"), ("NIKON CORPORATION", "NIKON D750"), ("Apple", "iPhone 15 Pro"), ("Apple", "iPhone 12"), ("SONY", "ILCE-7M4"), (null, null)];
            string[] types = ["jpeg", "jpeg", "jpeg", "jpeg", "jpeg", "heif", "heif", "raw:cr3", "raw:nef", "png"];
            var random = new Random(5);
            var hash = new byte[16];
            using var insert = connection.Command(
                """
                INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash,
                                    CapturedAt, CameraMake, CameraModel, LensModel, Width, Height, Orientation)
                VALUES (@volume, @path, 5000000, '2024-01-01T00:00:00.0000000Z', @type, 3, '2026-01-01T00:00:00.0000000Z', @hash,
                        @captured, @make, @model, '24-70mm F2.8', 6000, 4000, 1);
                """,
                transaction);
            string[] names = ["@volume", "@path", "@type", "@hash", "@captured", "@make", "@model"];
            foreach (var name in names)
            {
                insert.Parameters.Add(new SqliteParameter { ParameterName = name });
            }

            for (var i = 0; i < count; i++)
            {
                var taken = new DateTime(2010, 1, 1).AddMinutes(random.Next(8_400_000));
                var (make, model) = cameras[random.Next(cameras.Length)];
                random.NextBytes(hash);
                object?[] values =
                [
                    volumes[random.Next(4) switch { 0 => 1, 1 => 2, _ => 0 }].ToDbText(),
                    string.Create(CultureInfo.InvariantCulture, $@"Users\someone\Pictures\{taken:yyyy}\{taken:yyyy-MM} Event {taken.Day % 6}\IMG_{i:D6}.jpg"),
                    types[random.Next(types.Length)], hash.ToArray(),
                    random.Next(33) == 0 ? null : taken.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), make, model,
                ];
                for (var p = 0; p < names.Length; p++)
                {
                    insert.Parameters[names[p]].Value = values[p] ?? DBNull.Value;
                }

                insert.ExecuteNonQuery();
            }
        },
        CancellationToken.None);
}
