using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Search;

namespace NeonSift.Benchmarks;

/// <summary>
/// What it costs to bring the search index into memory from a catalog of <see cref="Count"/>
/// searchable photos at start-up. What a refresh after a write costs is printed during set-up.
/// The catalog is written to the temp folder once (random vectors, about 1.6 KB a photo).
/// </summary>
[MemoryDiagnoser]
public class SearchIndexBenchmarks
{
    private const int Dimensions = 768;

    private readonly string _data = Path.Combine(Path.GetTempPath(), $"neonsift-bench-{Guid.NewGuid():N}");
    private CatalogDatabase _database = null!;
    private SearchIndex _warm = null!;

    [Params(100_000)]
    public int Count { get; set; }

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _database = new CatalogDatabase(new CatalogOptions(_data), NullLogger<CatalogDatabase>.Instance);
        var volume = Guid.NewGuid().ToString("D");
        var random = new Random(7);

        var model = await _database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("bench", "1", Dimensions, "files")), default);
        await _database.WriteAsync(
            (connection, transaction) =>
            {
                using var addVolume = connection.CreateCommand();
                addVolume.Transaction = transaction;
                addVolume.CommandText = "INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES (@id, 'Bench', 0, 'now');";
                addVolume.Parameters.AddWithValue("@id", volume);
                addVolume.ExecuteNonQuery();
            },
            default);

        var vector = new float[Dimensions];
        var hash = new byte[16];
        for (var start = 0; start < Count; start += 2000)
        {
            var from = start;
            await _database.WriteAsync(
                (connection, transaction) =>
                {
                    using var insert = connection.CreateCommand();
                    insert.Transaction = transaction;
                    insert.CommandText =
                        """
                        INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash, CapturedAt, CameraMake, CameraModel)
                        VALUES (@volume, @path, 1, 'then', 'jpeg', 2, 'now', @hash, @captured, 'Maker', @camera);
                        """;
                    var path = insert.Parameters.Add("@path", Microsoft.Data.Sqlite.SqliteType.Text);
                    var content = insert.Parameters.Add("@hash", Microsoft.Data.Sqlite.SqliteType.Blob);
                    var captured = insert.Parameters.Add("@captured", Microsoft.Data.Sqlite.SqliteType.Text);
                    var camera = insert.Parameters.Add("@camera", Microsoft.Data.Sqlite.SqliteType.Text);
                    insert.Parameters.AddWithValue("@volume", volume);

                    for (var i = from; i < Math.Min(Count, from + 2000); i++)
                    {
                        random.NextBytes(hash);
                        for (var d = 0; d < Dimensions; d++)
                        {
                            vector[d] = random.NextSingle() - 0.5f;
                        }

                        path.Value = $@"photos\{2015 + i / 10_000}\event {i / 50:D4}\{i:D7}.jpg";
                        camera.Value = $"Model {i % 8}";
                        content.Value = hash.ToArray();
                        captured.Value = new DateTime(2015, 1, 1).AddMinutes(i * 53).ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                        insert.ExecuteNonQuery();
                        EmbeddingStore.Save(connection, transaction, hash, model, vector);
                    }
                },
                default);
        }

        // After any write to the catalog the rows are read again and the vectors kept. That
        // is not a loop BenchmarkDotNet can drive (the index holds back a refresh that follows
        // closely on a slow one), so it is timed once here and printed.
        _warm = new SearchIndex(_database, TimeProvider.System, NullLogger<SearchIndex>.Instance);
        var before = await _warm.GetAsync(default);
        Console.WriteLine($"// Index load at start, {Count:N0} photos: {_warm.LastRefreshCost.TotalMilliseconds:F0} ms");
        await _database.WriteAsync((_, _) => { }, default);
        while (ReferenceEquals(await _warm.GetAsync(default), before))
        {
            await Task.Delay(100);
        }

        Console.WriteLine($"// Rows read again after a write, {Count:N0} photos: {_warm.LastRefreshCost.TotalMilliseconds:F0} ms");
    }

    [GlobalCleanup]
    public async Task CleanupAsync()
    {
        _warm.Dispose();
        await _database.DisposeAsync();
        Directory.Delete(_data, recursive: true);
    }

    /// <summary>Engine start: every vector read, widened and the rows built.</summary>
    [Benchmark]
    public async Task<int> LoadAtStart()
    {
        using var index = new SearchIndex(_database, TimeProvider.System, NullLogger<SearchIndex>.Instance);
        return (await index.GetAsync(default)).Rows.Count;
    }
}
