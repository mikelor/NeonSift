using System.Numerics.Tensors;
using BenchmarkDotNet.Attributes;

namespace NeonSift.Benchmarks;

/// <summary>
/// Baseline for the vector scan: one query against <see cref="Count"/> contiguous 512-d vectors.
/// The real index and the FP16 / INT8 variants are added in sprint 7.
/// </summary>
[MemoryDiagnoser]
public class DotProductBenchmarks
{
    private const int Dimensions = 512;

    private float[] _vectors = [];
    private float[] _query = [];

    [Params(10_000, 100_000)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(42);
        _vectors = new float[Count * Dimensions];
        _query = new float[Dimensions];
        for (var i = 0; i < _vectors.Length; i++) _vectors[i] = random.NextSingle() - 0.5f;
        for (var i = 0; i < _query.Length; i++) _query[i] = random.NextSingle() - 0.5f;
    }

    [Benchmark]
    public float ScanFp32SingleThread()
    {
        var best = float.MinValue;
        ReadOnlySpan<float> query = _query;
        for (var i = 0; i < Count; i++)
        {
            var score = TensorPrimitives.Dot(query, _vectors.AsSpan(i * Dimensions, Dimensions));
            if (score > best) best = score;
        }

        return best;
    }
}
