using System.Numerics.Tensors;
using Microsoft.Data.Sqlite;
using NeonSift.Engine.Data;
using NeonSift.Engine.Ingestion;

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
/// <item>Once reading the rows has become slow enough to notice (a large library), a search
/// never waits for it: it uses the rows it has and the read happens behind it, no more often
/// than ten times its own cost, and at least every two seconds while searches keep coming.
/// Only one that asks for what is there now waits.</item>
/// </list>
/// The work itself stops only when the engine does (<paramref name="stopping"/>), not when
/// the search that set it off is abandoned: a load thrown away because somebody typed
/// another letter would only have to be done again.
/// </summary>
internal sealed partial class SearchIndex(
    CatalogDatabase database, TimeProvider time, ILogger<SearchIndex> logger, CancellationToken stopping = default) : IDisposable
{
    // A refresh quicker than this is always done. A slower one is not repeated until ten
    // times its own cost has passed, and never held back longer than the limit.
    private static readonly TimeSpan s_alwaysRefreshBelow = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan s_longestStale = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private Dictionary<UInt128, int> _slots = [];
    private int _reportedUnreadable;

    private VectorBlock? _vectors;
    private StoredModel? _model;
    private IndexSnapshot? _snapshot;
    private long _seenVersion = -1;
    private long _refreshedAt;
    private TimeSpan _lastCost;
    private long _rowsCostTicks;

    /// <summary>How long the last look at the catalog took.</summary>
    public TimeSpan LastRefreshCost => _lastCost;

    /// <summary>The read going on behind the searches, or the last one. For tests, which must not guess when it ends.</summary>
    internal Task Catching { get; private set; } = Task.CompletedTask;

    /// <summary>Whether the catalog was written to since these rows were read: there may be more by now.</summary>
    public bool IsBehind(IndexSnapshot used) =>
        !ReferenceEquals(used, Volatile.Read(ref _snapshot)) || database.WriteVersion != Volatile.Read(ref _seenVersion);

    /// <summary>The index as it is now, brought up to date first when the catalog has changed.</summary>
    /// <param name="upToDate">Wait for that however long it takes, and do not make do with rows a little old.</param>
    public async ValueTask<IndexSnapshot> GetAsync(CancellationToken cancellationToken, bool upToDate = false)
    {
        if (Volatile.Read(ref _snapshot) is { } current)
        {
            if (database.WriteVersion == Volatile.Read(ref _seenVersion))
            {
                return current;
            }

            if (!upToDate && IsSlow(out var wait))
            {
                // Answer with what there is. The read goes on behind, one at a time.
                if (time.GetElapsedTime(Volatile.Read(ref _refreshedAt)) >= wait && _refreshing.Wait(0, CancellationToken.None))
                {
                    Catching = Task.Run(CatchUp, CancellationToken.None);
                }

                return current;
            }
        }

        // The first load, or a look quick enough that a search can wait for the exact answer.
        await _refreshing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_snapshot is { } raced && database.WriteVersion == _seenVersion)
            {
                return raced;
            }

            // SQLite calls block, and the first load reads every vector: not on a request thread.
            return await Task.Run(Refresh, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _refreshing.Release();
        }
    }

    private bool IsSlow(out TimeSpan wait)
    {
        var cost = TimeSpan.FromTicks(Volatile.Read(ref _rowsCostTicks));
        wait = cost * 10 < s_longestStale ? cost * 10 : s_longestStale;
        return cost >= s_alwaysRefreshBelow;
    }

    // Holds _refreshing, taken by the search that started it.
    private void CatchUp()
    {
        try
        {
            Refresh();
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        // Nobody awaits this: whatever went wrong is logged here or lost. Searches go on with the rows they have.
        catch (Exception ex)
        {
            // Not again at once: the next try waits its turn like any other.
            Volatile.Write(ref _refreshedAt, time.GetTimestamp());
            LogNotRefreshed(ex);
        }
        finally
        {
            _refreshing.Release();
        }
    }

    private IndexSnapshot Refresh()
    {
        stopping.ThrowIfCancellationRequested();
        var started = time.GetTimestamp();

        // Read before the rows: a write that lands meanwhile leaves the version behind, so the next search looks again.
        var version = database.WriteVersion;
        var (snapshot, loaded, all, unreadable) = database.Read(Build);

        if (unreadable != _reportedUnreadable)
        {
            _reportedUnreadable = unreadable;
            if (unreadable > 0)
            {
                LogUnreadable(unreadable);
            }
        }

        _lastCost = time.GetElapsedTime(started);

        // Reading every vector says nothing about what the next look at the rows will cost,
        // so a full load holds nothing back: the look after it is always taken, and measured.
        // Nor does a look that found no model: at start-up it can be slow for reasons of its own,
        // and the first photos would be missing from the searches after it.
        Volatile.Write(ref _rowsCostTicks, all || ReferenceEquals(snapshot, IndexSnapshot.Empty) ? 0 : _lastCost.Ticks);
        Volatile.Write(ref _refreshedAt, time.GetTimestamp());
        Volatile.Write(ref _seenVersion, version);
        Volatile.Write(ref _snapshot, snapshot);

        if (all)
        {
            LogLoaded(loaded, snapshot.Rows.Count, snapshot.Model, _lastCost.TotalMilliseconds);
        }

        return snapshot;
    }

    private (IndexSnapshot Snapshot, int VectorsLoaded, bool ReadAll, int Unreadable) Build(SqliteConnection connection)
    {
        // One snapshot of the catalog for the model, the vectors and the rows.
        using var transaction = connection.BeginTransaction(deferred: true);

        var model = EmbeddingStore.ActiveModel(connection, transaction);
        if (model is null)
        {
            return (IndexSnapshot.Empty, 0, false, 0);
        }

        var loaded = 0;
        var unreadable = 0;
        var all = _model != model || _vectors is null;
        if (all)
        {
            // First use, or another model: its vectors are a different space, so start again.
            // Kept only once every vector is in: a load that fails half way leaves nothing
            // behind, and the next search does the whole of it again.
            var fresh = new VectorBlock(model.Dimensions);
            var freshSlots = new Dictionary<UInt128, int>();
            loaded = EmbeddingStore.Visit(connection, transaction, model.ModelId, model.Dimensions, (hash, halves) =>
            {
                stopping.ThrowIfCancellationRequested();
                TensorPrimitives.ConvertToSingle(halves, fresh.Append(out var slot));
                freshSlots[Key(hash)] = slot;
            });

            _model = model;
            _vectors = fresh;
            _slots = freshSlots;
        }

        var vectors = _vectors!;

        var volumes = new List<Guid>();
        var volumeIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var cameras = new Names();
        var fileTypes = new Names();
        var folders = new List<(int Volume, string Path)>();
        var foldersOf = new List<Names>();             // by volume; each numbers its own paths
        var rows = new List<IndexRow>(_slots.Count);
        var hashBuffer = new byte[16];

        // julianday counts from noon, so half a day is added before the fraction is dropped.
        // NOT INDEXED: nearly every row is wanted, and SQLite otherwise walks the index on
        // ContentHash and fetches each row out of order, which took four times as long over
        // 100,000 photos (design 5.2).
        using (var command = connection.Command(
            $"""
            SELECT AssetId, ContentHash, VolumeId, CAST(julianday(substr(CapturedAt, 1, 10)) + 0.5 AS INTEGER),
                   {AssetStore.CameraName}, MediaType, RelativePath
            FROM Assets NOT INDEXED
            WHERE PipelineState = @searchable AND ContentHash IS NOT NULL AND {PairStore.Shown};
            """, transaction))
        {
            using var reader = command.With("@searchable", (int)PipelineState.Embedded).ExecuteReader();
            var read = 0;
            while (reader.Read())
            {
                if ((++read & 0xFFF) == 0)
                {
                    stopping.ThrowIfCancellationRequested();
                }

                if (reader.GetBytes(1, 0, hashBuffer, 0, hashBuffer.Length) != hashBuffer.Length)
                {
                    unreadable++;
                    continue;
                }

                var key = Key(hashBuffer);
                if (!_slots.TryGetValue(key, out var slot))
                {
                    // Embedded since the vectors were read. A photo called searchable without a
                    // vector for this model (a model change not yet reconciled) is left out.
                    if (EmbeddingStore.Get(connection, hashBuffer, model.ModelId, transaction) is not { } vector)
                    {
                        continue;
                    }

                    if (vector.Length != model.Dimensions)
                    {
                        unreadable++;
                        continue;
                    }

                    vector.CopyTo(vectors.Append(out slot));
                    _slots[key] = slot;
                    loaded++;
                }

                var volumeText = reader.GetString(2);
                if (!volumeIndex.TryGetValue(volumeText, out var volume))
                {
                    // One odd row must not take search away from every other photo.
                    if (!Guid.TryParse(volumeText, out var volumeId))
                    {
                        unreadable++;
                        continue;
                    }

                    volume = volumes.Count;
                    volumeIndex[volumeText] = volume;
                    volumes.Add(volumeId);
                    foldersOf.Add(new Names());
                }

                // A date SQLite reads as something outside the calendar counts as no date.
                var day = IndexRow.NoDay;
                if (!reader.IsDBNull(3) && reader.GetInt64(3) - JulianDayOfDayNumberZero is >= 0 and <= int.MaxValue and var dayNumber)
                {
                    day = (int)dayNumber;
                }

                var path = reader.GetString(6);
                var folder = foldersOf[volume].IndexOf(path.AsSpan(0, Math.Max(0, path.LastIndexOf('\\'))), folders.Count, out var added);
                if (added is not null)
                {
                    folders.Add((volume, added));
                }

                rows.Add(new IndexRow(
                    reader.GetInt64(0), slot, volume, day,
                    reader.IsDBNull(4) ? IndexRow.NoCamera : cameras.IndexOf(reader.GetString(4)),
                    fileTypes.IndexOf(reader.GetString(5)),
                    folder));
            }
        }

        // By slot, so the scan reads memory in order and copies of one picture are neighbors; then by id, so the order is stable.
        var sorted = rows.ToArray();
        Array.Sort(sorted, static (a, b) => a.Slot != b.Slot ? a.Slot.CompareTo(b.Slot) : a.AssetId.CompareTo(b.AssetId));

        var snapshot = new IndexSnapshot(model.Dimensions, vectors.Chunks, sorted, [.. volumes], model.ModelId, $"{model.Name} ({model.Version})",
            new IndexNames(cameras.InOrder(), fileTypes.InOrder(), [.. folders]));

        // Vectors are only ever added: one whose photos have all gone keeps its place. When
        // a quarter of them (and more than a handful) belong to no photo, the block is let
        // go, so the next time the catalog changes everything is read afresh and the memory
        // comes back. This snapshot keeps the block it was built on until then.
        var inUse = 0;
        for (var i = 0; i < sorted.Length; i++)
        {
            if (i == 0 || sorted[i].Slot != sorted[i - 1].Slot)
            {
                inUse++;
            }
        }

        var unused = vectors.Count - inUse;
        if (unused > UnusedVectorsAlwaysKept && unused * 4L > vectors.Count)
        {
            _vectors = null;
            _slots = [];
        }

        return (snapshot, loaded, all, unreadable);
    }

    /// <summary>Gives each different text a number, the first one 0, without keeping a copy of every repeat.</summary>
    private sealed class Names
    {
        private readonly Dictionary<string, int> _known = new(StringComparer.Ordinal);

        public int IndexOf(ReadOnlySpan<char> text) => IndexOf(text, _known.Count, out _);

        /// <param name="next">The number to give a text not seen before.</param>
        /// <param name="added">That text, when it was new.</param>
        public int IndexOf(ReadOnlySpan<char> text, int next, out string? added)
        {
            added = null;
            var known = _known.GetAlternateLookup<ReadOnlySpan<char>>();
            if (known.TryGetValue(text, out var index))
            {
                return index;
            }

            _known[added = text.ToString()] = next;
            return next;
        }

        public string[] InOrder() => [.. _known.OrderBy(pair => pair.Value).Select(pair => pair.Key)];
    }

    /// <summary>Below this many, vectors no photo uses are not worth reading the index again for.</summary>
    internal const int UnusedVectorsAlwaysKept = 1024;

    /// <summary>How many vectors the next refresh would build on; zero when it will read them all again.</summary>
    internal int VectorsHeld => _vectors?.Count ?? 0;

    /// <summary>The Julian day number of 1 January of year 1, which is <see cref="DateOnly.DayNumber"/> zero.</summary>
    private const long JulianDayOfDayNumberZero = 1_721_426;

    private static UInt128 Key(ReadOnlySpan<byte> hash) =>
        new(BitConverter.ToUInt64(hash[..8]), BitConverter.ToUInt64(hash[8..]));

    public void Dispose() => _refreshing.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Search index: {Vectors} vectors read, {Photos} photos searchable with {Model}, in {Milliseconds:F0} ms")]
    private partial void LogLoaded(int vectors, int photos, string model, double milliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Search index: {Photos} searchable photos are left out because their hash, volume or stored vector cannot be read")]
    private partial void LogUnreadable(int photos);

    [LoggerMessage(Level = LogLevel.Error, Message = "Search index: the catalog could not be read again; searches go on with the photos already known")]
    private partial void LogNotRefreshed(Exception exception);
}
