using System.Runtime.Versioning;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Inference.Backends;
using NeonSift.Engine.Media;
using NeonSift.Engine.Media.Wic;

namespace NeonSift.Benchmarks;

/// <summary>
/// What the embedding stage does to one photo, step by step, and what a search does to its
/// text. Needs the model: set <c>NEONSIFT_MODELS</c> to the models folder. The inference
/// numbers use the backend's default of half the cores.
/// </summary>
[MemoryDiagnoser]
[SupportedOSPlatform("windows10.0")]
public class EmbeddingBenchmarks
{
    private readonly WicImageCodec _codec = new();
    private readonly string _data = Path.Combine(Path.GetTempPath(), $"neonsift-bench-{Guid.NewGuid():N}");
    private Embedder _embedder = null!;
    private PixelBuffer _preview = null!;
    private string _previewPath = string.Empty;
    private float[] _tensor = [];
    private float[] _vector = [];

    [GlobalSetup]
    public void Setup()
    {
        var models = Environment.GetEnvironmentVariable("NEONSIFT_MODELS")
            ?? throw new InvalidOperationException("Set NEONSIFT_MODELS to the folder that holds the model.");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ModelStore.ModelsDirectoryKey] = models }).Build();
        var store = new ModelStore(new CatalogOptions(_data), configuration, NullLogger<ModelStore>.Instance);
        _embedder = new Embedder(store, [new CpuBackend(configuration)], configuration, NullLogger<Embedder>.Instance);
        if (!_embedder.IsReady)
        {
            throw new InvalidOperationException(_embedder.Problem);
        }

        // A preview as the thumbnail stage caches it: 1600 x 1200, smooth colour with grain.
        const int Width = 1600, Height = 1200;
        var pixels = new byte[Width * Height * 3];
        var random = new Random(1);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var i = ((y * Width) + x) * 3;
                var grain = random.Next(-12, 13);
                pixels[i] = (byte)Math.Clamp((x * 255 / Width) + grain, 0, 255);
                pixels[i + 1] = (byte)Math.Clamp((y * 255 / Height) + grain, 0, 255);
                pixels[i + 2] = (byte)Math.Clamp(128 + (64 * Math.Sin(x / 300.0)) + grain, 0, 255);
            }
        }

        Directory.CreateDirectory(_data);
        _previewPath = Path.Combine(_data, "preview.jpg");
        File.WriteAllBytes(_previewPath, _codec.EncodeJpeg(new PixelBuffer(Width, Height, pixels), int.MaxValue));
        _preview = _codec.Decode(_previewPath, "jpeg", int.MaxValue).Pixels;
        _tensor = new float[ImagePreprocessor.TensorLength(_embedder.Model!.Image.Size)];
        _vector = new float[_embedder.Dimensions];

        // Load both encoders before anything is timed.
        _embedder.EmbedImageAsync(_preview, _vector, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        _embedder.EmbedTextAsync("warm up", CancellationToken.None).AsTask().GetAwaiter().GetResult();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _embedder.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _codec.Dispose();
        Directory.Delete(_data, recursive: true);
    }

    [Benchmark]
    public int DecodeCachedPreview() => _codec.Decode(_previewPath, "jpeg", int.MaxValue).Pixels.Width;

    [Benchmark]
    public float ResizeToModelInput()
    {
        ImagePreprocessor.ToTensor(_preview, _embedder.Model!.Image.Size, _tensor);
        return _tensor[0];
    }

    /// <summary>Resize and inference: everything after the decode.</summary>
    [Benchmark]
    public async Task<float> EmbedImage()
    {
        await _embedder.EmbedImageAsync(_preview, _vector, CancellationToken.None);
        return _vector[0];
    }

    /// <summary>Tokenize and run the text encoder: the model's share of one search.</summary>
    [Benchmark]
    public async Task<float> EmbedText() => (await _embedder.EmbedTextAsync("a dog running on a sandy beach at sunset", CancellationToken.None))[0];
}
