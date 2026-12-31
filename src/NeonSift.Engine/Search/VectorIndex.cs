using System.Numerics.Tensors;
using NeonSift.Contracts;

namespace NeonSift.Engine.Search;

/// <summary>What the scan needs to know about one searchable photo, without asking the catalog.</summary>
/// <param name="AssetId">The photo.</param>
/// <param name="Slot">Where its content's vector is in the <see cref="VectorBlock"/>. Copies of one picture share a slot.</param>
/// <param name="Volume">Index into <see cref="IndexSnapshot.Volumes"/>.</param>
/// <param name="CaptureDay"><see cref="DateOnly.DayNumber"/> of the capture date, or <see cref="NoDay"/>.</param>
/// <param name="Camera">Index into <see cref="IndexNames.Cameras"/>, or <see cref="NoCamera"/>.</param>
/// <param name="FileType">Index into <see cref="IndexNames.FileTypes"/>.</param>
/// <param name="Folder">Index into <see cref="IndexNames.Folders"/>.</param>
internal readonly record struct IndexRow(
    long AssetId, int Slot, int Volume, int CaptureDay, int Camera = IndexRow.NoCamera, int FileType = 0, int Folder = 0)
{
    public const int NoDay = -1;
    public const int NoCamera = -1;
}

/// <summary>What the numbers in the rows stand for. A few thousand names for any number of photos.</summary>
/// <param name="Folders">Each folder that holds a photo itself, with its volume; the path is relative to that, empty for the top level.</param>
internal sealed record IndexNames(string[] Cameras, string[] FileTypes, (int Volume, string Path)[] Folders)
{
    public static IndexNames None { get; } = new([], [], []);
}

/// <summary>A photo and how close it came.</summary>
internal readonly record struct ScoredAsset(long AssetId, float Score);

/// <summary>Which rows a scan may return.</summary>
/// <param name="Volumes">For each of <see cref="IndexSnapshot.Volumes"/>, whether it may be returned; null for all.</param>
/// <param name="FromDay">Earliest capture day, inclusive; <see cref="int.MinValue"/> for none.</param>
/// <param name="ToDay">Latest capture day, inclusive; <see cref="int.MaxValue"/> for none.</param>
/// <param name="ExceptAssetId">A photo to leave out (the one being compared against), or 0.</param>
/// <param name="MinScore">Scores below this are left out.</param>
/// <param name="Cameras">For each of <see cref="IndexNames.Cameras"/>, whether it may be returned; null for all, photos with no camera included.</param>
/// <param name="FileTypes">For each of <see cref="IndexNames.FileTypes"/>, whether it may be returned; null for all.</param>
/// <param name="Folders">For each of <see cref="IndexNames.Folders"/>, whether it may be returned; null for all.</param>
/// <param name="Only">The photos that may be returned, by identifier (those of an album); null for all.</param>
/// <param name="AlsoOfType">Photos that pass <paramref name="FileTypes"/> whatever their own kind: a file behind them is of a kind chosen (a RAW+JPEG pair).</param>
internal readonly record struct ScanFilter(
    bool[]? Volumes, int FromDay, int ToDay, long ExceptAssetId, float MinScore,
    bool[]? Cameras = null, bool[]? FileTypes = null, bool[]? Folders = null, HashSet<long>? Only = null, HashSet<long>? AlsoOfType = null)
{
    public static ScanFilter None => new(null, int.MinValue, int.MaxValue, 0, float.NegativeInfinity);

    public bool HasDayRange => FromDay != int.MinValue || ToDay != int.MaxValue;
}

/// <summary>
/// Vectors one after another, 32-bit floats, in chunks of a few megabytes. Only ever added to:
/// a slot, once handed out, keeps its vector for the life of the block, which is what lets a
/// scan read while new photos arrive. Chunks rather than one array so growing never copies
/// what is there, and so there is no array-size ceiling on the library.
/// </summary>
internal sealed class VectorBlock(int dimensions)
{
    private const int ChunkShift = 12;                     // 4,096 vectors a chunk: 12.6 MB at 768 dimensions
    private const int ChunkMask = (1 << ChunkShift) - 1;

    private float[][] _chunks = [];

    public int Dimensions { get; } = dimensions > 0 ? dimensions : throw new ArgumentOutOfRangeException(nameof(dimensions));

    /// <summary>Vectors stored. Only the thread that adds changes it.</summary>
    public int Count { get; private set; }

    /// <summary>The chunks as they are now. A scan keeps this array; chunks added later go into a new one.</summary>
    public float[][] Chunks => _chunks;

    /// <summary>Makes room for one more vector and returns where to write it. Not thread-safe: one writer.</summary>
    public Span<float> Append(out int slot)
    {
        slot = Count;
        var chunk = slot >> ChunkShift;
        if (chunk == _chunks.Length)
        {
            _chunks = [.. _chunks, new float[(1 << ChunkShift) * Dimensions]];
        }

        Count++;
        return _chunks[chunk].AsSpan((slot & ChunkMask) * Dimensions, Dimensions);
    }

    public static ReadOnlySpan<float> Vector(float[][] chunks, int dimensions, int slot) =>
        chunks[slot >> ChunkShift].AsSpan((slot & ChunkMask) * dimensions, dimensions);
}

/// <summary>
/// The index as one search sees it: fixed, however much is added meanwhile. Rows are sorted
/// by slot, so an unfiltered scan walks the vectors from start to end.
/// </summary>
internal sealed class IndexSnapshot(int dimensions, float[][] chunks, IndexRow[] rows, Guid[] volumes, long modelId, string model, IndexNames? names = null)
{
    // Below this a scan is quicker on one thread than the hand-off to several.
    private const int RowsPerPartition = 8192;

    public static IndexSnapshot Empty { get; } = new(1, [], [], [], 0, string.Empty);

    public int Dimensions => dimensions;

    public IReadOnlyList<IndexRow> Rows => rows;

    public IReadOnlyList<Guid> Volumes => volumes;

    /// <summary>The catalog's id of the model these vectors came from; 0 when there is none.</summary>
    public long ModelId => modelId;

    /// <summary>That model's name and version, for the response.</summary>
    public string Model => model;

    public IndexNames Names { get; } = names ?? IndexNames.None;

    /// <summary>
    /// A filter in the numbers this snapshot's rows use, or null when no searchable photo can
    /// pass it. It means exactly what <c>AssetStore.ListFiltered</c> makes of the same filter,
    /// but for <see cref="PhotoFilter.Album"/>: which photos an album holds is not in the index,
    /// and whoever scans puts them in <see cref="ScanFilter.Only"/>.
    /// </summary>
    /// <param name="alsoOfType">The photos with a file of a chosen kind behind them, which the index does not hold; null when no kind is chosen.</param>
    public ScanFilter? Translate(PhotoFilter filter, HashSet<long>? alsoOfType = null)
    {
        static bool[]? Marked<T>(T[] known, IReadOnlyList<T> chosen, Func<T, bool>? also = null)
        {
            if (chosen.Count == 0)
            {
                return null;
            }

            var wanted = chosen.ToHashSet();
            return Array.ConvertAll(known, value => wanted.Contains(value) || also?.Invoke(value) == true);
        }

        var onVolumes = Marked(volumes, filter.Volumes);
        var cameras = Marked(Names.Cameras, filter.Cameras);
        var anyRaw = filter.FileTypes.Contains(PhotoFilter.AnyRaw);
        var types = Marked(Names.FileTypes, filter.FileTypes, type => anyRaw && type.StartsWith("raw:", StringComparison.Ordinal));
        if (((bool[]?[])[onVolumes, cameras]).Any(marks => marks is not null && !marks.Contains(true))
            || (types is not null && !types.Contains(true) && alsoOfType is not { Count: > 0 }))
        {
            return null;
        }

        bool[]? folders = null;
        if (filter.Folder is { } folder)
        {
            var volume = Array.IndexOf(volumes, filter.Volumes[0]);        // the one it is on (PhotoFilterRules)
            var below = folder + '\\';
            folders = Array.ConvertAll(Names.Folders, known => known.Volume == volume &&
                (string.Equals(known.Path, folder, StringComparison.Ordinal) || known.Path.StartsWith(below, StringComparison.Ordinal)));
        }

        return ScanFilter.None with
        {
            Volumes = onVolumes,
            Cameras = cameras,
            FileTypes = types,
            AlsoOfType = types is null || alsoOfType is not { Count: > 0 } ? null : alsoOfType,
            Folders = folders,
            FromDay = filter.CapturedFrom?.DayNumber ?? int.MinValue,
            ToDay = filter.CapturedTo?.DayNumber ?? int.MaxValue,
        };
    }

    /// <summary>The stored vector of a photo, or an empty span when it is not in the index.</summary>
    public ReadOnlySpan<float> VectorOf(long assetId)
    {
        foreach (var row in rows)
        {
            if (row.AssetId == assetId)
            {
                return VectorBlock.Vector(chunks, dimensions, row.Slot);
            }
        }

        return [];
    }

    /// <summary>
    /// The <paramref name="topK"/> rows nearest <paramref name="query"/>, best first; equal
    /// scores in asset order, so the answer is the same every time. Exact: every row that
    /// passes the filter is compared.
    /// </summary>
    public ScoredAsset[] Scan(ReadOnlyMemory<float> query, int topK, in ScanFilter filter, int maxThreads = 0)
    {
        if (query.Length != dimensions)
        {
            throw new ArgumentException($"The query has {query.Length} values; the index holds vectors of {dimensions}.", nameof(query));
        }

        if (topK <= 0 || rows.Length == 0)
        {
            return [];
        }

        var threads = maxThreads > 0 ? maxThreads : Environment.ProcessorCount;
        var partitions = Math.Clamp(rows.Length / RowsPerPartition, 1, threads);
        var best = new TopK[partitions];

        if (partitions == 1)
        {
            best[0] = ScanRange(query.Span, 0, rows.Length, topK, filter);
        }
        else
        {
            var perPartition = (rows.Length + partitions - 1) / partitions;
            var copy = filter;
            Parallel.For(0, partitions, new ParallelOptions { MaxDegreeOfParallelism = partitions }, i =>
            {
                var start = i * perPartition;
                best[i] = ScanRange(query.Span, start, Math.Min(rows.Length, start + perPartition), topK, copy);
            });
        }

        var merged = best[0];
        for (var i = 1; i < best.Length; i++)
        {
            merged.Add(best[i]);
        }

        return merged.Sorted();
    }

    private TopK ScanRange(ReadOnlySpan<float> query, int start, int end, int topK, in ScanFilter filter)
    {
        var best = new TopK(topK);
        var filtered = filter.Volumes is not null || filter.HasDayRange || filter.ExceptAssetId != 0 ||
            filter.Cameras is not null || filter.FileTypes is not null || filter.Folders is not null || filter.Only is not null;

        // Copies of one picture sit next to each other and share a slot: one dot product serves them all.
        var lastSlot = -1;
        var score = 0f;

        for (var i = start; i < end; i++)
        {
            ref readonly var row = ref rows[i];
            if (filtered &&
                ((filter.Volumes is { } on && !on[row.Volume]) ||
                 row.AssetId == filter.ExceptAssetId ||
                 (filter.Cameras is { } cameras && (row.Camera == IndexRow.NoCamera || !cameras[row.Camera])) ||
                 (filter.FileTypes is { } types && !types[row.FileType] && filter.AlsoOfType?.Contains(row.AssetId) != true) ||
                 (filter.Folders is { } folders && !folders[row.Folder]) ||
                 (filter.Only is { } only && !only.Contains(row.AssetId)) ||
                 (filter.HasDayRange && (row.CaptureDay == IndexRow.NoDay || row.CaptureDay < filter.FromDay || row.CaptureDay > filter.ToDay))))
            {
                continue;
            }

            if (row.Slot != lastSlot)
            {
                score = TensorPrimitives.Dot(query, VectorBlock.Vector(chunks, dimensions, row.Slot));
                lastSlot = row.Slot;
            }

            if (score >= filter.MinScore)
            {
                best.Offer(new ScoredAsset(row.AssetId, score));
            }
        }

        return best;
    }

    /// <summary>The best few seen so far, as a heap with the worst on top so it is the one replaced.</summary>
    private struct TopK(int capacity)
    {
        private readonly ScoredAsset[] _heap = new ScoredAsset[capacity];
        private int _count;

        // Higher score is better; of two equal scores the lower asset id is.
        private static bool Worse(in ScoredAsset a, in ScoredAsset b) =>
            a.Score < b.Score || (a.Score == b.Score && a.AssetId > b.AssetId);

        public void Offer(ScoredAsset item)
        {
            if (_count < _heap.Length)
            {
                var i = _count++;
                _heap[i] = item;
                while (i > 0)
                {
                    var parent = (i - 1) / 2;
                    if (!Worse(_heap[i], _heap[parent]))
                    {
                        break;
                    }

                    (_heap[i], _heap[parent]) = (_heap[parent], _heap[i]);
                    i = parent;
                }
            }
            else if (Worse(_heap[0], item))
            {
                _heap[0] = item;
                var i = 0;
                while (true)
                {
                    var (left, right, worst) = (2 * i + 1, 2 * i + 2, i);
                    if (left < _count && Worse(_heap[left], _heap[worst]))
                    {
                        worst = left;
                    }

                    if (right < _count && Worse(_heap[right], _heap[worst]))
                    {
                        worst = right;
                    }

                    if (worst == i)
                    {
                        break;
                    }

                    (_heap[i], _heap[worst]) = (_heap[worst], _heap[i]);
                    i = worst;
                }
            }
        }

        public void Add(in TopK other)
        {
            for (var i = 0; i < other._count; i++)
            {
                Offer(other._heap[i]);
            }
        }

        public readonly ScoredAsset[] Sorted()
        {
            var result = _heap.AsSpan(0, _count).ToArray();
            Array.Sort(result, static (a, b) => Worse(a, b) ? 1 : Worse(b, a) ? -1 : 0);
            return result;
        }
    }
}
