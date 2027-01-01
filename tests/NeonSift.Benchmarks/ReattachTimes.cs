using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;

namespace NeonSift.Benchmarks;

/// <summary>
/// Times finding album photos again (<see cref="MarkedPhotoStore.Reattach"/>, design 8.5) on a
/// made-up catalog, with many of them lost at once. It runs after every scan and holds the
/// catalog's only writer while it does, so what it costs is how long nothing else is written.
/// </summary>
internal static class ReattachTimes
{
    public static async Task<int> RunAsync(string[] args)
    {
        var count = 100_000;
        var every = 5;
        for (var i = 0; i < args.Length; i += 2)
        {
            // Every option takes a whole number above zero: --every 0 would mark no photo at all.
            var known = args[i] is "--count" or "--every";
            if (!known || i + 1 >= args.Length || !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 1)
            {
                Console.Error.WriteLine("Usage: measure-reattach [--count 100000] [--every 5]");
                return 2;
            }

            if (args[i] == "--count")
            {
                count = value;
            }
            else
            {
                every = value;
            }
        }

        var data = Path.Combine(Path.GetTempPath(), $"neonsift-reattach-{Guid.NewGuid():N}");
        try
        {
            await using var database = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
            await FilterPages.FillAsync(database, [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()], count);
            var columns = database.Read(c =>
            {
                using var info = c.CreateCommand();
                info.CommandText = "SELECT name FROM pragma_table_info('Assets') WHERE name <> 'AssetId';";
                using var reader = info.ExecuteReader();
                var names = new List<string>();
                while (reader.Read())
                {
                    names.Add(reader.GetString(0));
                }

                return string.Join(", ", names);
            });
            string mine = $"AssetId % {every} = 0";

            var marked = await WriteAsync(database, (c, t) =>
            {
                Run(c, t, "INSERT INTO Albums (Name, CreatedUtc) VALUES ('Many', '2026-01-01T00:00:00.0000000Z');");
                Run(c, t, $"INSERT INTO MarkedPhotos (PhotoId, AssetId, VolumeId, RelativePath, ContentHash) SELECT AssetId, AssetId, VolumeId, RelativePath, ContentHash FROM Assets WHERE {mine};");
                return Run(c, t, "INSERT INTO AlbumPhotos (AlbumId, PhotoId, AddedUtc) SELECT 1, PhotoId, '2026-01-01T00:00:00.0000000Z' FROM MarkedPhotos;");
            });
            Console.WriteLine($"{count:N0} photos, {marked.Result:N0} of them in one album; milliseconds, each once");

            Console.WriteLine($"after a scan that lost nothing:                                   {(await ReattachAsync(database)).Text}");

            // The folder is removed, which deletes its rows, and added again: the same files, as new rows.
            var removed = await WriteAsync(database, (c, t) =>
            {
                Run(c, t, $"CREATE TEMP TABLE Gone AS SELECT * FROM Assets WHERE {mine};");
                return Run(c, t, $"DELETE FROM Assets WHERE {mine};");
            });
            Console.WriteLine($"removing the folder's rows, which the album's photos lose:        {removed.Ms:F0}  ({removed.Result:N0} rows)");
            Console.WriteLine($"after a scan while they are still gone (all looked for, none found): {(await ReattachAsync(database)).Text}");
            await WriteAsync(database, (c, t) => Run(c, t, $"INSERT INTO Assets ({columns}) SELECT {columns} FROM Gone;"));
            Console.WriteLine($"the folder added again, the same files in the same places:        {(await ReattachAsync(database)).Text}");

            // Moved while nobody watched: the rows go, and the same content turns up somewhere else.
            await WriteAsync(database, (c, t) =>
            {
                Run(c, t, "DROP TABLE Gone;");
                Run(c, t, "CREATE TEMP TABLE Gone AS SELECT a.* FROM Assets a JOIN MarkedPhotos m ON m.AssetId = a.AssetId;");
                Run(c, t, "DELETE FROM Assets WHERE AssetId IN (SELECT AssetId FROM Gone);");
                Run(c, t, "UPDATE Gone SET RelativePath = 'Moved\\' || RelativePath;");
                return Run(c, t, $"INSERT INTO Assets ({columns}) SELECT {columns} FROM Gone;");
            });
            Console.WriteLine($"the same files in another folder, found by what they hold:        {(await ReattachAsync(database)).Text}");
            return 0;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(data, recursive: true);
            }
            catch (IOException)
            {
                // Left for the system's own cleaning of its temporary folder.
            }
        }
    }

    private static async Task<(string Text, int Found)> ReattachAsync(CatalogDatabase database)
    {
        var (ms, found) = await WriteAsync(database, MarkedPhotoStore.Reattach);
        return (string.Create(CultureInfo.InvariantCulture, $"{ms:F0}  ({found:N0} found)"), found);
    }

    private static async Task<(double Ms, int Result)> WriteAsync(CatalogDatabase database, Func<SqliteConnection, SqliteTransaction, int> work)
    {
        var watch = Stopwatch.StartNew();
        var result = await database.WriteAsync(work, CancellationToken.None);
        return (watch.Elapsed.TotalMilliseconds, result);
    }

    private static int Run(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    }
}
