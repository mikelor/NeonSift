using System.IO.Hashing;
using BenchmarkDotNet.Attributes;
using NeonSift.Engine.Ingestion;

namespace NeonSift.Benchmarks;

/// <summary>
/// The hash stage reads every new photo once, so its speed bounds how fast a first scan
/// can go. Compares the engine's hasher (1 MB reads, no FileStream buffer) with the
/// shortest way to write the same thing. The file is warm in the OS cache, so this measures
/// hashing and copying, not the disk.
/// </summary>
[MemoryDiagnoser]
public class FileHashBenchmarks
{
    private readonly XxHash128FileHasher _hasher = new();
    private string _path = string.Empty;

    /// <summary>A phone JPEG and a 24-megapixel raw file.</summary>
    [Params(4, 32)]
    public int SizeMb { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _path = Path.Combine(Path.GetTempPath(), $"neonsift-bench-{Guid.NewGuid():N}.bin");
        var bytes = new byte[SizeMb * 1024 * 1024];
        new Random(1).NextBytes(bytes);
        File.WriteAllBytes(_path, bytes);
    }

    [GlobalCleanup]
    public void Cleanup() => File.Delete(_path);

    [Benchmark(Baseline = true)]
    public async Task<byte[]> EngineHasher() => await _hasher.HashAsync(_path, CancellationToken.None);

    [Benchmark]
    public async Task<byte[]> FileStreamAppendAsync()
    {
        await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        var hash = new XxHash128();
        await hash.AppendAsync(stream);
        return hash.GetCurrentHash();
    }
}
