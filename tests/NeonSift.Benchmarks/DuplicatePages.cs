using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;

namespace NeonSift.Benchmarks;

/// <summary>
/// How long the groups of identical files take to count and to page (F2.11), in a made-up
/// catalog where one photo in twenty has a second copy and one in a hundred a third.
/// </summary>
internal static class DuplicatePages
{
    public static async Task<int> RunAsync(string[] args)
    {
        var count = args is ["--count", var text] ? int.Parse(text, CultureInfo.InvariantCulture) : 100_000;
        var data = Path.Combine(Path.GetTempPath(), $"neonsift-duplicates-{Guid.NewGuid():N}");
        try
        {
            await using var database = new CatalogDatabase(new CatalogOptions(data), NullLogger<CatalogDatabase>.Instance);
            await FilterPages.FillAsync(database, [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()], count);
            await database.WriteAsync(
                (connection, transaction) =>
                {
                    foreach (var (every, folder) in ((int, string)[])[(20, "Backup"), (100, "Backup of backup")])
                    {
                        using var copy = connection.Command(
                            $"""
                            INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash, CapturedAt, CameraMake, CameraModel)
                            SELECT VolumeId, '{folder}\' || RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash, CapturedAt, CameraMake, CameraModel
                            FROM Assets WHERE AssetId <= @count AND AssetId % {every} = 0;
                            """,
                            transaction);
                        copy.With("@count", count).ExecuteNonQuery();
                    }

                    return 0;
                },
                CancellationToken.None);

            var (groups, files, bytes, _) = database.Read(c => AssetStore.CountDuplicates(c));
            var all = database.Read(AssetStore.CountAll);
            Console.WriteLine($"{all:N0} files, {groups:N0} groups, {files:N0} extra files, {bytes / 1e9:F1} GB; milliseconds: median (slowest) of 15");
            var plan = database.Read(c =>
            {
                using var explain = c.Command("EXPLAIN QUERY PLAN SELECT ContentHash, FileSizeBytes, COUNT(*) FROM Assets WHERE IsMissing = 0 AND ContentHash IS NOT NULL AND FileSizeBytes > 0 GROUP BY ContentHash, FileSizeBytes HAVING COUNT(*) > 1;");
                using var reader = explain.ExecuteReader();
                var steps = new List<string>();
                while (reader.Read())
                {
                    steps.Add(reader.GetString(3));
                }

                return string.Join("; ", steps);
            });
            Console.WriteLine($"how SQLite finds the groups: {plan}");
            Console.WriteLine($"count the groups:        {FilterPages.Time(() => database.Read(c => AssetStore.CountDuplicates(c)))}");
            Console.WriteLine($"first 50 groups:         {FilterPages.Time(() => database.Read(c => AssetStore.ListDuplicates(c, 0, 50)))}");
            Console.WriteLine($"50 groups in the middle: {FilterPages.Time(() => database.Read(c => AssetStore.ListDuplicates(c, (int)groups / 2, 50)))}");
            Console.WriteLine($"last 50 groups:          {FilterPages.Time(() => database.Read(c => AssetStore.ListDuplicates(c, (int)groups - 50, 50)))}");
            Console.WriteLine($"200 groups, the most:    {FilterPages.Time(() => database.Read(c => AssetStore.ListDuplicates(c, 0, 200)))}");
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
