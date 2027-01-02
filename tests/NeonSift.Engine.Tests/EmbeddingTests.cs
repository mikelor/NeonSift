using System.Numerics.Tensors;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Media;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

public sealed class EmbeddingStoreTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-embeddings");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _data.Dispose();

    private CatalogDatabase Open(IReadOnlyList<Migration>? migrations = null) =>
        new(new CatalogOptions(_data.Path), NullLogger<CatalogDatabase>.Instance, migrations ?? Migrator.Embedded);

    private static byte[] Hash(byte seed) => [.. Enumerable.Range(0, 16).Select(i => (byte)(seed + i))];

    private static int Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    }

    private static Task AddAssetAsync(CatalogDatabase database, string path, byte[] hash, int state, string? failure = null) =>
        database.WriteAsync(
            (connection, transaction) =>
            {
                Execute(connection, transaction, "INSERT OR IGNORE INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('v', 'Label', 0, 'now');");
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText =
                    """
                    INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash, FailureReason)
                    VALUES ('v', @path, 1, 'then', 'jpeg', @state, 'now', @hash, @failure);
                    """;
                insert.Parameters.AddWithValue("@path", path);
                insert.Parameters.AddWithValue("@state", state);
                insert.Parameters.AddWithValue("@hash", hash);
                insert.Parameters.AddWithValue("@failure", (object?)failure ?? DBNull.Value);
                insert.ExecuteNonQuery();
            },
            Token);

    private static (long State, string? Failure) Asset(CatalogDatabase database, string path) => database.Read(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT PipelineState, FailureReason FROM Assets WHERE RelativePath = @path;";
        command.Parameters.AddWithValue("@path", path);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return (reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    });

    private static float[] Unit(int dimensions, int seed)
    {
        var random = new Random(seed);
        var vector = Enumerable.Range(0, dimensions).Select(_ => (float)((random.NextDouble() * 2) - 1)).ToArray();
        TensorPrimitives.Divide(vector, TensorPrimitives.Norm(vector), vector);
        return vector;
    }

    [Fact]
    public async Task A_vector_survives_storage_as_half_floats_closely_enough_to_search_with()
    {
        await using var database = Open();
        var vector = Unit(768, seed: 1);
        var other = Unit(768, seed: 2);
        await AddAssetAsync(database, "a.jpg", Hash(1), state: 2);

        var modelId = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 768, "files")), Token);
        var marked = await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), modelId, vector), Token);
        var stored = database.Read(c => EmbeddingStore.Get(c, Hash(1), modelId))!;

        Assert.Equal(1, marked);
        Assert.Equal((3L, null), Asset(database, "a.jpg"));
        Assert.Equal(768 * 2L, database.Read(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT LENGTH(Vector) FROM Embeddings;";
            return (long)command.ExecuteScalar()!;
        }));

        // Half floats keep about three decimal digits; a similarity moves by far less than what separates two photos.
        Assert.True(TensorPrimitives.Dot(vector, stored) > 0.9999f);
        Assert.Equal(TensorPrimitives.Dot(vector, other), TensorPrimitives.Dot(stored, other), 3);
    }

    [Fact]
    public async Task Every_embedding_of_a_model_is_handed_over_in_hash_order_with_its_hash()
    {
        await using var database = Open();
        var modelId = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        var otherModel = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "2", 8, "files")), Token);
        for (byte i = 0; i < 5; i++)
        {
            var (hash, vector) = (Hash((byte)(i * 20)), Unit(8, i));
            await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, hash, modelId, vector), Token);
        }

        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(0), otherModel, Unit(8, 99)), Token);

        var seen = new List<(byte[] Hash, float[] Vector)>();
        var count = database.Read(c => EmbeddingStore.Visit(c, null, modelId, 8, (hash, halves) =>
        {
            var vector = new float[halves.Length];
            TensorPrimitives.ConvertToSingle(halves, vector);
            seen.Add((hash.ToArray(), vector));
        }));

        Assert.Equal((5, 5), (count, seen.Count));
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(Hash((byte)(i * 20)), seen[i].Hash);
            Assert.True(TensorPrimitives.Dot<float>(Unit(8, i), seen[i].Vector) > 0.999f);
        }

        Assert.Equal(0, database.Read(c => EmbeddingStore.Visit(c, null, modelId: 999, 8, (_, _) => Assert.Fail("no such model"))));
        Assert.Equal(new StoredModel(otherModel, "m", "2", 8), database.Read(c => EmbeddingStore.ActiveModel(c)));
    }

    [Fact]
    public async Task A_stored_vector_of_the_wrong_size_is_refused_not_misread()
    {
        await using var database = Open();
        var modelId = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), modelId, Unit(8, 1)), Token);

        Assert.Throws<InvalidDataException>(() => database.Read(c => EmbeddingStore.Visit(c, null, modelId, 4, (_, _) => { })));
        Assert.Throws<InvalidDataException>(() => database.Read(c => EmbeddingStore.Visit(c, null, modelId, 16, (_, _) => { })));
    }

    [Fact]
    public async Task One_model_is_active_at_a_time_and_a_changed_size_needs_a_new_version()
    {
        await using var database = Open();

        var first = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        var second = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "2", 16, "files")), Token);
        var firstAgain = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);

        Assert.NotEqual(first, second);
        Assert.Equal(first, firstAgain);
        Assert.Equal("m 1", database.Read(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT group_concat(Name || ' ' || Version) FROM Models WHERE IsActive = 1;";
            return (string)command.ExecuteScalar()!;
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 32, "files")), Token));
    }

    [Fact]
    public async Task The_start_up_check_brings_states_into_line_with_what_is_stored()
    {
        await using var database = Open();
        var old = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "1", 8, "files")), Token);
        await AddAssetAsync(database, "embedded-with-old-model.jpg", Hash(1), state: 3);
        await AddAssetAsync(database, "failed-last-time.jpg", Hash(2), state: 2, failure: EmbedStage.InferenceFailed);
        await AddAssetAsync(database, "thumbnail-failed.jpg", Hash(3), state: 100, failure: "thumbnail: cannot decode");
        await AddAssetAsync(database, "copy-of-something-embedded.jpg", Hash(4), state: 2);
        await AddAssetAsync(database, "waiting.jpg", Hash(5), state: 2);
        await database.WriteAsync((c, t) => EmbeddingStore.Save(c, t, Hash(1), old, Unit(8, 1)), Token);

        // A new model: what the old one embedded has to be embedded again; one photo's content already has a vector for it.
        var current = await database.WriteAsync((c, t) => EmbeddingStore.EnsureActiveModel(c, t, new ModelIdentity("m", "2", 8, "files")), Token);
        await database.WriteAsync(
            (c, t) =>
            {
                using var insert = c.CreateCommand();
                insert.Transaction = t;
                insert.CommandText = "INSERT INTO Embeddings (ContentHash, ModelId, Vector) VALUES (@hash, @model, zeroblob(16)), (@gone, @model, zeroblob(16));";
                insert.Parameters.AddWithValue("@hash", Hash(4));
                insert.Parameters.AddWithValue("@gone", Hash(77));       // content no photo has any more
                insert.Parameters.AddWithValue("@model", current);
                insert.ExecuteNonQuery();
            },
            Token);

        var result = await database.WriteAsync((c, t) => EmbeddingStore.Reconcile(c, t, new ModelIdentity("m", "2", 8, "files")), Token);

        Assert.Equal(new EmbeddingReconciliation(current, SentBack: 1, Recognized: 1, FailuresCleared: 1, Pruned: 1), result);
        Assert.Equal((2L, null), Asset(database, "embedded-with-old-model.jpg"));
        Assert.Equal((2L, null), Asset(database, "failed-last-time.jpg"));
        Assert.Equal((100L, "thumbnail: cannot decode"), Asset(database, "thumbnail-failed.jpg"));
        Assert.Equal((3L, null), Asset(database, "copy-of-something-embedded.jpg"));
        Assert.Equal((2L, null), Asset(database, "waiting.jpg"));

        // The old model's vector is kept: going back to that model costs nothing.
        Assert.NotNull(database.Read(c => EmbeddingStore.Get(c, Hash(1), old)));
        Assert.Equal(3, database.Read(EmbeddingStore.ListAwaitingEmbedding).Count);

        // A second check finds nothing to do.
        var again = await database.WriteAsync((c, t) => EmbeddingStore.Reconcile(c, t, new ModelIdentity("m", "2", 8, "files")), Token);
        Assert.Equal(new EmbeddingReconciliation(current, 0, 0, 0, 0), again);
    }

    [Fact]
    public async Task A_sprint_5_catalog_gains_the_tables_and_keeps_its_photos()
    {
        await using (var old = Open([.. Migrator.Embedded.Take(3)]))
        {
            await AddAssetAsync(old, "a.jpg", Hash(1), state: 2);
        }

        await using var upgraded = Open();

        Assert.Equal(Migrator.Embedded.Count, upgraded.SchemaVersion);
        Assert.True(upgraded.SchemaVersion >= 4);
        Assert.Equal((2L, null), Asset(upgraded, "a.jpg"));
        Assert.Null(upgraded.Read(c => EmbeddingStore.ActiveModel(c)));
        Assert.Single(upgraded.Read(EmbeddingStore.ListAwaitingEmbedding));
    }
}

public sealed class EmbedStageTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A real JPEG of one color; each color is different content and embeds differently.</summary>
    private static string Photo(IngestionHarness harness, string relativePath, byte red, byte green, byte blue, int width = 320, int height = 240)
    {
        var bgr = new byte[width * height * 3];
        for (var i = 0; i < bgr.Length; i += 3)
        {
            (bgr[i], bgr[i + 1], bgr[i + 2]) = (blue, green, red);
        }

        return TestImages.WriteJpeg(harness.Photos.Combine(relativePath), new PixelBuffer(width, height, bgr));
    }

    [Fact]
    public async Task A_scan_leaves_every_photo_searchable_with_a_unit_vector_of_its_own()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        Photo(harness, "red.jpg", 230, 20, 20);
        Photo(harness, @"trip\blue.jpg", 20, 20, 230);
        harness.Photos.WriteFile("broken.jpg", seed: 7);

        var result = await harness.RunAsync(Token);

        Assert.Equal((3, 2, 2, 1), (result.Discovered, result.Thumbnailed, result.Embedded, result.Failed));
        Assert.Equal((2L, 2L), (harness.Counts().Browsable, harness.Counts().Searchable));
        Assert.Equal(PipelineState.Embedded, harness.Asset("red.jpg")!.PipelineState);
        Assert.Equal(PipelineState.Failed, harness.Asset("broken.jpg")!.PipelineState);

        var red = harness.Embedding(harness.Asset("red.jpg")!)!;
        var blue = harness.Embedding(harness.Asset(@"trip\blue.jpg")!)!;
        Assert.Equal(FakeBackend.DefaultDimensions, red.Length);
        Assert.Equal(1f, TensorPrimitives.Norm(red), 3);
        Assert.True(TensorPrimitives.Dot(red, blue) < 0.9f, "Different pictures should not share a vector.");
        Assert.Equal((2, 1), (harness.Backend.Images, harness.Backend.Loads));
    }

    [Fact]
    public async Task A_rescan_embeds_nothing_and_copies_and_moved_files_share_the_vector()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        var original = Photo(harness, @"a\photo.jpg", 200, 180, 30);
        Directory.CreateDirectory(harness.Photos.Combine("b"));
        File.Copy(original, harness.Photos.Combine(@"b\copy.jpg"));

        var first = await harness.RunAsync(Token);

        // Two files, one content: one inference, both searchable.
        Assert.Equal((2, 1), (first.Embedded, harness.Backend.Images));
        Assert.Equal(1, harness.EmbeddingRows());

        harness.Backend.Reset();
        File.Copy(original, harness.Photos.Combine(@"b\later.jpg"));
        File.Move(original, harness.Photos.Combine(@"a\renamed.jpg"));
        var second = await harness.RunAsync(Token);

        Assert.Equal(0, harness.Backend.Images);
        Assert.Equal(1, second.Embedded);                     // the later copy; the moved file kept its state
        Assert.Equal(3L, harness.Counts().Searchable);
        Assert.Equal(1, harness.EmbeddingRows());
        Assert.Equal(PipelineState.Embedded, harness.Asset(@"a\renamed.jpg")!.PipelineState);
    }

    [Fact]
    public async Task Without_a_model_photos_wait_at_browsable_and_are_embedded_once_it_is_installed()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        Photo(harness, "one.jpg", 10, 200, 10);
        Photo(harness, "two.jpg", 200, 10, 200);

        var without = await harness.RunAsync(Token);

        Assert.Equal((2, 0, 0), (without.Thumbnailed, without.Embedded, without.Failed));
        Assert.Equal((2L, 0L), (harness.Counts().Browsable, harness.Counts().Searchable));
        Assert.Null(harness.Asset("one.jpg")!.FailureReason);
        Assert.Equal("none", harness.Embedder.BackendId);

        await harness.InstallModelAsync(Token);
        harness.Codec.Reset();
        var with = await harness.RunAsync(Token);

        Assert.Equal((0, 0, 2), (with.Hashed, with.Thumbnailed, with.Embedded));
        Assert.Equal(2L, harness.Counts().Searchable);
        Assert.Equal(2, harness.Codec.Decodes);               // the two cached previews; no original was opened again
    }

    [Fact]
    public async Task A_run_that_is_stopped_picks_up_where_it_left_off()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        for (var i = 0; i < 12; i++)
        {
            Photo(harness, $"p{i:00}.jpg", (byte)(i * 20), (byte)(255 - (i * 20)), 90);
        }

        harness.Backend.BeforeImage = call =>
        {
            if (call == 5)
            {
                harness.Service.CancelCurrentRun();
            }
        };
        var stopped = await harness.RunAsync(Token);
        harness.Backend.BeforeImage = null;

        Assert.True(stopped.Canceled);
        var done = harness.Counts().Searchable;
        Assert.InRange(done, 3, 11);

        harness.Backend.Reset();
        var resumed = await harness.RunAsync(Token);

        Assert.False(resumed.Canceled);
        Assert.Equal(12L, harness.Counts().Searchable);
        Assert.Equal(12 - done, harness.Backend.Images);      // nothing embedded twice
        Assert.Equal(12, harness.EmbeddingRows());
    }

    [Fact]
    public async Task A_photo_the_model_cannot_embed_stays_browsable_and_is_tried_again_after_a_restart()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        Photo(harness, "fine.jpg", 240, 240, 10);
        await harness.RunAsync(Token);                         // the model has worked once
        Photo(harness, "awkward.jpg", 10, 240, 240);
        harness.Backend.BeforeImage = _ => throw new InferenceException("the model choked on this one");

        var failed = await harness.RunAsync(Token);

        var awkward = harness.Asset("awkward.jpg")!;
        Assert.Equal((0, 1), (failed.Embedded, failed.Failed));
        Assert.Equal((PipelineState.Thumbnailed, EmbedStage.InferenceFailed), (awkward.PipelineState, awkward.FailureReason));
        Assert.Equal((2L, 1L, 0L), (harness.Counts().Browsable, harness.Counts().Searchable, harness.Counts().Failed));
        Assert.True(harness.Embedder.IsReady);

        // The same engine does not keep hammering at it...
        harness.Backend.Reset();
        await harness.RunAsync(Token);
        Assert.Equal(0, harness.Backend.Images);

        // ...but each start gives it one more try.
        harness.Backend.BeforeImage = null;
        await harness.RestartAsync(Token);
        var retried = await harness.RunAsync(Token);

        Assert.Equal(1, retried.Embedded);
        Assert.Equal((PipelineState.Embedded, null), (harness.Asset("awkward.jpg")!.PipelineState, harness.Asset("awkward.jpg")!.FailureReason));
    }

    [Fact]
    public async Task A_model_that_never_works_is_reported_once_and_no_photo_is_blamed()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        for (var i = 0; i < 6; i++)
        {
            Photo(harness, $"p{i}.jpg", (byte)(i * 40), 100, 100);
        }

        harness.Backend.BeforeImage = _ => throw new InferenceException("ONNX Runtime could not run the model: bad graph");

        var result = await harness.RunAsync(Token);

        Assert.Equal((6, 0, 0), (result.Thumbnailed, result.Embedded, result.Failed));
        Assert.False(harness.Embedder.IsReady);
        Assert.Equal("none", harness.Embedder.BackendId);
        Assert.Contains("bad graph", harness.Embedder.Problem, StringComparison.Ordinal);
        Assert.All(harness.Listing(), asset => Assert.Equal((PipelineState.Thumbnailed, null), (asset.PipelineState, asset.FailureReason)));
        // Several in a row before giving up, plus at most the other worker's photo already in flight.
        Assert.InRange(harness.Backend.Images, EmbedStage.FailuresBeforeGivingUp, EmbedStage.FailuresBeforeGivingUp + 1);
    }

    [Fact]
    public async Task A_model_that_will_not_load_again_after_it_was_let_go_of_is_no_photos_fault()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        TestImages.WriteJpeg(harness.Photos.Combine("first.jpg"), TestImages.Quadrants(320, 240));
        Assert.Equal(1, (await harness.RunAsync(Token)).Embedded);
        await harness.Embedder.LetGoUnusedAsync(TimeSpan.Zero, Token);
        harness.Backend.ReloadFailure = new InferenceException("image.bin is gone") { IsLoadFailure = true };
        for (var i = 0; i < 2; i++)
        {
            TestImages.WriteJpeg(harness.Photos.Combine($"later{i}.jpg"), TestImages.Quadrants(330 + i, 240));
        }

        // Too few to give up on the model, and no photo is blamed, now or when it works again.
        Assert.Equal((0, 0), Said(await harness.RunAsync(Token)));
        Assert.Null(harness.Embedder.Problem);
        harness.Backend.ReloadFailure = null;
        Assert.Equal((2, 0), Said(await harness.RunAsync(Token)));
        Assert.Equal(new Idle(3, 3, 3, Changes: 2), harness.Hub.Current);

        static (int Embedded, int Failed) Said(IngestionRunResult result) => (result.Embedded, result.Failed);
    }

    [Fact]
    public async Task A_scan_while_the_backend_is_still_being_chosen_makes_thumbnails_and_then_embeds_in_the_same_run()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        for (var i = 0; i < 5; i++)
        {
            TestImages.WriteJpeg(harness.Photos.Combine($"{i}.jpg"), TestImages.Quadrants(320 + i, 240));
        }

        using var held = new ManualResetEventSlim();
        harness.Backend.ProbeHeld = held;
        try
        {
            await harness.RestartAsync(Token);
            Assert.True(harness.Embedder.IsStarting);
            var run = harness.RunAsync(Token);
            var search = harness.Search.SearchAsync(new SearchRequest("a lake"), Token);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            while (harness.Counts().Browsable < 5)
            {
                await Task.Delay(20, timeout.Token);
            }

            Assert.False(run.IsCompleted || search.IsCompleted);
            Assert.Equal((0, 0), (harness.Counts().Searchable, harness.Backend.Images));

            held.Set();
            var result = await run.WaitAsync(timeout.Token);
            Assert.Equal((5, 5, 0), (result.Thumbnailed, result.Embedded, result.Failed));
            Assert.Equal(StatusCodes.Status200OK, (await search.WaitAsync(timeout.Token)).Status);
        }
        finally
        {
            held.Set();
        }
    }

    [Fact]
    public async Task A_photo_made_while_the_backend_is_being_chosen_gets_to_the_model_once()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        for (var i = 0; i < 2; i++)
        {
            TestImages.WriteJpeg(harness.Photos.Combine($"{i}.jpg"), TestImages.Quadrants(320 + i, 240));
        }

        // Two failures are too few to give up on the model. Each photo tried twice would make four.
        harness.Backend.BeforeImage = _ => throw new InferenceException("not today");
        using var held = new ManualResetEventSlim();
        harness.Backend.ProbeHeld = held;
        try
        {
            await harness.RestartAsync(Token);
            var run = harness.RunAsync(Token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            while (harness.Counts().Browsable < 2)
            {
                await Task.Delay(20, timeout.Token);
            }

            await Task.Delay(100, timeout.Token);       // browsable a moment before it is handed on
            held.Set();
            await run.WaitAsync(timeout.Token);
        }
        finally
        {
            held.Set();
        }

        Assert.Equal((2, null), (harness.Backend.Images, harness.Embedder.Problem));
    }

    [Fact]
    public async Task Closing_while_the_backend_is_still_being_chosen_waits_for_nothing_and_lets_everyone_go()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        using var held = new ManualResetEventSlim();
        harness.Backend.ProbeHeld = held;
        try
        {
            await harness.RestartAsync(Token);
            var search = harness.Search.SearchAsync(new SearchRequest("a lake"), Token);

            await harness.Reconciler!.StopAsync(Token).WaitAsync(TimeSpan.FromSeconds(30), Token);

            var answer = await search.WaitAsync(TimeSpan.FromSeconds(30), Token);
            Assert.Equal((StatusCodes.Status503ServiceUnavailable, "NeonSift is closing."), (answer.Status, answer.Error?.Message));
        }
        finally
        {
            held.Set();
        }

        // The answer that comes in after all changes nothing.
        await harness.Embedder.Choice.WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.Equal(("none", "NeonSift is closing."), (harness.Embedder.BackendId, harness.Embedder.Problem));
    }

    [Fact]
    public async Task A_search_that_waits_for_the_backend_is_let_go_as_soon_as_the_engine_is_told_to_close()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        using var lifetime = new Closing();
        using var held = new ManualResetEventSlim();
        harness.Lifetime = lifetime;
        harness.Backend.ProbeHeld = held;
        try
        {
            await harness.RestartAsync(Token);
            var search = harness.Search.SearchAsync(new SearchRequest("a lake"), Token);

            // The web server stops before the services do, and waits for its requests: nobody has stopped the check yet.
            lifetime.StopApplication();

            var answer = await search.WaitAsync(TimeSpan.FromSeconds(30), Token);
            Assert.Equal((StatusCodes.Status503ServiceUnavailable, "NeonSift is closing."), (answer.Status, answer.Error?.Message));
        }
        finally
        {
            held.Set();
        }
    }

    [Fact]
    public async Task A_screen_that_only_listens_hears_how_many_photos_can_be_searched_once_the_check_is_over()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        for (var i = 0; i < 3; i++)
        {
            TestImages.WriteJpeg(harness.Photos.Combine($"{i}.jpg"), TestImages.Quadrants(320 + i, 240));
        }

        await harness.RunAsync(Token);
        var before = Assert.IsType<Idle>(harness.Hub.Current);
        Assert.Equal(3, before.Searchable);

        using var held = new ManualResetEventSlim();
        harness.Backend.ProbeHeld = held;
        try
        {
            // Another model, and an NPU that takes its time. The engine answers meanwhile, with the count there was.
            await harness.InstallModelAsync(Token, version: "2");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await using var listening = harness.Hub.SubscribeAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
            Assert.True(await listening.MoveNextAsync());
            Assert.Equal(before, listening.Current);

            // No scan is asked for and nobody asks for the status: it is said.
            held.Set();
            Assert.True(await listening.MoveNextAsync());
            Assert.Equal(before with { Searchable = 0, Changes = 0 }, listening.Current);      // changes are counted from each start
        }
        finally
        {
            held.Set();
        }
    }

    [Fact]
    public async Task The_resting_status_is_not_said_in_the_middle_of_a_run()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token);
        TestImages.WriteJpeg(harness.Photos.Combine("a.jpg"), TestImages.Quadrants(320, 240));
        using var letGo = new ManualResetEventSlim();
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Hasher.BeforeHash = _ =>
        {
            reading.TrySetResult();
            letGo.Wait(TimeSpan.FromMinutes(1));
        };
        try
        {
            var run = harness.RunAsync(Token);
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

            var said = harness.Service.RefreshRestingStatusAsync(Token);
            Assert.False(said.IsCompleted);

            letGo.Set();
            await run.WaitAsync(TimeSpan.FromSeconds(30), Token);
            await said.WaitAsync(TimeSpan.FromSeconds(30), Token);
            Assert.IsType<Idle>(harness.Hub.Current);
        }
        finally
        {
            letGo.Set();
        }
    }

    private sealed class Closing : Microsoft.Extensions.Hosting.IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => _stopping.Cancel();

        public void Dispose() => _stopping.Dispose();
    }

    [Fact]
    public async Task Idle_encoders_are_left_alone_while_a_scan_is_asked_for_or_under_way()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        TestImages.WriteJpeg(harness.Photos.Combine("a.jpg"), TestImages.Quadrants(320, 240));
        await harness.RunAsync(Token);
        using var idle = new IdleEncoders(
            harness.Embedder, harness.Service, TimeProvider.System, new ConfigurationBuilder().Build(), NullLogger<IdleEncoders>.Instance);

        harness.Service.RequestScan();          // nobody runs it here, so it stays asked for
        await idle.LookAsync(TimeSpan.Zero, Token);
        Assert.Equal(0, harness.Backend.LetGo);

        await harness.RestartAsync(Token);
        await harness.Embedder.EmbedTextAsync("a lake", Token);
        using var after = new IdleEncoders(
            harness.Embedder, harness.Service, TimeProvider.System, new ConfigurationBuilder().Build(), NullLogger<IdleEncoders>.Instance);
        await after.LookAsync(TimeSpan.Zero, Token);
        Assert.Equal(2, harness.Backend.LetGo);
    }

    [Fact]
    public async Task One_bad_photo_first_does_not_switch_embedding_off_for_the_rest()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        for (var i = 0; i < 6; i++)
        {
            Photo(harness, $"p{i}.jpg", (byte)(i * 40), 100, 100);
        }

        harness.Backend.BeforeImage = call =>
        {
            if (call == 1)
            {
                throw new InferenceException("the model choked on the very first one");
            }
        };

        var result = await harness.RunAsync(Token);

        Assert.True(harness.Embedder.IsReady, harness.Embedder.Problem);
        Assert.Equal((5, 1), (result.Embedded, result.Failed));
        var failed = Assert.Single(harness.Listing(), asset => asset.FailureReason is not null);
        Assert.Equal((PipelineState.Thumbnailed, EmbedStage.InferenceFailed), (failed.PipelineState, failed.FailureReason));
    }

    [Fact]
    public async Task A_new_model_version_embeds_everything_again_and_going_back_costs_nothing()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        Photo(harness, "one.jpg", 250, 120, 0);
        Photo(harness, "two.jpg", 0, 120, 250);
        await harness.RunAsync(Token);
        var before = harness.Embedding(harness.Asset("one.jpg")!)!;

        await harness.InstallModelAsync(Token, version: "2", dimensions: 12);

        // Until the new vectors exist the photos are browsable, not searchable.
        Assert.Equal((2L, 0L), (harness.Counts().Browsable, harness.Counts().Searchable));
        harness.Backend.Reset();
        var second = await harness.RunAsync(Token);

        Assert.Equal((2, 2), (second.Embedded, harness.Backend.Images));
        Assert.Equal(12, harness.Embedding(harness.Asset("one.jpg")!)!.Length);
        Assert.Equal(4, harness.EmbeddingRows());

        await harness.InstallModelAsync(Token, version: "1");
        harness.Backend.Reset();
        await harness.RunAsync(Token);

        Assert.Equal(0, harness.Backend.Images);
        Assert.Equal(2L, harness.Counts().Searchable);
        Assert.Equal(before, harness.Embedding(harness.Asset("one.jpg")!)!);
    }

    [Fact]
    public async Task Photos_on_an_unplugged_drive_are_still_embedded_from_their_cached_previews()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        Photo(harness, "one.jpg", 90, 10, 160);
        await harness.RunAsync(Token);
        await harness.InstallModelAsync(Token);
        harness.Probe.Online = false;

        var offline = await harness.RunAsync(Token);

        Assert.Equal((1, 1, 0), (offline.OfflineRoots, offline.Embedded, offline.Missing));
        Assert.Equal(PipelineState.Embedded, harness.Asset("one.jpg")!.PipelineState);
    }

    [Fact]
    public async Task A_preview_lost_from_the_cache_is_made_again_before_the_photo_is_embedded()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        Photo(harness, "one.jpg", 30, 160, 90);
        await harness.RunAsync(Token);
        await harness.InstallModelAsync(Token);
        File.Delete(harness.Thumbnails.PathFor(harness.Asset("one.jpg")!.ContentHash, ThumbnailSize.Preview));

        // The embedding stage sends the photo back for a thumbnail. Whether the thumbnail stage
        // sees that in the same run depends on which of the two looked first, so allow a second run.
        var first = await harness.RunAsync(Token);
        var second = await harness.RunAsync(Token);

        Assert.Equal(0, first.Failed + second.Failed);
        Assert.Equal((1, 1), (first.Thumbnailed + second.Thumbnailed, first.Embedded + second.Embedded));
        Assert.Equal(PipelineState.Embedded, harness.Asset("one.jpg")!.PipelineState);
        Assert.True(File.Exists(harness.Thumbnails.PathFor(harness.Asset("one.jpg")!.ContentHash, ThumbnailSize.Preview)));
    }

    [Fact]
    public async Task A_preview_that_is_not_a_picture_is_recorded_against_the_photo_which_stays_browsable()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true);
        Photo(harness, "one.jpg", 30, 60, 90);
        await harness.RunAsync(Token);
        await harness.InstallModelAsync(Token);
        File.WriteAllBytes(harness.Thumbnails.PathFor(harness.Asset("one.jpg")!.ContentHash, ThumbnailSize.Preview), [1, 2, 3]);

        var result = await harness.RunAsync(Token);

        var asset = harness.Asset("one.jpg")!;
        Assert.Equal((0, 1), (result.Embedded, result.Failed));
        Assert.Equal((PipelineState.Thumbnailed, EmbedStage.PreviewUnreadable), (asset.PipelineState, asset.FailureReason));
        Assert.Equal(0, harness.Backend.Images);
    }

    [Fact]
    public async Task A_changed_file_is_embedded_again_and_the_old_vector_goes_at_the_next_start()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        var path = Photo(harness, "one.jpg", 250, 250, 250);
        await harness.RunAsync(Token);
        var before = harness.Embedding(harness.Asset("one.jpg")!)!;

        Photo(harness, "one.jpg", 5, 5, 220, width: 400);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        var changed = await harness.RunAsync(Token);

        Assert.Equal((1, 1), (changed.Changed, changed.Embedded));
        Assert.True(TensorPrimitives.Dot(before, harness.Embedding(harness.Asset("one.jpg")!)!) < 0.999f);
        Assert.Equal(2, harness.EmbeddingRows());

        await harness.RestartAsync(Token);

        Assert.Equal(1, harness.EmbeddingRows());
        Assert.Equal(1L, harness.Counts().Searchable);
    }

    [Fact]
    public async Task The_status_names_the_backend_while_embedding_and_counts_what_is_searchable_when_idle()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, model: true);
        for (var i = 0; i < 4; i++)
        {
            Photo(harness, $"p{i}.jpg", (byte)(i * 60), 30, 200);
        }

        NeonSift.Contracts.Processing? seen = null;
        harness.Backend.BeforeImage = call =>
        {
            if (call == 3)
            {
                // Long enough for a status report to go out mid-run.
                var until = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < until && (seen = harness.Hub.Current as NeonSift.Contracts.Processing) is null)
                {
                    Thread.Sleep(20);
                }
            }
        };

        await harness.RunAsync(Token);

        Assert.NotNull(seen);
        Assert.Equal("fake", seen.Backend);
        Assert.Equal(new NeonSift.Contracts.Idle(4, 4, 4, Changes: 1), harness.Service.GetStatus());
    }
}
