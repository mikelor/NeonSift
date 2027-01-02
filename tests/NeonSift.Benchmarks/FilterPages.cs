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
            var others = new[] { Guid.NewGuid(), Guid.NewGuid() };
            await FillAsync(database, [volume, .. others], count);
            await IndexCostAsync(database);

            var month = new PhotoFilter(Cameras: ["Canon EOS R5"], CapturedFrom: new DateOnly(2018, 5, 1), CapturedTo: new DateOnly(2018, 5, 31));
            (string Name, PhotoFilter Filter)[] filters =
            [
                ("volume", new PhotoFilter([volume])),
                ("folder, all of a volume", new PhotoFilter([volume], @"Users\someone\Pictures")),
                ("folder, one year", new PhotoFilter([volume], @"Users\someone\Pictures\2018")),
                ("camera", new PhotoFilter(Cameras: ["Canon EOS R5"])),
                ("3 cameras", new PhotoFilter(Cameras: ["Canon EOS R5", "Apple iPhone 12", "SONY ILCE-7M4"])),
                ("file type", new PhotoFilter(FileTypes: ["jpeg"])),
                ("any RAW", new PhotoFilter(FileTypes: [PhotoFilter.AnyRaw])),
                ("2 volumes, JPEG or RAW", new PhotoFilter([volume, .. others], FileTypes: ["jpeg", PhotoFilter.AnyRaw])),
                ("dates, 8 years", new PhotoFilter(CapturedFrom: new DateOnly(2012, 1, 1), CapturedTo: new DateOnly(2019, 12, 31))),
                ("one camera, one month", month),
                ("every filter", month with
                {
                    Volumes = [volume], Folder = @"Users\someone\Pictures", Cameras = ["Canon EOS R5", "Apple iPhone 12"], FileTypes = ["jpeg", PhotoFilter.AnyRaw],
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

            var whole = new FilteredLists(database);
            Console.WriteLine($"{"no filter",-26}{count,8:N0}{"",16}{Unfiltered(0),16}{Unfiltered(count / 2),16}{Unfiltered(count - 100),16}");
            Console.WriteLine($"cameras and file types: {Time(() => database.Read(AssetStore.ListFilterChoices))}");
            Console.WriteLine($"folders inside a folder: {Time(() => database.Read(c => AssetStore.ListSubfolders(c, volume, @"Users\someone\Pictures")))}");

            string Unfiltered(int skip) => Time(() => database.Read(c => whole.Page(c, PhotoFilter.None, skip, 100)));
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

    /// <summary>
    /// What the filters' index costs a scan: the same writes with it and without, inside
    /// transactions that are not kept, and the room it takes in the catalog.
    /// </summary>
    private static async Task IndexCostAsync(CatalogDatabase database)
    {
        // What the thumbnail stage does to a photo: the state, and the columns the index holds.
        const string Update = "UPDATE Assets SET PipelineState = 2, CapturedAt = datetime(CapturedAt, '+1 day'), CameraMake = CameraMake || 'x' WHERE AssetId % 10 = 0;";
        const string Insert =
            """
            INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc)
            SELECT VolumeId, RelativePath || '2', FileSizeBytes, FileModifiedUtc, MediaType, 0, FirstSeenUtc FROM Assets WHERE AssetId % 10 = 0;
            """;
        long free = 0, pages = 0;
        await UndoneAsync(database, (connection, transaction) =>
        {
            connection.Command("DROP INDEX IX_Assets_Filter;", transaction).ExecuteNonQuery();
            free = (long)connection.Command("PRAGMA freelist_count;", transaction).ExecuteScalar()!;      // what it held
            pages = (long)connection.Command("PRAGMA page_count;", transaction).ExecuteScalar()!;
        });
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"the filters' index: {free * 4096 / 1e6:F1} MB of {pages * 4096 / 1e6:F1} MB"));

        foreach (var (name, sql) in ((string, string)[])[("found", Insert), ("read", Update)])
        {
            foreach (var without in (bool[])[false, true])
            {
                var times = new List<double>();
                for (var round = 0; round < 5; round++)
                {
                    await UndoneAsync(database, (connection, transaction) =>
                    {
                        if (without)
                        {
                            connection.Command("DROP INDEX IX_Assets_Filter;", transaction).ExecuteNonQuery();
                        }

                        var started = Stopwatch.GetTimestamp();
                        var rows = connection.Command(sql, transaction).ExecuteNonQuery();
                        times.Add(Stopwatch.GetElapsedTime(started).TotalMicroseconds / rows);
                    });
                }

                times.Sort();
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"a photo {name}, {(without ? "without" : "with")} the index: {times[2]:F1} microseconds"));
            }
        }
    }

    private static async Task UndoneAsync(CatalogDatabase database, Action<SqliteConnection, SqliteTransaction> work)
    {
        try
        {
            await database.WriteAsync((connection, transaction) =>
            {
                work(connection, transaction);
                throw new NotKeptException();
            }, CancellationToken.None);
        }
        catch (NotKeptException)
        {
            // Rolled back, a dropped index with it.
        }
    }

    private sealed class NotKeptException : Exception;

    internal static string Time<T>(Func<T> work)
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

    internal static Task FillAsync(CatalogDatabase database, Guid[] volumes, int count) => database.WriteAsync(
        (connection, transaction) =>
        {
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
