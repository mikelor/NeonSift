using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Api;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>A model is its files (design 11.7): other files under the same name are another model.</summary>
public sealed class ModelIdentityTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Other_files_under_the_same_id_and_version_embed_the_photos_again_and_say_why()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true, model: true);
        await AddPhotoAsync(harness);
        Assert.Equal((1, 1L, null), (harness.Backend.Images, harness.EmbeddingRows(), Note(harness)));

        // The same size, so only the content tells them apart.
        await File.WriteAllBytesAsync(Path.Combine(harness.ModelsDirectory, "image.bin"), [9, 9, 9], Token);
        await harness.RestartAsync(Token);

        Assert.Equal(0, harness.Counts().Searchable);
        Assert.Contains("1 photo is still to be made searchable again", Note(harness), StringComparison.Ordinal);

        // Closed before it was done: the reason is as true at the next start.
        await harness.RestartAsync(Token);
        Assert.Contains("1 photo is still", Note(harness), StringComparison.Ordinal);

        await harness.RunAsync(Token);
        Assert.Equal((2, 2L, 1L), (harness.Backend.Images, harness.EmbeddingRows(), harness.Counts().Searchable));
        Assert.Null(Note(harness));
    }

    [Fact]
    public async Task A_photo_that_was_never_searchable_is_not_said_to_be_made_so_again()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true, model: true);
        await AddPhotoAsync(harness);
        await harness.InstallModelAsync(Token, version: "2");
        await harness.RunAsync(Token);

        await harness.Database.WriteAsync((c, t) => Execute(c, t,
            """
            INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash)
            SELECT VolumeId, 'new.jpg', 1, 'then', 'jpeg', 2, 'now', x'77' FROM Volumes LIMIT 1;
            """), Token);

        Assert.Null(Note(harness));
    }

    [Fact]
    public async Task The_same_files_touched_or_put_back_embed_nothing_again()
    {
        await using var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true, model: true);
        await AddPhotoAsync(harness);
        var file = Path.Combine(harness.ModelsDirectory, "image.bin");

        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
        await harness.RestartAsync(Token);
        Assert.Equal((1L, null), (harness.Counts().Searchable, Note(harness)));

        // The text half makes no stored vector.
        await File.WriteAllBytesAsync(Path.Combine(harness.ModelsDirectory, "text.bin"), [1, 2, 3, 4, 5], Token);
        await harness.RestartAsync(Token);
        await harness.RunAsync(Token);
        Assert.Equal((1, 1L), (harness.Backend.Images, harness.Counts().Searchable));
    }

    [Fact]
    public async Task A_file_is_hashed_once_and_again_only_when_it_has_changed()
    {
        using var data = new TempFolder("neonsift-data");
        await using var database = Open(data);
        var models = Path.Combine(data.Path, "models");
        FakeModel.Write(models);
        var store = new ModelStore(new CatalogOptions(data.Path), new ConfigurationBuilder().Build(), NullLogger<ModelStore>.Instance);

        var first = await ModelFingerprint.ComputeAsync(store, "cpu", database, Token);
        var written = database.WriteVersion;
        Assert.Equal(first, await ModelFingerprint.ComputeAsync(store, "npu", database, Token));    // the same files, whatever runs them
        Assert.Equal(written, database.WriteVersion);

        var file = Path.Combine(models, "image.bin");
        await File.WriteAllBytesAsync(file, [1, 2, 3], Token);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.NotEqual(first, await ModelFingerprint.ComputeAsync(store, "cpu", database, Token));
    }

    [Fact]
    public async Task A_v0_1_catalog_keeps_its_embeddings_and_takes_the_key_of_the_files_it_finds()
    {
        using var data = new TempFolder("neonsift-data");
        await using (var old = Open(data, [.. Migrator.Embedded.Take(5)]))
        {
            await old.WriteAsync((c, t) => Execute(c, t,
                """
                INSERT INTO Volumes (VolumeId, Label, IsRemovable, LastSeenUtc) VALUES ('v', 'Label', 0, 'now');
                INSERT INTO Assets (VolumeId, RelativePath, FileSizeBytes, FileModifiedUtc, MediaType, PipelineState, FirstSeenUtc, ContentHash)
                VALUES ('v', 'a.jpg', 1, 'then', 'jpeg', 3, 'now', x'01');
                INSERT INTO Models (ModelId, Name, Version, Dimensions, IsActive) VALUES (7, 'm', '1', 8, 1);
                INSERT INTO Embeddings (ContentHash, ModelId, Vector) VALUES (x'01', 7, zeroblob(16));
                """), Token);
        }

        await using var database = Open(data);

        var result = await database.WriteAsync((c, t) => EmbeddingStore.Reconcile(c, t, new ModelIdentity("m", "1", 8, "these")), Token);
        Assert.Equal(new EmbeddingReconciliation(7, 0, 0, 0, 0), result);

        // From here on the files are known, and others are another model.
        var other = await database.WriteAsync((c, t) => EmbeddingStore.Reconcile(c, t, new ModelIdentity("m", "1", 8, "others")), Token);
        Assert.NotEqual(7, other.ModelId);
        Assert.Equal(1, other.SentBack);
        Assert.Equal(1, (await database.WriteAsync((c, t) => EmbeddingStore.Reconcile(c, t, new ModelIdentity("m", "1", 8, "these")), Token)).Recognized);

        // Foreign keys are enforced again after the migration that needed them off.
        await Assert.ThrowsAsync<SqliteException>(() => database.WriteAsync(
            (c, t) => Execute(c, t, "INSERT INTO Embeddings (ContentHash, ModelId, Vector) VALUES (x'02', 999, zeroblob(16));"), Token));
    }

    [Fact]
    public async Task A_rebuild_that_would_break_a_reference_is_refused_and_changes_nothing()
    {
        using var data = new TempFolder("neonsift-data");
        await using (var first = Open(data))
        {
            await first.WriteAsync((c, t) => Execute(c, t,
                """
                INSERT INTO Models (ModelId, Name, Version, Dimensions, IsActive) VALUES (7, 'm', '1', 8, 1);
                INSERT INTO Embeddings (ContentHash, ModelId, Vector) VALUES (x'01', 7, zeroblob(16));
                """), Token);
        }

        var careless = new Migration(Migrator.Embedded.Count + 1, "careless", Migrator.ForeignKeysOff + "\nDELETE FROM Models;");
        var refused = Assert.Throws<InvalidOperationException>(() => Open(data, [.. Migrator.Embedded, careless]));
        Assert.Contains("'careless' would break the catalog: rows in Embeddings that refer to Models", refused.Message, StringComparison.Ordinal);

        await using var again = Open(data);
        Assert.Equal(7, again.Read(c => EmbeddingStore.ActiveModel(c))!.ModelId);
    }

    [Fact]
    public async Task A_catalog_damaged_before_the_upgrade_is_left_alone_and_the_person_told_what_to_do()
    {
        using var data = new TempFolder("neonsift-data");
        await using (var old = Open(data, [.. Migrator.Embedded.Take(5)]))
        {
            await old.WriteAsync((c, t) => Execute(c, t, "INSERT INTO Models (ModelId, Name, Version, Dimensions, IsActive) VALUES (7, 'm', '1', 8, 1);"), Token);
        }

        using (var outside = new SqliteConnection($"Data Source={new CatalogOptions(data.Path).DatabasePath};Foreign Keys=False;Pooling=False"))
        {
            outside.Open();
            using var command = outside.Command("INSERT INTO Embeddings (ContentHash, ModelId, Vector) VALUES (x'01', 8, zeroblob(16)), (x'02', 8, zeroblob(16));");
            command.ExecuteNonQuery();
        }

        var refused = Assert.Throws<InvalidOperationException>(() => Open(data));

        Assert.Contains("rows in Embeddings that refer to Models rows that do not exist (2)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("move the files whose names begin with catalog.db out of", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_backend_with_other_image_files_is_not_fallen_back_to()
    {
        using var data = new TempFolder("neonsift-data");
        var models = Path.Combine(data.Path, "models");
        FakeModel.Write(models);
        await File.WriteAllBytesAsync(Path.Combine(models, "small.bin"), new byte[4], Token);
        var manifest = FakeModel.Manifest().Replace(
            "\"backends\": {",
            """
            "backends": {
              "npu": { "imageEncoder": [ { "path": "small.bin", "bytes": 4 } ], "textEncoder": [ { "path": "text.bin", "bytes": 5 } ] },
            """, StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(models, ModelStore.ManifestFileName), manifest, Token);

        var configuration = new ConfigurationBuilder().Build();
        var store = new ModelStore(new CatalogOptions(data.Path), configuration, NullLogger<ModelStore>.Instance);
        var npu = new NamedBackend("npu") { LoadFailure = new InferenceException("graph not supported") };
        var fake = new FakeBackend();
        await using var embedder = new Embedder(store, [npu, fake], configuration, NullLogger<Embedder>.Instance, FakeModel.Tokenizer);

        await Assert.ThrowsAsync<InferenceException>(async () => await embedder.EmbedImageAsync(
            new NeonSift.Engine.Media.PixelBuffer(4, 4, new byte[48]), new float[FakeBackend.DefaultDimensions], Token));
        Assert.Equal(("npu", 0), (embedder.BackendId, fake.Loads));
    }

    private static string? Note(IngestionHarness harness) => SystemEndpoints.ModelNote(harness.Embedder, harness.Database);

    private static async Task AddPhotoAsync(IngestionHarness harness)
    {
        var bgr = new byte[320 * 240 * 3];
        Array.Fill(bgr, (byte)120);
        await File.WriteAllBytesAsync(
            Path.Combine(harness.Photos.Path, "a.jpg"),
            TestImages.Codec.EncodeJpeg(new NeonSift.Engine.Media.PixelBuffer(320, 240, bgr), int.MaxValue), Token);
        await harness.RunAsync(Token);
    }

    private static CatalogDatabase Open(TempFolder data, IReadOnlyList<Migration>? migrations = null) =>
        new(new CatalogOptions(data.Path), NullLogger<CatalogDatabase>.Instance, migrations ?? Migrator.Embedded);

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.Command(sql, transaction);
        command.ExecuteNonQuery();
    }
}
