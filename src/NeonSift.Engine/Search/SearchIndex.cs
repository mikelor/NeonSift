using System.Numerics.Tensors;
using Microsoft.Data.Sqlite;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Search;

/// <summary>
/// Keeps the in-memory index in step with the catalog. The catalog is the truth; this is a
/// copy made for speed, rebuilt from it and never written back.
/// <list type="bullet">
/// <item>Vectors are read once (all of them at the first search or at start-up) and after that
/// only the ones the index has not seen.</item>
/// <item>The rows (which photos are searchable, on which volume, taken when) are read again
/// whenever the catalog has been written to since the last look. That is one short query, so
/// moves, deletions, removed folders and newly embedded photos need no hooks of their own.</item>
/// <item>While the catalog is changing all the time (a scan is running) and reading the rows
/// has become slow enough to notice, a search may use rows up to two seconds old.</item>
/// </list>
/// </summary>
internal sealed partial class SearchIndex(CatalogDatabase database, TimeProvider time, ILogger<SearchIndex> logger) : IDisposable
{
    // A refresh quicker than this is always done. A slower one is not repeated until ten
    // times its own cost has passed, and never held back longer than the limit.
    private static readonly TimeSpan s_alwaysRefreshBelow = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan s_longestStale = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private readonly Dictionary<UInt128, int> _slots = [];

    private VectorBlock? _vectors;
    private StoredModel? _model;
    private IndexSnapshot? _snapshot;
    private long _seenVersion = -1;
    private long _refreshedAt;
    private TimeSpan _lastCost;
    private long _rowsCostTicks;

    /// <summary>How long the last look at the catalog took.</summary>
    public TimeSpan LastRefreshCost => _lastCost;

    /// <summary>The index as it is now, brought up to date first when the catalog has changed.</summary>
    public async ValueTask<IndexSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _snapshot) is { } current && !IsDue())
        {
            return current;
        }

        await _refreshing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_snapshot is { } raced && !IsDue())
            {
                return raced;
            }

            // SQLite calls block, and the first load reads every vector: not on a request thread.
            return await Task.Run(Refresh, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _refreshing.Release();
        }
    }

    private bool IsDue()
    {
        if (database.WriteVersion == Volatile.Read(ref _seenVersion))
        {
            return false;
        }

        var cost = TimeSpan.FromTicks(Volatile.Read(ref _rowsCostTicks));
        if (cost < s_alwaysRefreshBelow)
        {
            return true;
        }

        var wait = cost * 10 < s_longestStale ? cost * 10 : s_longestStale;
        return time.GetElapsedTime(Volatile.Read(ref _refreshedAt)) >= wait;
    }

    private IndexSnapshot Refresh()
    {
        var started = time.GetTimestamp();

        // Read before the rows: a write that lands meanwhile leaves the version behind, so the next search looks again.
        var version = database.WriteVersion;
        var (snapshot, loaded, all) = database.Read(Build);

        _lastCost = time.GetElapsedTime(started);

        // Reading every vector says nothing about what the next look at the rows will cost,
        // so a full load holds nothing back: the look after it is always taken, and measured.
        Volatile.Write(ref _rowsCostTicks, all ? 0 : _lastCost.Ticks);
        Volatile.Write(ref _refreshedAt, time.GetTimestamp());
        Volatile.Write(ref _seenVersion, version);
        Volatile.Write(ref _snapshot, snapshot);

        if (all)
        {
            LogLoaded(loaded, snapshot.Rows.Count, snapshot.Model, _lastCost.TotalMilliseconds);
        }

        return snapshot;
    }

    private (IndexSnapshot Snapshot, int VectorsLoaded, bool ReadAll) Build(SqliteConnection connection)
    {
        // One snapshot of the catalog for the model, the vectors and the rows.
        using var transaction = connection.BeginTransaction(deferred: true);

        var model = EmbeddingStore.ActiveModel(connection, transaction);
        if (model is null)
        {
            return (IndexSnapshot.Empty, 0, false);
        }

        var loaded = 0;
        var all = _model != model || _vectors is null;
        if (all)
        {
            // First use, or another model: its vectors are a different space, so start again.
            _model = model;
            _vectors = new VectorBlock(model.Dimensions);
            _slots.Clear();
        }

        var vectors = _vectors!;
        if (all)
        {
            loaded = EmbeddingStore.Visit(connection, transaction, model.ModelId, model.Dimensions, (hash, halves) =>
            {
                TensorPrimitives.ConvertToSingle(halves, vectors.Append(out var slot));
                _slots[Key(hash)] = slot;
            });
        }

        var volumes = new List<Guid>();
        var volumeIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var rows = new List<IndexRow>(_slots.Count);
        var hashBuffer = new byte[16];

        // julianday counts from noon, so half a day is added before the fraction is dropped.
        using (var command = connection.Command(
            """
            SELECT AssetId, ContentHash, VolumeId, CAST(julianday(substr(CapturedAt, 1, 10)) + 0.5 AS INTEGER)
            FROM Assets
            WHERE PipelineState = 3 AND ContentHash IS NOT NULL;
            """, transaction))
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.GetBytes(1, 0, hashBuffer, 0, hashBuffer.Length) != hashBuffer.Length)
                {
                    continue;
                }

                var key = Key(hashBuffer);
                if (!_slots.TryGetValue(key, out var slot))
                {
                    // Embedded since the vectors were read. A photo called searchable without a
                    // vector for this model (a model change not yet reconciled) is left out.
                    if (EmbeddingStore.Get(connection, hashBuffer, model.ModelId, transaction) is not { } vector || vector.Length != model.Dimensions)
                    {
                        continue;
                    }

                    vector.CopyTo(vectors.Append(out slot));
                    _slots[key] = slot;
                    loaded++;
                }

                var volumeText = reader.GetString(2);
                if (!volumeIndex.TryGetValue(volumeText, out var volume))
                {
                    volume = volumes.Count;
                    volumeIndex[volumeText] = volume;
                    volumes.Add(Guid.Parse(volumeText));
                }

                var day = reader.IsDBNull(3) ? IndexRow.NoDay : checked((int)(reader.GetInt64(3) - JulianDayOfDayNumberZero));
                rows.Add(new IndexRow(reader.GetInt64(0), slot, volume, day));
            }
        }

        // By slot, so the scan reads memory in order and copies of one picture are neighbours; then by id, so the order is stable.
        var sorted = rows.ToArray();
        Array.Sort(sorted, static (a, b) => a.Slot != b.Slot ? a.Slot.CompareTo(b.Slot) : a.AssetId.CompareTo(b.AssetId));

        return (new IndexSnapshot(model.Dimensions, vectors.Chunks, sorted, [.. volumes], model.ModelId, $"{model.Name} ({model.Version})"), loaded, all);
    }

    /// <summary>The Julian day number of 1 January of year 1, which is <see cref="DateOnly.DayNumber"/> zero.</summary>
    private const long JulianDayOfDayNumberZero = 1_721_426;

    private static UInt128 Key(ReadOnlySpan<byte> hash) =>
        new(BitConverter.ToUInt64(hash[..8]), BitConverter.ToUInt64(hash[8..]));

    public void Dispose() => _refreshing.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Search index: {Vectors} vectors read, {Photos} photos searchable with {Model}, in {Milliseconds:F0} ms")]
    private partial void LogLoaded(int vectors, int photos, string model, double milliseconds);
}
