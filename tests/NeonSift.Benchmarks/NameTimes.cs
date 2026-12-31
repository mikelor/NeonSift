using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;

namespace NeonSift.Benchmarks;

/// <summary>
/// What the index of names costs and how fast it answers (F2.1, #164 and #165), in a made-up
/// catalog: the room it takes, how long it takes to build for a library that is already
/// there, what it adds to a scan's writes, and a search by name for words that are in a few
/// names, in many, and in every one. Asked of the catalog directly: the request, its JSON and
/// the search of the pictures are not in these figures.
/// </summary>
internal static class NameTimes
{
    private const int Rounds = 200;

    public static async Task<int> RunAsync(string[] args)
    {
        var count = args is ["--count", var text] ? int.Parse(text, CultureInfo.InvariantCulture) : 100_000;
        var data = Path.Combine(Path.GetTempPath(), $"neonsift-names-{Guid.NewGuid():N}");
        try
        {
            await using var database = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
            var fill = Stopwatch.StartNew();
            await FilterPages.FillAsync(database, [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()], count);
            Console.WriteLine($"{count:N0} photos; milliseconds");
            Console.WriteLine($"writing every photo's row, the index kept in step: {fill.Elapsed.TotalMilliseconds:F0}  (once)");

            // What the migration does for a library that is already there.
            var build = Stopwatch.StartNew();
            await database.WriteAsync(
                (c, t) =>
                {
                    Run(c, t, "DELETE FROM PhotoNames;");
                    Run(c, t, "INSERT INTO PhotoNames (rowid, Path, Camera, Lens) SELECT AssetId, RelativePath, trim(COALESCE(CameraMake, '') || ' ' || COALESCE(CameraModel, '')), LensModel FROM Assets;");
                    return 0;
                }, CancellationToken.None);
            Console.WriteLine($"emptying the index and building it again:          {build.Elapsed.TotalMilliseconds:F0}  (once)");

            var (index, names, catalog) = database.Read(c => (
                Number(c, "SELECT (SELECT IFNULL(SUM(LENGTH(block)), 0) FROM PhotoNames_data) + (SELECT COUNT(*) * 16 FROM PhotoNames_idx) + (SELECT IFNULL(SUM(LENGTH(sz)), 0) FROM PhotoNames_docsize);"),
                Number(c, "SELECT IFNULL(SUM(LENGTH(c0) + LENGTH(c1) + IFNULL(LENGTH(c2), 0)), 0) FROM PhotoNames_content;"),
                Number(c, "SELECT page_count * page_size FROM pragma_page_count(), pragma_page_size();")));
            Console.WriteLine($"room: the index {index / 1048576.0:F1} MB and its copy of the names {names / 1048576.0:F1} MB, of a catalog of {catalog / 1048576.0:F1} MB");

            // What a scan does: a photo's row written again with nothing in its names changed, and with its path changed.
            Console.WriteLine($"10,000 rows written again, no name changed:        {Once(database, "UPDATE Assets SET PipelineState = 2, RelativePath = RelativePath WHERE AssetId % 10 = 0;")}  (once, not kept)");
            Console.WriteLine($"10,000 rows moved to another folder:               {Once(database, "UPDATE Assets SET RelativePath = 'Moved\\' || RelativePath WHERE AssetId % 10 = 0;")}  (once, not kept)");

            await database.WriteAsync(
                (c, t) =>
                {
                    for (var i = 0; i < 200; i++)
                    {
                        Run(c, t, $"INSERT INTO Tags (Name) VALUES ('Tag number {i} {(i % 7 == 0 ? "holiday" : "other")}');");
                    }

                    return 0;
                }, CancellationToken.None);

            Console.WriteLine($"a search by name, median / 95th of {Rounds}: the newest {2000:N0} at most (photos found), then every one, as within filters:");
            foreach (var typed in new[] { "IMG_004242", "img_0042", "2018", "pictures 2018", "canon", "eos r5", "24-70mm", "pictures", "jpg", "someone pictures jpg 24-70mm", "nothing like this" })
            {
                var found = database.Read(c => NameStore.Photos(c, typed, 2000)).Count;
                Console.WriteLine($"  {typed,-30}{Times(() => database.Read(c => NameStore.Photos(c, typed, 2000))),18}  ({found:N0}){Times(() => database.Read(c => NameStore.Every(c, typed))),18}");
            }

            Console.WriteLine($"  {"a tag's or an album's name",-30}{Times(() => database.Read(c => NameStore.Labels(c, "holiday"))),18}  ({database.Read(c => NameStore.Labels(c, "holiday")).Tags.Count} of 200 tags)");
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

    private static void Run(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.Command(sql, transaction);
        command.ExecuteNonQuery();
    }

    private static long Number(SqliteConnection connection, string sql)
    {
        using var command = connection.Command(sql);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>One statement, timed inside a transaction that is not kept.</summary>
    private static string Once(CatalogDatabase database, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={database.Path}");
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var watch = Stopwatch.StartNew();
        Run(connection, transaction, sql);
        var took = watch.Elapsed.TotalMilliseconds;
        transaction.Rollback();
        return took.ToString("F0", CultureInfo.InvariantCulture);
    }

    private static string Times(Action action)
    {
        action();
        var times = new double[Rounds];
        for (var i = 0; i < Rounds; i++)
        {
            var watch = Stopwatch.StartNew();
            action();
            times[i] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(times);
        return $"{times[Rounds / 2]:F2} / {times[(int)(Rounds * 0.95) - 1]:F2}";
    }
}
