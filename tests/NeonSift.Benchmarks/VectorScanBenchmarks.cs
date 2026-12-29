using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using BenchmarkDotNet.Attributes;
using NeonSift.Contracts;
using NeonSift.Engine.Search;

namespace NeonSift.Benchmarks;

/// <summary>
/// One query against <see cref="Count"/> 768-d vectors, best 60 kept, in the three ways the
/// vectors could be held in memory (design document, section 8.3):
/// <list type="bullet">
/// <item><b>FP32</b>: the engine's own index (<see cref="IndexSnapshot.Scan"/>), 3,072 bytes a photo.</item>
/// <item><b>FP16</b>: as stored in the catalog, 1,536 bytes a photo, widened to FP32 a vector at
/// a time during the scan, because .NET has no vectorized dot product over <see cref="Half"/>.</item>
/// <item><b>INT8</b>: each value scaled to a signed byte, 768 bytes a photo, with an integer
/// dot product (SDOT on Arm, widening multiplies elsewhere).</item>
/// </list>
/// "OneThread" is one core; the others use every core the way the index does.
/// </summary>
[MemoryDiagnoser]
public class VectorScanBenchmarks
{
    private const int Dimensions = 768;
    private const int TopK = 60;
    private const int RowsPerPartition = 8192;

    private IndexSnapshot _index = IndexSnapshot.Empty;
    private Half[] _halves = [];
    private sbyte[] _bytes = [];
    private float[] _query = [];
    private ScanFilter _everyFilter;
    private sbyte[] _queryBytes = [];

    [Params(100_000)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(42);
        var block = new VectorBlock(Dimensions);
        var rows = new IndexRow[Count];
        _halves = new Half[Count * Dimensions];
        _bytes = new sbyte[Count * Dimensions];

        var vector = new float[Dimensions];
        for (var i = 0; i < Count; i++)
        {
            Fill(random, vector);
            vector.CopyTo(block.Append(out var slot));
            TensorPrimitives.ConvertToHalf(vector, _halves.AsSpan(i * Dimensions, Dimensions));
            Quantize(vector, _bytes.AsSpan(i * Dimensions, Dimensions));
            rows[i] = new IndexRow(i + 1, slot, i % 3, 730_000 + (i % 3650), Camera: i % 8, FileType: i % 5, Folder: i % 2000);
        }

        Guid[] volumes = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        _index = new IndexSnapshot(Dimensions, block.Chunks, rows, volumes, 1, "bench", new IndexNames(
            [.. Enumerable.Range(0, 8).Select(i => $"Camera {i}")],
            ["jpeg", "heif", "png", "raw:cr3", "raw:nef"],
            [.. Enumerable.Range(0, 2000).Select(i => (i % 3, $@"Photos\{2000 + i % 20}\{i}"))]));
        _everyFilter = _index.Translate(new PhotoFilter([volumes[0]], "Photos", ["Camera 0", "Camera 3"], ["jpeg", "heif"], DateOnly.MinValue, DateOnly.MaxValue))!.Value;
        _query = new float[Dimensions];
        Fill(random, _query);
        _queryBytes = new sbyte[Dimensions];
        Quantize(_query, _queryBytes);
    }

    private static void Fill(Random random, Span<float> vector)
    {
        for (var d = 0; d < vector.Length; d++)
        {
            vector[d] = random.NextSingle() - 0.5f;
        }

        TensorPrimitives.Divide(vector, TensorPrimitives.Norm(vector), vector);
    }

    // A unit vector of 768 values has components of a few hundredths; eight times the
    // typical size keeps nearly all of them inside a signed byte.
    private static void Quantize(ReadOnlySpan<float> vector, Span<sbyte> bytes)
    {
        const float Scale = 127f * 3.5f;
        for (var d = 0; d < vector.Length; d++)
        {
            bytes[d] = (sbyte)Math.Clamp(MathF.Round(vector[d] * Scale), -127, 127);
        }
    }

    [Benchmark(Baseline = true)]
    public int Fp32() => _index.Scan(_query, TopK, ScanFilter.None).Length;

    [Benchmark]
    public int Fp32OneThread() => _index.Scan(_query, TopK, ScanFilter.None, maxThreads: 1).Length;

    /// <summary>A third of the rows pass the volume filter and a tenth of those the dates: the filter is cheaper than the dot product it saves.</summary>
    [Benchmark]
    public int Fp32Filtered() => _index.Scan(_query, TopK, ScanFilter.None with { Volumes = [false, true, false], FromDay = 730_000, ToDay = 730_364 }).Length;

    /// <summary>Volume, folder, camera, file type and dates together: the most tests a row can be put to.</summary>
    [Benchmark]
    public int Fp32EveryFilter() => _index.Scan(_query, TopK, _everyFilter).Length;

    /// <summary>A file type two rows in five have: the filter saves less than half of the work.</summary>
    [Benchmark]
    public int Fp32Raw() => _index.Scan(_query, TopK, _index.Translate(new PhotoFilter(FileTypes: [PhotoFilter.AnyRaw]))!.Value).Length;

    [Benchmark]
    public int Fp16() => Scan(Environment.ProcessorCount, Fp16Score);

    [Benchmark]
    public int Fp16OneThread() => Scan(1, Fp16Score);

    [Benchmark]
    public int Int8() => Scan(Environment.ProcessorCount, Int8Score);

    [Benchmark]
    public int Int8OneThread() => Scan(1, Int8Score);

    private float Fp16Score(int row, Span<float> scratch)
    {
        TensorPrimitives.ConvertToSingle(_halves.AsSpan(row * Dimensions, Dimensions), scratch);
        return TensorPrimitives.Dot(_query, scratch);
    }

    private float Int8Score(int row, Span<float> scratch) => DotInt8(_queryBytes, _bytes.AsSpan(row * Dimensions, Dimensions));

    private delegate float Score(int row, Span<float> scratch);

    /// <summary>The same shape as the index's scan: partitions, a top-K per partition, merged.</summary>
    private int Scan(int threads, Score score)
    {
        var partitions = Math.Clamp(Count / RowsPerPartition, 1, threads);
        var perPartition = (Count + partitions - 1) / partitions;
        var best = new PriorityQueue<int, float>[partitions];

        void ScanPartition(int p)
        {
            Span<float> scratch = stackalloc float[Dimensions];
            var queue = new PriorityQueue<int, float>(TopK + 1);
            var end = Math.Min(Count, (p + 1) * perPartition);
            for (var row = p * perPartition; row < end; row++)
            {
                var value = score(row, scratch);
                if (queue.Count < TopK)
                {
                    queue.Enqueue(row, value);
                }
                else if (queue.TryPeek(out _, out var worst) && value > worst)
                {
                    queue.EnqueueDequeue(row, value);
                }
            }

            best[p] = queue;
        }

        if (partitions == 1)
        {
            ScanPartition(0);
        }
        else
        {
            Parallel.For(0, partitions, new ParallelOptions { MaxDegreeOfParallelism = partitions }, ScanPartition);
        }

        var merged = best[0];
        for (var p = 1; p < partitions; p++)
        {
            while (best[p].TryDequeue(out var row, out var value))
            {
                if (merged.Count < TopK)
                {
                    merged.Enqueue(row, value);
                }
                else if (merged.TryPeek(out _, out var worst) && value > worst)
                {
                    merged.EnqueueDequeue(row, value);
                }
            }
        }

        return merged.Count;
    }

    private static int DotInt8(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b)
    {
        ref var left = ref MemoryMarshal.GetReference(a);
        ref var right = ref MemoryMarshal.GetReference(b);
        var sum = Vector128<int>.Zero;
        var i = 0;

        if (Dp.IsSupported)
        {
            // SDOT: sixteen byte products summed into four ints in one instruction.
            for (; i <= a.Length - 16; i += 16)
            {
                sum = Dp.DotProduct(sum, Vector128.LoadUnsafe(ref left, (nuint)i), Vector128.LoadUnsafe(ref right, (nuint)i));
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= a.Length - 16; i += 16)
            {
                var x = Vector128.LoadUnsafe(ref left, (nuint)i);
                var y = Vector128.LoadUnsafe(ref right, (nuint)i);
                var low = Vector128.WidenLower(x) * Vector128.WidenLower(y);
                var high = Vector128.WidenUpper(x) * Vector128.WidenUpper(y);
                sum += Vector128.WidenLower(low) + Vector128.WidenUpper(low) + Vector128.WidenLower(high) + Vector128.WidenUpper(high);
            }
        }

        var total = Vector128.Sum(sum);
        for (; i < a.Length; i++)
        {
            total += a[i] * b[i];
        }

        return total;
    }
}
