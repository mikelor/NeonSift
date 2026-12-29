using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Data;

/// <summary>A model as the catalog recorded it when its first embedding was stored.</summary>
internal sealed record StoredModel(long ModelId, string Name, string Version, int Dimensions);

/// <summary>Receives one stored embedding: its 16-byte content hash and its vector as stored. Both spans are reused for the next one.</summary>
internal delegate void EmbeddingVisitor(ReadOnlySpan<byte> contentHash, ReadOnlySpan<Half> vector);

/// <summary>What a start-up check of the embeddings changed.</summary>
internal readonly record struct EmbeddingReconciliation(long ModelId, int SentBack, int Recognized, int FailuresCleared, int Pruned);

/// <summary>What names the space vectors live in.</summary>
/// <param name="FilesKey">From <see cref="Inference.ModelFingerprint"/>: other files are another model, whatever the name and version say.</param>
internal sealed record ModelIdentity(string Name, string Version, int Dimensions, string FilesKey);

/// <summary>
/// SQL for <c>Models</c> and <c>Embeddings</c>, and the asset states that depend on them.
/// Vectors are stored as 16-bit floats (half the size; the loss is far below what separates
/// two photos) and read back as 32-bit floats, which is what the search scan computes with.
/// </summary>
internal static class EmbeddingStore
{
    /// <summary>The start of every failure reason this stage records.</summary>
    public const string FailurePrefix = "embed: ";

    private const int HashLength = 16;

    /// <summary>
    /// Finds or adds the model and makes it the one in use. A model recorded before its files
    /// were (v0.1) is taken to be the one with these files and gets their key: there is no
    /// telling now, and the alternative is embedding every library again.
    /// </summary>
    public static long EnsureActiveModel(SqliteConnection connection, SqliteTransaction transaction, ModelIdentity model)
    {
        var (name, version, dimensions, filesKey) = model;
        long modelId;
        using (var find = connection.Command(
            """
            SELECT ModelId, Dimensions FROM Models
            WHERE Name = @name AND Version = @version AND (FilesKey = @files OR FilesKey IS NULL)
            ORDER BY FilesKey IS NULL LIMIT 1;
            """, transaction))
        {
            using var reader = find.With("@name", name).With("@version", version).With("@files", filesKey).ExecuteReader();
            if (reader.Read())
            {
                modelId = reader.GetInt64(0);
                if (reader.GetInt64(1) != dimensions)
                {
                    // The same name and version must mean the same model; its vectors would be unreadable otherwise.
                    throw new InvalidDataException(
                        $"The catalog knows model {name} {version} with {reader.GetInt64(1)} dimensions, but its manifest now says {dimensions}. Give the changed model a new version.");
                }
            }
            else
            {
                modelId = -1;
            }
        }

        if (modelId < 0)
        {
            using var insert = connection.Command(
                "INSERT INTO Models (Name, Version, Dimensions, IsActive, FilesKey) VALUES (@name, @version, @dimensions, 0, @files) RETURNING ModelId;", transaction);
            modelId = (long)insert.With("@name", name).With("@version", version).With("@dimensions", dimensions).With("@files", filesKey).ExecuteScalar()!;
        }
        else
        {
            using var adopt = connection.Command("UPDATE Models SET FilesKey = @files WHERE ModelId = @id AND FilesKey IS NULL;", transaction);
            adopt.With("@files", filesKey).With("@id", modelId).ExecuteNonQuery();
        }

        using var activate = connection.Command("UPDATE Models SET IsActive = (ModelId = @id) WHERE IsActive <> (ModelId = @id);", transaction);
        activate.With("@id", modelId).ExecuteNonQuery();
        return modelId;
    }

    /// <summary>The hash recorded for a model file, or null when it is not known or the file has changed since.</summary>
    /// <param name="modifiedUtc">When the file was last written, as <c>ToDbText</c> writes it; compared as text.</param>
    public static byte[]? KnownFileHash(SqliteConnection connection, string path, long bytes, string modifiedUtc)
    {
        using var command = connection.Command("SELECT Sha256 FROM ModelFiles WHERE Path = @path AND Bytes = @bytes AND ModifiedUtc = @modified;");
        return command.With("@path", path).With("@bytes", bytes).With("@modified", modifiedUtc).ExecuteScalar() as byte[];
    }

    public static void RememberFileHash(
        SqliteConnection connection, SqliteTransaction transaction, string path, long bytes, string modifiedUtc, byte[] sha256)
    {
        using var command = connection.Command(
            "INSERT OR REPLACE INTO ModelFiles (Path, Bytes, ModifiedUtc, Sha256) VALUES (@path, @bytes, @modified, @hash);", transaction);
        command.With("@path", path).With("@bytes", bytes).With("@modified", modifiedUtc).With("@hash", sha256).ExecuteNonQuery();
    }

    public static bool Has(SqliteConnection connection, byte[] contentHash, long modelId)
    {
        using var command = connection.Command("SELECT 1 FROM Embeddings WHERE ContentHash = @hash AND ModelId = @model;");
        return command.With("@hash", contentHash).With("@model", modelId).ExecuteScalar() is not null;
    }

    public static long Count(SqliteConnection connection, long modelId)
    {
        using var command = connection.Command("SELECT COUNT(*) FROM Embeddings WHERE ModelId = @model;");
        return (long)command.With("@model", modelId).ExecuteScalar()!;
    }

    /// <summary>
    /// Stores the embedding of some content and makes every browsable asset with that content
    /// searchable, in one transaction: an embedding is never stored without its assets
    /// knowing, and never claimed without being stored.
    /// </summary>
    /// <returns>How many assets became searchable.</returns>
    public static int Save(SqliteConnection connection, SqliteTransaction transaction, byte[] contentHash, long modelId, ReadOnlySpan<float> vector)
    {
        var halves = new Half[vector.Length];
        TensorPrimitives.ConvertToHalf(vector, halves);

        using (var insert = connection.Command(
            "INSERT OR REPLACE INTO Embeddings (ContentHash, ModelId, Vector) VALUES (@hash, @model, @vector);", transaction))
        {
            insert.With("@hash", contentHash).With("@model", modelId)
                .With("@vector", MemoryMarshal.AsBytes(halves.AsSpan()).ToArray()).ExecuteNonQuery();
        }

        return MarkEmbedded(connection, transaction, contentHash);
    }

    /// <summary>Makes browsable assets with this content searchable; its embedding is already stored.</summary>
    public static int MarkEmbedded(SqliteConnection connection, SqliteTransaction transaction, byte[] contentHash)
    {
        using var update = connection.Command(
            "UPDATE Assets SET PipelineState = 3, FailureReason = NULL WHERE ContentHash = @hash AND PipelineState = 2;", transaction);
        return update.With("@hash", contentHash).ExecuteNonQuery();
    }

    /// <summary>
    /// Records that this content could not be embedded. The assets stay browsable: the state
    /// does not change, only the reason is kept, and it stops the next run trying again.
    /// </summary>
    public static int SetFailed(SqliteConnection connection, SqliteTransaction transaction, byte[] contentHash, string reason)
    {
        using var update = connection.Command(
            "UPDATE Assets SET FailureReason = @reason WHERE ContentHash = @hash AND PipelineState = 2;", transaction);
        return update.With("@reason", reason).With("@hash", contentHash).ExecuteNonQuery();
    }

    /// <summary>
    /// Browsable assets not yet searchable, whether or not their file can be read now: the
    /// embedding is made from the cached preview, so an unplugged drive does not hold it up.
    /// </summary>
    public static List<long> ListAwaitingEmbedding(SqliteConnection connection)
    {
        using var command = connection.Command(
            """
            SELECT AssetId FROM Assets
            WHERE PipelineState = 2 AND ContentHash IS NOT NULL AND (FailureReason IS NULL OR FailureReason NOT LIKE 'embed: %')
            ORDER BY AssetId;
            """);
        using var reader = command.ExecuteReader();

        var ids = new List<long>();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }

    /// <summary>
    /// How many photos wait for the model in use that another model had already embedded: the
    /// model has changed, and they are being made searchable again. Read from the catalog and
    /// not remembered, so it is as true after a restart as before one.
    /// </summary>
    public static long CountToEmbedAgain(SqliteConnection connection)
    {
        // Nearly every catalog has known one model, and is spared reading the list of content.
        using var others = connection.Command("SELECT EXISTS (SELECT 1 FROM Models WHERE IsActive = 0);");
        if ((long)others.ExecuteScalar()! == 0)
        {
            return 0;
        }

        using var count = connection.Command(
            """
            SELECT COUNT(*) FROM Assets
            WHERE PipelineState = 2 AND (FailureReason IS NULL OR FailureReason NOT LIKE 'embed: %')
              AND ContentHash IN (SELECT ContentHash FROM Embeddings WHERE ModelId IN (SELECT ModelId FROM Models WHERE IsActive = 0));
            """);
        return (long)count.ExecuteScalar()!;
    }

    /// <summary>
    /// Brings asset states into line with the embeddings stored for the model in use. Run
    /// once at start-up, when nothing else is writing.
    /// <list type="bullet">
    /// <item>Assets called searchable without an embedding for this model go back to be embedded (the model changed).</item>
    /// <item>Assets whose content already has one become searchable (a model that was used before is back).</item>
    /// <item>Earlier embedding failures are forgotten, so each start gives them one more try.</item>
    /// <item>Embeddings of content no asset has any more are deleted (changed files, removed folders).</item>
    /// </list>
    /// </summary>
    public static EmbeddingReconciliation Reconcile(
        SqliteConnection connection, SqliteTransaction transaction, ModelIdentity model)
    {
        var modelId = EnsureActiveModel(connection, transaction, model);

        int Run(string sql)
        {
            using var command = connection.Command(sql, transaction);
            return command.With("@model", modelId).ExecuteNonQuery();
        }

        // Written as "in the list of embedded content" and not as a look-up per asset: the
        // list is read once, in order, where a look-up per asset walks the embeddings (two
        // to a page, their vectors with them) a hundred thousand times. Measured at 100,000
        // photos on the X2 Elite: 0.14 s against 5.4 s, all of it before the engine listens.
        const string Embedded = "(SELECT ContentHash FROM Embeddings WHERE ModelId = @model)";

        var sentBack = Run($"UPDATE Assets SET PipelineState = 2 WHERE PipelineState = 3 AND (ContentHash IS NULL OR ContentHash NOT IN {Embedded});");
        var recognized = Run($"UPDATE Assets SET PipelineState = 3, FailureReason = NULL WHERE PipelineState = 2 AND ContentHash IN {Embedded};");
        var cleared = Run("UPDATE Assets SET FailureReason = NULL WHERE PipelineState = 2 AND FailureReason LIKE 'embed: %';");
        var pruned = PruneOrphans(connection, transaction);
        return new EmbeddingReconciliation(modelId, sentBack, recognized, cleared, pruned);
    }

    /// <summary>Deletes embeddings whose content no asset has any more.</summary>
    public static int PruneOrphans(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.Command(
            "DELETE FROM Embeddings WHERE ContentHash NOT IN (SELECT ContentHash FROM Assets WHERE ContentHash IS NOT NULL);", transaction);
        return command.ExecuteNonQuery();
    }

    /// <summary>One stored vector as 32-bit floats, or null.</summary>
    public static float[]? Get(SqliteConnection connection, byte[] contentHash, long modelId, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command("SELECT Vector FROM Embeddings WHERE ContentHash = @hash AND ModelId = @model;", transaction);
        return command.With("@hash", contentHash).With("@model", modelId).ExecuteScalar() is byte[] blob ? ToSingles(blob) : null;
    }

    /// <summary>The model whose embeddings are in use, or null when none has been used yet.</summary>
    public static StoredModel? ActiveModel(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.Command("SELECT ModelId, Name, Version, Dimensions FROM Models WHERE IsActive = 1 LIMIT 1;", transaction);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new StoredModel(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), checked((int)reader.GetInt64(3)))
            : null;
    }

    /// <summary>
    /// Hands every embedding of a model to <paramref name="visit"/>, one at a time, as it is
    /// stored (16-bit floats). Nothing is gathered here, so the caller decides how a large
    /// library is held in memory.
    /// </summary>
    /// <returns>How many there were.</returns>
    /// <exception cref="InvalidDataException">A stored vector does not have the model's size.</exception>
    public static int Visit(SqliteConnection connection, SqliteTransaction? transaction, long modelId, int dimensions, EmbeddingVisitor visit)
    {
        using var command = connection.Command("SELECT ContentHash, Vector FROM Embeddings WHERE ModelId = @model ORDER BY ContentHash;", transaction);
        using var reader = command.With("@model", modelId).ExecuteReader();

        var hash = new byte[HashLength];
        var blob = new byte[dimensions * 2];
        var count = 0;
        while (reader.Read())
        {
            // Asked with no buffer, GetBytes answers the stored length: longer is as wrong as shorter.
            if (reader.GetBytes(0, 0, null, 0, 0) != HashLength || reader.GetBytes(1, 0, null, 0, 0) != blob.Length)
            {
                throw new InvalidDataException("An embedding in the catalog has the wrong size for its model.");
            }

            reader.GetBytes(0, 0, hash, 0, HashLength);
            reader.GetBytes(1, 0, blob, 0, blob.Length);

            visit(hash, MemoryMarshal.Cast<byte, Half>(blob));
            count++;
        }

        return count;
    }

    private static float[] ToSingles(byte[] blob)
    {
        var singles = new float[blob.Length / 2];
        TensorPrimitives.ConvertToSingle(MemoryMarshal.Cast<byte, Half>(blob), singles);
        return singles;
    }
}
