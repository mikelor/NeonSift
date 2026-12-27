using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Data;

/// <summary>Every embedding of one model, as search scans them: 32-bit floats, one vector after another.</summary>
/// <param name="Hashes">The content hash of each vector, 16 bytes each, in the same order.</param>
/// <param name="Vectors">Count x Dimensions floats.</param>
internal sealed record EmbeddingSet(int Count, int Dimensions, byte[] Hashes, float[] Vectors);

/// <summary>What a start-up check of the embeddings changed.</summary>
internal readonly record struct EmbeddingReconciliation(long ModelId, int SentBack, int Recognized, int FailuresCleared, int Pruned);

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

    /// <summary>Finds or adds the model and makes it the one in use.</summary>
    public static long EnsureActiveModel(SqliteConnection connection, SqliteTransaction transaction, string name, string version, int dimensions)
    {
        long modelId;
        using (var find = connection.Command("SELECT ModelId, Dimensions FROM Models WHERE Name = @name AND Version = @version;", transaction))
        {
            using var reader = find.With("@name", name).With("@version", version).ExecuteReader();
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
                "INSERT INTO Models (Name, Version, Dimensions, IsActive) VALUES (@name, @version, @dimensions, 0) RETURNING ModelId;", transaction);
            modelId = (long)insert.With("@name", name).With("@version", version).With("@dimensions", dimensions).ExecuteScalar()!;
        }

        using var activate = connection.Command("UPDATE Models SET IsActive = (ModelId = @id) WHERE IsActive <> (ModelId = @id);", transaction);
        activate.With("@id", modelId).ExecuteNonQuery();
        return modelId;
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
        SqliteConnection connection, SqliteTransaction transaction, string name, string version, int dimensions)
    {
        var modelId = EnsureActiveModel(connection, transaction, name, version, dimensions);

        int Run(string sql)
        {
            using var command = connection.Command(sql, transaction);
            return command.With("@model", modelId).ExecuteNonQuery();
        }

        const string HasEmbedding =
            "EXISTS (SELECT 1 FROM Embeddings e WHERE e.ContentHash = Assets.ContentHash AND e.ModelId = @model)";

        var sentBack = Run($"UPDATE Assets SET PipelineState = 2 WHERE PipelineState = 3 AND NOT {HasEmbedding};");
        var recognized = Run($"UPDATE Assets SET PipelineState = 3, FailureReason = NULL WHERE PipelineState = 2 AND {HasEmbedding};");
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
    public static float[]? Get(SqliteConnection connection, byte[] contentHash, long modelId)
    {
        using var command = connection.Command("SELECT Vector FROM Embeddings WHERE ContentHash = @hash AND ModelId = @model;");
        return command.With("@hash", contentHash).With("@model", modelId).ExecuteScalar() is byte[] blob ? ToSingles(blob) : null;
    }

    /// <summary>Every embedding of a model, for the in-memory index search scans.</summary>
    /// <remarks>
    /// Takes a connection that is not in a transaction. The count that sizes the block and the
    /// rows that fill it are two statements; outside a transaction each would see the catalog
    /// as it was when it started, and an embedding saved in between would be left out.
    /// <para>
    /// The vectors are one array, which .NET caps at about 2.1 billion elements: 2.7 million
    /// photos at 768 dimensions, and 307 MB per 100,000. Past the cap this throws
    /// <see cref="InvalidDataException"/>; the index that search builds on it (sprint 7)
    /// is where a larger library would be split.
    /// </para>
    /// </remarks>
    public static EmbeddingSet LoadAll(SqliteConnection connection, long modelId, int dimensions)
    {
        // Deferred: the snapshot is taken at the first read and no write lock is asked for.
        using var snapshot = connection.BeginTransaction(deferred: true);

        int count;
        using (var counting = connection.Command("SELECT COUNT(*) FROM Embeddings WHERE ModelId = @model;", snapshot))
        {
            count = checked((int)(long)counting.With("@model", modelId).ExecuteScalar()!);
        }

        if ((long)count * dimensions > Array.MaxLength)
        {
            throw new InvalidDataException($"{count:N0} embeddings of {dimensions} dimensions do not fit in one block.");
        }

        var hashes = new byte[count * HashLength];
        var vectors = new float[count * dimensions];

        using var command = connection.Command("SELECT ContentHash, Vector FROM Embeddings WHERE ModelId = @model ORDER BY ContentHash;", snapshot);
        using var reader = command.With("@model", modelId).ExecuteReader();

        var blob = new byte[dimensions * 2];
        var read = 0;
        while (read < count && reader.Read())
        {
            if (reader.GetBytes(0, 0, hashes, read * HashLength, HashLength) != HashLength ||
                reader.GetBytes(1, 0, blob, 0, blob.Length) != blob.Length)
            {
                throw new InvalidDataException("An embedding in the catalog has the wrong size for its model.");
            }

            TensorPrimitives.ConvertToSingle(MemoryMarshal.Cast<byte, Half>(blob), vectors.AsSpan(read * dimensions, dimensions));
            read++;
        }

        // Both statements read the same snapshot, so anything else means the catalog itself is inconsistent.
        if (read != count || reader.Read())
        {
            throw new InvalidDataException("The embeddings in the catalog changed while they were being read.");
        }

        return new EmbeddingSet(count, dimensions, hashes, vectors);
    }

    private static float[] ToSingles(byte[] blob)
    {
        var singles = new float[blob.Length / 2];
        TensorPrimitives.ConvertToSingle(MemoryMarshal.Cast<byte, Half>(blob), singles);
        return singles;
    }
}
