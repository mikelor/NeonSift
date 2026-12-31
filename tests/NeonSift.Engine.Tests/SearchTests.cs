using System.Net;
using System.Net.Http.Json;
using System.Numerics.Tensors;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Media;
using NeonSift.Engine.Search;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>The scan on its own: no catalog, no model.</summary>
public sealed class IndexSnapshotTests
{
    private const int Dimensions = 24;

    private static (IndexSnapshot Snapshot, float[][] Vectors, IndexRow[] Rows) Build(int count, int seed = 7, int volumes = 3, int copiesEvery = 0)
    {
        var random = new Random(seed);
        var block = new VectorBlock(Dimensions);
        var vectors = new List<float[]>();
        var rows = new List<IndexRow>();
        long assetId = 1;
        for (var i = 0; i < count; i++)
        {
            var vector = new float[Dimensions];
            for (var d = 0; d < Dimensions; d++)
            {
                vector[d] = random.NextSingle() - 0.5f;
            }

            TensorPrimitives.Divide(vector, TensorPrimitives.Norm(vector), vector);
            vector.CopyTo(block.Append(out var slot));
            vectors.Add(vector);

            // Some pictures have a second file, on another volume and with no date.
            rows.Add(new IndexRow(assetId++, slot, i % volumes, 700_000 + i % 400));
            if (copiesEvery > 0 && i % copiesEvery == 0)
            {
                rows.Add(new IndexRow(assetId++, slot, (i + 1) % volumes, IndexRow.NoDay));
            }
        }

        var all = rows.ToArray();
        var ids = Enumerable.Range(0, volumes).Select(i => new Guid(i + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)).ToArray();
        return (new IndexSnapshot(Dimensions, block.Chunks, all, ids, 1, "m (1)"), [.. vectors], all);
    }

    private static float[] Query(int seed)
    {
        var random = new Random(seed);
        var query = new float[Dimensions];
        for (var d = 0; d < Dimensions; d++)
        {
            query[d] = random.NextSingle() - 0.5f;
        }

        TensorPrimitives.Divide(query, TensorPrimitives.Norm(query), query);
        return query;
    }

    /// <summary>The plain way: score every row, filter, sort.</summary>
    private static ScoredAsset[] Reference(float[][] vectors, IndexRow[] rows, float[] query, int topK, ScanFilter filter) =>
    [
        .. rows
            .Where(row => (filter.Volumes is null || filter.Volumes[row.Volume]) &&
                          row.AssetId != filter.ExceptAssetId &&
                          (!filter.HasDayRange || (row.CaptureDay != IndexRow.NoDay && row.CaptureDay >= filter.FromDay && row.CaptureDay <= filter.ToDay)))
            .Select(row => new ScoredAsset(row.AssetId, TensorPrimitives.Dot<float>(query, vectors[row.Slot])))
            .Where(hit => hit.Score >= filter.MinScore)
            .OrderByDescending(hit => hit.Score).ThenBy(hit => hit.AssetId)
            .Take(topK),
    ];

    [Theory]
    [InlineData(1, 5)]
    [InlineData(37, 5)]
    [InlineData(5_000, 60)]       // one thread
    [InlineData(40_000, 60)]      // several partitions, several chunks
    [InlineData(40_000, 500)]
    public void The_scan_returns_exactly_what_scoring_every_row_and_sorting_would(int count, int topK)
    {
        var (snapshot, vectors, rows) = Build(count, copiesEvery: 9);
        var query = Query(count);

        var found = snapshot.Scan(query, topK, ScanFilter.None);

        Assert.Equal(Reference(vectors, rows, query, topK, ScanFilter.None), found);
        Assert.Equal(Math.Min(topK, rows.Length), found.Length);
    }

    [Fact]
    public void However_many_threads_scan_the_answer_is_the_same()
    {
        var (snapshot, _, _) = Build(40_000, copiesEvery: 5);
        var query = Query(3);

        var one = snapshot.Scan(query, 100, ScanFilter.None, maxThreads: 1);

        Assert.Equal(one, snapshot.Scan(query, 100, ScanFilter.None, maxThreads: 2));
        Assert.Equal(one, snapshot.Scan(query, 100, ScanFilter.None, maxThreads: 4));
    }

    [Fact]
    public void Volume_date_and_score_filters_are_applied_inside_the_scan()
    {
        var (snapshot, vectors, rows) = Build(30_000, copiesEvery: 4);
        var query = Query(11);

        foreach (var filter in new[]
        {
            ScanFilter.None with { Volumes = [false, true, false] },
            ScanFilter.None with { FromDay = 700_100 },
            ScanFilter.None with { ToDay = 700_010 },
            ScanFilter.None with { FromDay = 700_200, ToDay = 700_200 },
            ScanFilter.None with { Volumes = [true, false, true], FromDay = 700_050, ToDay = 700_060, MinScore = 0.1f },
            ScanFilter.None with { MinScore = 0.5f },
            ScanFilter.None with { MinScore = 2f },
        })
        {
            var found = snapshot.Scan(query, 80, filter);

            Assert.Equal(Reference(vectors, rows, query, 80, filter), found);
            Assert.All(found, hit => Assert.True(hit.Score >= filter.MinScore));
        }

        // A date filter leaves out photos with no date; without one they are found.
        var undated = rows.First(row => row.CaptureDay == IndexRow.NoDay);
        Assert.Contains(snapshot.Scan(vectors[undated.Slot], 5, ScanFilter.None), hit => hit.AssetId == undated.AssetId);
        Assert.DoesNotContain(snapshot.Scan(vectors[undated.Slot], 5, ScanFilter.None with { FromDay = 0 }), hit => hit.AssetId == undated.AssetId);
    }

    [Fact]
    public void A_photo_is_its_own_nearest_neighbor_and_can_be_left_out_while_its_copy_stays()
    {
        var (snapshot, _, rows) = Build(2_000, copiesEvery: 10);
        var (original, copy) = (rows[0], rows[1]);
        Assert.Equal(original.Slot, copy.Slot);

        var own = snapshot.VectorOf(original.AssetId).ToArray();
        var all = snapshot.Scan(own, 3, ScanFilter.None);
        var others = snapshot.Scan(own, 3, ScanFilter.None with { ExceptAssetId = original.AssetId });

        // Two files of one picture score the same and come in id order.
        Assert.Equal([original.AssetId, copy.AssetId], all.Take(2).Select(hit => hit.AssetId));
        Assert.Equal(1f, all[0].Score, 4);
        Assert.Equal(all[0].Score, all[1].Score);
        Assert.Equal(copy.AssetId, others[0].AssetId);
        Assert.DoesNotContain(others, hit => hit.AssetId == original.AssetId);
        Assert.True(snapshot.VectorOf(987_654_321).IsEmpty);
    }

    [Fact]
    public void An_empty_index_and_a_request_for_nothing_find_nothing()
    {
        var (snapshot, _, _) = Build(100);

        Assert.Empty(IndexSnapshot.Empty.Scan(new float[IndexSnapshot.Empty.Dimensions], 10, ScanFilter.None));
        Assert.Empty(snapshot.Scan(Query(1), 0, ScanFilter.None));
        Assert.Throws<ArgumentException>(() => snapshot.Scan(new float[Dimensions + 1], 10, ScanFilter.None));
    }

    [Fact]
    public void Vectors_added_later_do_not_disturb_a_snapshot_taken_before()
    {
        var block = new VectorBlock(4);
        new float[] { 1, 0, 0, 0 }.CopyTo(block.Append(out var first));
        var before = new IndexSnapshot(4, block.Chunks, [new IndexRow(1, first, 0, IndexRow.NoDay)], [Guid.NewGuid()], 1, "m");

        // Enough to start new chunks.
        for (var i = 0; i < 10_000; i++)
        {
            new float[] { 0, 1, 0, 0 }.CopyTo(block.Append(out _));
        }

        Assert.Equal(10_001, block.Count);
        Assert.Equal([new ScoredAsset(1, 1f)], before.Scan(new float[] { 1, 0, 0, 0 }, 5, ScanFilter.None));
        Assert.Equal(1f, VectorBlock.Vector(block.Chunks, 4, 10_000)[1]);
    }
}

/// <summary>The index against a catalog: what it reads, and that it follows changes.</summary>
public sealed class SearchIndexTests : IDisposable
{
    private static readonly Guid s_volumeA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid s_volumeB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly TempFolder _data = new("neonsift-index");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _data.Dispose();

    private CatalogDatabase Open() => new(new CatalogOptions(_data.Path), NullLogger<CatalogDatabase>.Instance);

    private static byte[] Hash(byte seed) => [.. Enumerable.Range(0, 16).Select(i => (byte)(seed + i))];

    private static float[] Axis(int axis)
    {
        var vector = new float[8];
        vector[axis] = 1;
        return vector;
    }

    private static Task<long> AddAssetAsync(
        CatalogDatabase database, Guid volume, string path, byte[] hash, int state = 3, string? capturedAt = null) =>
        database.WriteAsync(
            (connection, transaction) =>
            {
                using var volumeRow = connection.CreateCommand();
                volumeRow.Transaction = transaction;
                volumeRow.CommandText = "INSERT OR IGNORE INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES (@id, 'Label', 0, 'now');";
                volumeRow.Parameters.AddWithValue("@id", volume.ToString("D"));
                volumeRow.ExecuteNonQuery();

                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText =
                    """
                    INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash, CapturedAt)
                    VALUES (@volume, @path, 1, 'then', 'jpeg', @state, 'now', @hash, @captured) RETURNING AssetId;
                    """;
                insert.Parameters.AddWithValue("@volume", volume.ToString("D"));
                insert.Parameters.AddWithValue("@path", path);
                insert.Parameters.AddWithValue("@state", state);
                insert.Parameters.AddWithValue("@hash", hash);
                insert.Parameters.AddWithValue("@captured", (object?)capturedAt ?? DBNull.Value);
                return (long)insert.ExecuteScalar()!;
            },
            Token);

    private static Task ExecuteAsync(CatalogDatabase database, string sql) => database.WriteAsync(
        (connection, transaction) =>
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.ExecuteNonQuery();
        },
        Token);

    [Fact]
    public async Task A_catalog_with_no_model_gives_an_empty_index()
    {
        await using var database = Open();
        using var index = new SearchIndex(database, new ManualClock(), NullLogger<SearchIndex>.Instance);

        var snapshot = await index.GetAsync(Token);

        Assert.Empty(snapshot.Rows);
        Assert.Equal(0, snapshot.ModelId);
    }

    [Fact]
    public async Task Searchable_photos_are_read_with_their_volume_and_capture_day_and_copies_share_a_vector()
    {
        await using var database = Open();
        var model = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), model, Axis(0)), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(2), model, Axis(1)), Token);

        var first = await AddAssetAsync(database, s_volumeA, "a.jpg", Hash(1), capturedAt: "2024-02-29T23:59:59");
        var copy = await AddAssetAsync(database, s_volumeB, "copy-of-a.jpg", Hash(1), capturedAt: "2000-01-01T00:00:00");
        var undated = await AddAssetAsync(database, s_volumeA, "b.jpg", Hash(2));
        await AddAssetAsync(database, s_volumeA, "only-browsable.jpg", Hash(3), state: 2);
        await AddAssetAsync(database, s_volumeA, "called-searchable-without-a-vector.jpg", Hash(4));

        using var index = new SearchIndex(database, new ManualClock(), NullLogger<SearchIndex>.Instance);
        var snapshot = await index.GetAsync(Token);

        Assert.Equal((model, "m (1)", 8), (snapshot.ModelId, snapshot.Model, snapshot.Dimensions));
        Assert.Equal([first, copy, undated], snapshot.Rows.Select(row => row.AssetId).Order());
        var rows = snapshot.Rows.ToDictionary(row => row.AssetId);
        Assert.Equal(rows[first].Slot, rows[copy].Slot);
        Assert.NotEqual(rows[first].Slot, rows[undated].Slot);
        Assert.Equal(new DateOnly(2024, 2, 29).DayNumber, rows[first].CaptureDay);
        Assert.Equal(new DateOnly(2000, 1, 1).DayNumber, rows[copy].CaptureDay);
        Assert.Equal(IndexRow.NoDay, rows[undated].CaptureDay);
        Assert.Equal(s_volumeA, snapshot.Volumes[rows[first].Volume]);
        Assert.Equal(s_volumeB, snapshot.Volumes[rows[copy].Volume]);
        Assert.Null(snapshot.Translate(new PhotoFilter([Guid.NewGuid()])));

        // Half floats in, whole floats out: the vector is the one that was stored.
        Assert.True(TensorPrimitives.Dot<float>(Axis(0), snapshot.VectorOf(first)) > 0.999f);
        Assert.True(TensorPrimitives.Dot<float>(Axis(1), snapshot.VectorOf(undated)) > 0.999f);
    }

    [Fact]
    public async Task The_index_follows_the_catalog_new_photos_appear_and_removed_ones_go()
    {
        await using var database = Open();
        var model = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), model, Axis(0)), Token);
        var first = await AddAssetAsync(database, s_volumeA, "a.jpg", Hash(1));

        using var index = new SearchIndex(database, new ManualClock(), NullLogger<SearchIndex>.Instance);
        var before = await index.GetAsync(Token);
        Assert.Same(before, await index.GetAsync(Token));       // nothing written, nothing read again

        // Embedded while the engine runs: browsable first, then its vector is stored.
        var second = await AddAssetAsync(database, s_volumeA, "b.jpg", Hash(2), state: 2);
        Assert.Equal([first], (await index.GetAsync(Token)).Rows.Select(row => row.AssetId));
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(2), model, Axis(1)), Token);

        var grown = await index.GetAsync(Token);
        Assert.Equal([first, second], grown.Rows.Select(row => row.AssetId).Order());
        Assert.True(TensorPrimitives.Dot<float>(Axis(1), grown.VectorOf(second)) > 0.999f);
        Assert.Equal([first], before.Rows.Select(row => row.AssetId));    // the earlier snapshot is untouched

        await ExecuteAsync(database, $"DELETE FROM Assets WHERE AssetId = {first};");
        Assert.Equal([second], (await index.GetAsync(Token)).Rows.Select(row => row.AssetId));
    }

    [Fact]
    public async Task When_many_photos_have_gone_their_vectors_are_let_go_at_the_next_change()
    {
        await using var database = Open();
        var model = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        var gone = SearchIndex.UnusedVectorsAlwaysKept + 1;
        static byte[] Numbered(int n) => [.. BitConverter.GetBytes(n), .. new byte[12]];
        await database.WriteAsync(
            (c, t) =>
            {
                for (var n = 1; n <= gone + 2; n++)
                {
                    EmbeddingStore.Save(c, t, Numbered(n), model, Axis(n % 8));
                }
            },
            Token);
        for (var n = 1; n <= gone + 2; n++)
        {
            await AddAssetAsync(database, s_volumeA, $"{n}.jpg", Numbered(n));
        }

        using var index = new SearchIndex(database, new ManualClock(), NullLogger<SearchIndex>.Instance);
        Assert.Equal(gone + 2, (await index.GetAsync(Token)).Rows.Count);
        Assert.Equal(gone + 2, index.VectorsHeld);

        // A folder is removed: its photos go, and their embeddings with them.
        await ExecuteAsync(database, $"DELETE FROM Assets WHERE AssetId > 2;");
        var after = await index.GetAsync(Token);
        Assert.Equal(2, after.Rows.Count);
        Assert.Equal(0, index.VectorsHeld);     // the old block is let go; this snapshot still reads from it
        Assert.True(TensorPrimitives.Dot<float>(Axis(1), after.VectorOf(after.Rows[0].AssetId)) > 0.999f);

        // The next change reads only what photos still use.
        await database.WriteAsync((c, t) => EmbeddingStore.PruneOrphans(c, t), Token);
        await AddAssetAsync(database, s_volumeA, "new.jpg", Numbered(1));
        var later = await index.GetAsync(Token);
        Assert.Equal(3, later.Rows.Count);
        Assert.Equal(2, index.VectorsHeld);
    }

    [Fact]
    public async Task A_few_vectors_no_photo_uses_are_not_worth_reading_everything_again()
    {
        await using var database = Open();
        var model = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), model, Axis(0)), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(2), model, Axis(1)), Token);
        var first = await AddAssetAsync(database, s_volumeA, "a.jpg", Hash(1));
        await AddAssetAsync(database, s_volumeA, "b.jpg", Hash(2));

        using var index = new SearchIndex(database, new ManualClock(), NullLogger<SearchIndex>.Instance);
        await index.GetAsync(Token);
        await ExecuteAsync(database, $"DELETE FROM Assets WHERE AssetId = {first};");

        Assert.Single((await index.GetAsync(Token)).Rows);
        Assert.Equal(2, index.VectorsHeld);
    }

    [Fact]
    public async Task While_reading_the_rows_is_slow_a_search_uses_rows_a_little_old_and_then_catches_up()
    {
        await using var database = Open();
        var model = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), model, Axis(0)), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(2), model, Axis(1)), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(3), model, Axis(2)), Token);
        await AddAssetAsync(database, s_volumeA, "a.jpg", Hash(1));

        var clock = new ManualClock { Step = TimeSpan.FromMilliseconds(100) };
        using var index = new SearchIndex(database, clock, NullLogger<SearchIndex>.Instance);

        // The first load reads every vector. However long that took, the next look is not put off.
        Assert.Single((await index.GetAsync(Token)).Rows);
        await AddAssetAsync(database, s_volumeA, "b.jpg", Hash(2));
        Assert.Equal(2, (await index.GetAsync(Token)).Rows.Count);

        // That look at the rows alone took 100 ms, so the next is due a second later, not before.
        clock.Step = TimeSpan.Zero;
        await AddAssetAsync(database, s_volumeA, "c.jpg", Hash(3));
        Assert.Equal(2, (await index.GetAsync(Token)).Rows.Count);

        clock.Advance(TimeSpan.FromMilliseconds(900));
        Assert.Equal(2, (await index.GetAsync(Token)).Rows.Count);

        // Due now. The search that notices does not wait: it answers with what there is, and
        // the rows are read behind it for the next one.
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(2, (await index.GetAsync(Token)).Rows.Count);
        await index.Catching;
        Assert.Equal(3, (await index.GetAsync(Token)).Rows.Count);

        // And never older than two seconds, however slow the look has become.
        clock.Step = TimeSpan.FromSeconds(5);
        await ExecuteAsync(database, "DELETE FROM Assets WHERE RelativePath = 'c.jpg';");
        Assert.Equal(2, (await index.GetAsync(Token)).Rows.Count);      // cost zero just before, so taken, and it took 5 s
        clock.Step = TimeSpan.Zero;
        await ExecuteAsync(database, "DELETE FROM Assets WHERE RelativePath = 'b.jpg';");
        clock.Advance(TimeSpan.FromMilliseconds(1900));
        Assert.Equal(2, (await index.GetAsync(Token)).Rows.Count);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(2, (await index.GetAsync(Token)).Rows.Count);
        await index.Catching;
        Assert.Single((await index.GetAsync(Token)).Rows);
    }

    [Fact]
    public async Task A_first_load_that_fails_keeps_nothing_and_the_next_one_reads_everything_again()
    {
        await using var database = Open();
        var model = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), model, Axis(0)), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(2), model, Axis(1)), Token);
        var first = await AddAssetAsync(database, s_volumeA, "a.jpg", Hash(1));
        await AddAssetAsync(database, s_volumeA, "b.jpg", Hash(2));

        // The second vector, in hash order, is cut short: the load stops with the first already taken in.
        await ExecuteAsync(database, "UPDATE Embeddings SET Vector = x'0000' WHERE ContentHash = (SELECT max(ContentHash) FROM Embeddings);");

        using var index = new SearchIndex(database, new ManualClock(), NullLogger<SearchIndex>.Instance);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await index.GetAsync(Token));
        await Assert.ThrowsAsync<InvalidDataException>(async () => await index.GetAsync(Token));    // not half an index the second time

        await ExecuteAsync(database, "DELETE FROM Embeddings WHERE length(Vector) = 2;");
        var loaded = await index.GetAsync(Token);
        Assert.Equal([first], loaded.Rows.Select(row => row.AssetId));
        Assert.True(TensorPrimitives.Dot<float>(Axis(0), loaded.VectorOf(first)) > 0.999f);
    }

    [Fact]
    public async Task One_row_that_cannot_be_read_is_left_out_and_the_others_stay_searchable()
    {
        await using var database = Open();
        var model = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), model, Axis(0)), Token);
        var good = await AddAssetAsync(database, s_volumeA, "a.jpg", Hash(1), capturedAt: "2024-06-01T12:00:00");
        var strangeDate = await AddAssetAsync(database, s_volumeA, "b.jpg", Hash(1), capturedAt: "-9000-01-01T00:00:00");

        // A volume id that is not one, as a damaged or hand-edited catalog might hold.
        await ExecuteAsync(database,
            """
            INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('not-a-guid', 'Label', 0, 'now');
            INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash)
            SELECT 'not-a-guid', 'c.jpg', 1, 'then', 'jpeg', 3, 'now', ContentHash FROM Assets WHERE RelativePath = 'a.jpg';
            """);

        using var index = new SearchIndex(database, new ManualClock(), NullLogger<SearchIndex>.Instance);
        var snapshot = await index.GetAsync(Token);

        Assert.Equal([good, strangeDate], snapshot.Rows.Select(row => row.AssetId).Order());
        Assert.Equal(IndexRow.NoDay, snapshot.Rows.Single(row => row.AssetId == strangeDate).CaptureDay);
    }

    [Fact]
    public async Task An_engine_that_is_stopping_does_not_start_or_finish_a_load()
    {
        await using var database = Open();
        var model = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), model, Axis(0)), Token);
        await AddAssetAsync(database, s_volumeA, "a.jpg", Hash(1));

        using var stopping = new CancellationTokenSource();
        using var index = new SearchIndex(database, new ManualClock(), NullLogger<SearchIndex>.Instance, stopping.Token);
        Assert.Single((await index.GetAsync(Token)).Rows);

        await stopping.CancelAsync();
        await AddAssetAsync(database, s_volumeA, "b.jpg", Hash(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await index.GetAsync(Token));
    }

    [Fact]
    public async Task Another_model_becoming_active_starts_the_index_again_with_its_vectors()
    {
        await using var database = Open();
        var old = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), old, Axis(0)), Token);
        var asset = await AddAssetAsync(database, s_volumeA, "a.jpg", Hash(1));

        using var index = new SearchIndex(database, new ManualClock(), NullLogger<SearchIndex>.Instance);
        Assert.Single((await index.GetAsync(Token)).Rows);

        // The start-up check for a new model: everything goes back to be embedded.
        await database.WriteAsync((c, t) => EmbeddingStore.Reconcile(c, t, new ModelIdentity("m", "2", 8, "files")), Token);
        var changed = await index.GetAsync(Token);
        Assert.Empty(changed.Rows);
        Assert.Equal("m (2)", changed.Model);

        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), changed.ModelId, Axis(5)), Token);
        var again = await index.GetAsync(Token);
        Assert.Equal([asset], again.Rows.Select(row => row.AssetId));
        Assert.True(TensorPrimitives.Dot<float>(Axis(5), again.VectorOf(asset)) > 0.999f);
    }
}

/// <summary>Search end to end over the real pipeline, with the fake model standing in for SigLIP.</summary>
public sealed class SearchServiceTests
{
    // The fake embeds a picture as averages over its color planes: the first axes follow red, the last blue.
    private static readonly float[] s_towardsRed = [1, 1, 0, 0, 0, 0, 0, 0];
    private static readonly float[] s_towardsBlue = [0, 0, 0, 0, 0, 0, 1, 1];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Photo(IngestionHarness harness, string relativePath, byte red, byte green, byte blue, DateTime? taken = null)
    {
        var bgr = new byte[320 * 240 * 3];
        for (var i = 0; i < bgr.Length; i += 3)
        {
            (bgr[i], bgr[i + 1], bgr[i + 2]) = (blue, green, red);
        }

        return TestImages.WriteJpeg(
            harness.Photos.Combine(relativePath), new PixelBuffer(320, 240, bgr),
            taken is { } when ? TestImages.Exif(dateTimeOriginal: when.ToString("yyyy:MM:dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)) : null);
    }

    private static async Task<SearchResponse> FoundAsync(IngestionHarness harness, SearchRequest request)
    {
        var outcome = await harness.Search.SearchAsync(request, Token);
        Assert.True(outcome.Response is not null, outcome.Error?.Message);
        Assert.Equal(200, outcome.Status);
        return outcome.Response!;
    }

    private static async Task<ApiError> RefusedAsync(IngestionHarness harness, SearchRequest request, int status)
    {
        var outcome = await harness.Search.SearchAsync(request, Token);
        Assert.Null(outcome.Response);
        Assert.Equal(status, outcome.Status);
        return outcome.Error!;
    }

    private static async Task<IngestionHarness> LibraryAsync()
    {
        var harness = await IngestionHarness.CreateAsync(Token, model: true);
        Photo(harness, "red.jpg", 230, 20, 20, new DateTime(2024, 6, 1, 12, 0, 0));
        Photo(harness, "dark-red.jpg", 150, 30, 30, new DateTime(2024, 6, 2, 12, 0, 0));
        Photo(harness, "green.jpg", 20, 230, 20, new DateTime(2023, 1, 15, 12, 0, 0));
        Photo(harness, "blue.jpg", 20, 20, 230, new DateTime(2022, 12, 31, 23, 59, 59));
        Photo(harness, "undated-blue.jpg", 40, 40, 200);
        await harness.RunAsync(Token);
        Assert.Equal(5, harness.Counts().Searchable);
        return harness;
    }

    private static string[] Names(SearchResponse response) => [.. response.Hits.Select(hit => hit.Asset.FileName)];

    [Fact]
    public async Task Words_find_the_photos_nearest_to_them_best_first()
    {
        await using var harness = await LibraryAsync();

        harness.Backend.TextAnswer = s_towardsRed;
        var red = await FoundAsync(harness, new SearchRequest("something red", MinScore: 0.5f));
        harness.Backend.TextAnswer = s_towardsBlue;
        var blue = await FoundAsync(harness, new SearchRequest("something blue", MinScore: 0.5f));

        Assert.Equal(["dark-red.jpg", "red.jpg"], Names(red).Order());
        Assert.Equal(["blue.jpg", "undated-blue.jpg"], Names(blue).Order());
        Assert.True(red.Hits[0].Score >= red.Hits[1].Score);
        Assert.Equal((5L, "fake-model (1)"), (red.Searched, red.Model));

        // A hit is the photo as the grid shows it, ready to draw.
        var hit = red.Hits[0].Asset;
        Assert.True(ThumbnailKeys.IsWellFormed(hit.ThumbnailKey));
        Assert.True(hit.IsVolumeOnline);
        Assert.Equal((320, 240), (hit.Width, hit.Height));
    }

    [Fact]
    public async Task Without_a_lowest_score_the_models_own_threshold_decides_and_top_k_limits_the_count()
    {
        await using var harness = await LibraryAsync();
        harness.Backend.TextAnswer = s_towardsRed;

        // The fake model's threshold is 0.1, which not every photo reaches for "red".
        var byDefault = await FoundAsync(harness, new SearchRequest("red"));
        Assert.InRange(byDefault.Hits.Count, 2, 4);
        Assert.All(byDefault.Hits, hit => Assert.True(hit.Score >= 0.1f));
        Assert.Equal(["red.jpg", "dark-red.jpg"], Names(byDefault).Take(2).Order(StringComparer.Ordinal).Reverse());
        Assert.Equal(5, (await FoundAsync(harness, new SearchRequest("red", MinScore: 0f))).Hits.Count);
        Assert.Equal(2, (await FoundAsync(harness, new SearchRequest("red", TopK: 2))).Hits.Count);
        Assert.Single((await FoundAsync(harness, new SearchRequest("red", TopK: -3))).Hits);
        Assert.Empty((await FoundAsync(harness, new SearchRequest("red", MinScore: 1.5f))).Hits);
    }

    [Fact]
    public async Task The_same_words_twice_run_the_text_encoder_once()
    {
        await using var harness = await LibraryAsync();
        harness.Backend.TextAnswer = s_towardsRed;

        var first = await FoundAsync(harness, new SearchRequest("red car"));
        var again = await FoundAsync(harness, new SearchRequest("  red car  "));
        await FoundAsync(harness, new SearchRequest("red cart"));

        Assert.Equal(Names(first), Names(again));
        Assert.Equal(2, harness.Backend.Texts);
    }

    [Fact]
    public async Task Find_similar_starts_from_a_photos_own_vector_and_leaves_that_photo_out()
    {
        await using var harness = await LibraryAsync();
        var blue = harness.Asset("blue.jpg")!;

        var similar = await FoundAsync(harness, new SearchRequest(SimilarToAssetId: blue.AssetId, TopK: 2));

        Assert.Equal("undated-blue.jpg", similar.Hits[0].Asset.FileName);
        Assert.DoesNotContain("blue.jpg", Names(similar));
        Assert.Equal(2, similar.Hits.Count);                  // no threshold: the nearest are returned however far
        Assert.Equal(0, harness.Backend.Texts);               // no text encoder involved
    }

    [Fact]
    public async Task Date_and_volume_filters_narrow_the_search()
    {
        await using var harness = await LibraryAsync();
        harness.Backend.TextAnswer = [1, 1, 1, 1, 1, 1, 1, 1];     // near everything

        var june = await FoundAsync(harness, new SearchRequest("x", CapturedFrom: new DateOnly(2024, 6, 1), CapturedTo: new DateOnly(2024, 6, 1)));
        var upTo2022 = await FoundAsync(harness, new SearchRequest("x", CapturedTo: new DateOnly(2022, 12, 31)));
        var from2023 = await FoundAsync(harness, new SearchRequest("x", CapturedFrom: new DateOnly(2023, 1, 1)));
        var here = await FoundAsync(harness, new SearchRequest("x", VolumeId: harness.Root.VolumeId));
        var elsewhere = await FoundAsync(harness, new SearchRequest("x", VolumeId: Guid.NewGuid()));

        Assert.Equal(["red.jpg"], Names(june));
        Assert.Equal(["blue.jpg"], Names(upTo2022));                               // the last second of the year is still that day
        Assert.Equal(["dark-red.jpg", "green.jpg", "red.jpg"], Names(from2023).Order());
        Assert.Equal(5, here.Hits.Count);
        Assert.Empty(elsewhere.Hits);
        Assert.Equal(5, elsewhere.Searched);
    }

    [Fact]
    public async Task A_filter_finds_the_best_among_the_photos_it_lets_through_not_what_is_left_of_the_overall_best()
    {
        await using var harness = await LibraryAsync();
        var red = (await FoundAsync(harness, new SearchRequest("red", TopK: 1, MinScore: -1))).Hits[0].Asset;

        // The best hit overall is outside the dates, and only one is asked for.
        var filtered = await FoundAsync(harness, new SearchRequest("red", TopK: 1, MinScore: -1, Filter: new PhotoFilter(CapturedTo: new DateOnly(2023, 12, 31))));
        Assert.NotEqual(red.AssetId, Assert.Single(filtered.Hits).Asset.AssetId);

        // The older fields still work, and the filter wins where both are sent.
        var older = await FoundAsync(harness, new SearchRequest("red", MinScore: -1, CapturedFrom: new DateOnly(2024, 6, 2)));
        Assert.Equal(["dark-red.jpg"], Names(older));
        var both = await FoundAsync(harness, new SearchRequest("red", MinScore: -1, CapturedFrom: new DateOnly(2024, 6, 2), Filter: new PhotoFilter(FileTypes: ["jpeg"])));
        Assert.Equal(5, both.Hits.Count);
        Assert.Empty((await FoundAsync(harness, new SearchRequest("red", MinScore: -1, Filter: new PhotoFilter(Cameras: ["None such"])))).Hits);
        Assert.Equal("invalid_query", (await RefusedAsync(harness, new SearchRequest("red", Filter: new PhotoFilter(Folder: "2024")), 400)).Code);
    }

    [Fact]
    public async Task A_search_in_an_album_finds_only_its_photos_and_sees_the_album_change_at_once()
    {
        await using var harness = await LibraryAsync();
        harness.Backend.TextAnswer = [1, 1, 1, 1, 1, 1, 1, 1];     // near everything
        var album = await harness.Database.WriteDurablyAsync(
            (c, t) =>
            {
                var made = NeonSift.Engine.Data.AlbumStore.Create(c, t, "Trip", DateTimeOffset.UtcNow)!.Value;
                NeonSift.Engine.Data.AlbumStore.Add(c, t, made, [harness.Asset("red.jpg")!.AssetId, harness.Asset("blue.jpg")!.AssetId], DateTimeOffset.UtcNow);
                return made;
            }, Token);

        Assert.Equal(["blue.jpg", "red.jpg"], Names(await FoundAsync(harness, new SearchRequest("x", MinScore: -1, Filter: new PhotoFilter(Album: album)))).Order());
        Assert.Equal(["red.jpg"], Names(await FoundAsync(harness, new SearchRequest("x", MinScore: -1, Filter: new PhotoFilter(CapturedFrom: new DateOnly(2023, 1, 1), Album: album)))));
        Assert.Empty((await FoundAsync(harness, new SearchRequest("x", MinScore: -1, Filter: new PhotoFilter(Album: 987)))).Hits);

        await harness.Database.WriteDurablyAsync(
            (c, t) => NeonSift.Engine.Data.AlbumStore.Remove(c, t, album, [harness.Asset("red.jpg")!.AssetId]), Token);
        Assert.Equal(["blue.jpg"], Names(await FoundAsync(harness, new SearchRequest("x", MinScore: -1, Filter: new PhotoFilter(Album: album)))));
    }

    [Fact]
    public async Task A_photo_embedded_after_a_search_is_found_by_the_next_and_a_removed_one_is_not()
    {
        await using var harness = await LibraryAsync();
        harness.Backend.TextAnswer = s_towardsBlue;
        var first = await FoundAsync(harness, new SearchRequest("blue", MinScore: 0.5f));
        Assert.Equal(2, first.Hits.Count);
        Assert.All(first.Hits, hit => Assert.True(hit.Asset.IsSearchable));     // what "find similar" is offered on

        Photo(harness, "new-blue.jpg", 10, 10, 250);
        await harness.RunAsync(Token);
        Assert.Equal(
            ["blue.jpg", "new-blue.jpg", "undated-blue.jpg"],
            Names(await FoundAsync(harness, new SearchRequest("blue", MinScore: 0.5f))).Order());

        // The folder is taken out of the catalog, as DELETE /roots does.
        await harness.Database.WriteAsync(
            (c, t) =>
            {
                VolumeStore.RemoveRoot(c, t, harness.Root.RootId);
                EmbeddingStore.PruneOrphans(c, t);
            },
            Token);

        var after = await FoundAsync(harness, new SearchRequest("blue", MinScore: 0.5f));
        Assert.Empty(after.Hits);
        Assert.Equal(0, after.Searched);
    }

    [Fact]
    public async Task A_request_that_is_not_one_question_is_refused_with_a_reason()
    {
        await using var harness = await LibraryAsync();

        Assert.Equal("invalid_query", (await RefusedAsync(harness, new SearchRequest(), 400)).Code);
        Assert.Equal("invalid_query", (await RefusedAsync(harness, new SearchRequest("   "), 400)).Code);
        Assert.Equal("invalid_query", (await RefusedAsync(harness, new SearchRequest("red", SimilarToAssetId: 1), 400)).Code);
        Assert.Equal("invalid_query", (await RefusedAsync(harness, new SearchRequest(new string('x', SearchService.MaxTextLength + 1)), 400)).Code);
        Assert.Equal("invalid_query", (await RefusedAsync(harness, new SearchRequest("red", MinScore: float.NaN), 400)).Code);
        Assert.Contains("ends before it starts", (await RefusedAsync(
            harness, new SearchRequest("red", CapturedFrom: new DateOnly(2024, 2, 1), CapturedTo: new DateOnly(2024, 1, 1)), 400)).Message, StringComparison.Ordinal);
        Assert.Equal(0, harness.Backend.Texts);
    }

    [Fact]
    public async Task Find_similar_says_whether_the_photo_is_unknown_or_only_not_ready()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        Photo(harness, "browsable.jpg", 200, 10, 10);
        await harness.RunAsync(Token);                         // no model: browsable, not searchable

        var waiting = harness.Asset("browsable.jpg")!;
        Assert.Equal("not_searchable", (await RefusedAsync(harness, new SearchRequest(SimilarToAssetId: waiting.AssetId), 409)).Code);
        Assert.Equal("asset_not_found", (await RefusedAsync(harness, new SearchRequest(SimilarToAssetId: 987_654), 404)).Code);
    }

    [Fact]
    public async Task Without_a_model_a_text_search_says_what_is_missing()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);

        var error = await RefusedAsync(harness, new SearchRequest("anything"), 503);

        Assert.Equal("search_unavailable", error.Code);
        Assert.Contains("is not installed", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_text_half_of_the_model_words_cannot_be_searched_but_find_similar_still_works()
    {
        await using var harness = await LibraryAsync();
        File.Delete(Path.Combine(harness.ModelsDirectory, "text.bin"));
        await harness.RestartAsync(Token);

        var error = await RefusedAsync(harness, new SearchRequest("red"), 503);
        var similar = await FoundAsync(harness, new SearchRequest(SimilarToAssetId: harness.Asset("red.jpg")!.AssetId, TopK: 1));

        Assert.Contains("text.bin is missing", error.Message, StringComparison.Ordinal);
        Assert.Equal("dark-red.jpg", similar.Hits[0].Asset.FileName);
    }

    [Fact]
    public async Task A_text_encoder_that_fails_is_a_refusal_with_its_reason_not_a_crash()
    {
        await using var harness = await LibraryAsync();
        harness.Backend.BeforeText = _ => throw new InferenceException("ONNX Runtime could not run the model: out of memory");

        var error = await RefusedAsync(harness, new SearchRequest("red"), 503);

        Assert.Equal("search_unavailable", error.Code);
        Assert.Contains("out of memory", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tokenizer_or_anything_else_that_throws_is_a_refusal_too_without_its_message()
    {
        await using var harness = await LibraryAsync();
        harness.Backend.BeforeText = _ => throw new ArgumentException("piece id 70000 is out of range");

        var error = await RefusedAsync(harness, new SearchRequest("red"), 503);

        Assert.Equal("search_unavailable", error.Code);
        Assert.DoesNotContain("70000", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_index_that_cannot_be_read_is_a_refusal_not_a_crash()
    {
        await using var harness = await LibraryAsync();
        var red = harness.Asset("red.jpg")!.AssetId;
        await harness.Database.WriteAsync(
            (connection, transaction) =>
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "UPDATE Embeddings SET Vector = x'0000';";
                command.ExecuteNonQuery();
            },
            Token);

        var error = await RefusedAsync(harness, new SearchRequest(SimilarToAssetId: red), 503);

        Assert.Equal("search_unavailable", error.Code);
        Assert.Contains("could not be read", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_library_answers_at_once_without_loading_the_text_encoder()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);

        var found = await FoundAsync(harness, new SearchRequest("anything"));

        Assert.Empty(found.Hits);
        Assert.Equal((0L, 0, 0), (found.Searched, harness.Backend.Texts, harness.Backend.Loads));
    }
}

/// <summary>The endpoint and the client, over HTTP, on an engine with no model installed.</summary>
public sealed class SearchApiTests : IAsyncDisposable
{
    private readonly EngineFactory _factory = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task The_client_gets_the_engines_reason_when_a_search_is_refused()
    {
        var client = _factory.CreateNeonSiftClient();

        var noModel = await Assert.ThrowsAsync<NeonSiftApiException>(() => client.SearchAsync(new SearchRequest("a dog on a beach"), Token));
        var invalid = await Assert.ThrowsAsync<NeonSiftApiException>(() => client.SearchAsync(new SearchRequest(), Token));
        var unknown = await Assert.ThrowsAsync<NeonSiftApiException>(() => client.SearchAsync(new SearchRequest(SimilarToAssetId: 42), Token));

        Assert.Equal("search_unavailable", noModel.Error.Code);
        Assert.Contains("is not installed", noModel.Message, StringComparison.Ordinal);
        Assert.Equal("invalid_query", invalid.Error.Code);
        Assert.Equal("asset_not_found", unknown.Error.Code);
    }

    [Fact]
    public async Task The_request_is_camel_case_json_with_plain_dates_and_the_statuses_say_what_went_wrong()
    {
        using var http = _factory.CreateClient();

        using var filtered = await http.PostAsJsonAsync(
            "api/v1/search",
            new { similarToAssetId = 42, topK = 5, volumeId = Guid.NewGuid(), capturedFrom = "2024-01-01", capturedTo = "2024-12-31" },
            Token);
        using var both = await http.PostAsJsonAsync("api/v1/search", new { text = "x", similarToAssetId = 1 }, Token);
        using var badDate = await http.PostAsync(
            "api/v1/search", new StringContent("""{"text":"x","capturedFrom":"last tuesday"}""", System.Text.Encoding.UTF8, "application/json"), Token);
        using var get = await http.GetAsync("api/v1/search", Token);

        Assert.Equal(HttpStatusCode.NotFound, filtered.StatusCode);
        Assert.Equal("asset_not_found", (await filtered.Content.ReadFromJsonAsync(NeonSiftJsonContext.Default.ApiError, Token))!.Code);
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badDate.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
    }

    [Fact]
    public void The_route_caps_the_request_body_far_below_the_servers_own_limit()
    {
        // The test server does not enforce body limits, so this checks that the route asks
        // for one; Kestrel refusing an over-long body with 413 was checked by hand.
        var routes = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>(_factory.Services);
        var search = routes.Endpoints.Single(endpoint => endpoint.DisplayName?.Contains("Search", StringComparison.Ordinal) == true
            && endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata>() is not null);

        Assert.Equal(32 * 1024, search.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata>()!.MaxRequestBodySize);
    }
}
