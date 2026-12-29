using System.Runtime.Versioning;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Inference.Backends;
using NeonSift.Engine.Inference.Npu;
using NeonSift.Engine.Media;

namespace NeonSift.Benchmarks;

/// <summary>
/// The encoders on the Hexagon NPU, in each of the provider's performance modes: the model
/// alone, and the model with the resize the embedding stage does in front of it. Needs the
/// model (<c>NEONSIFT_MODELS</c>) and a Snapdragon PC. State whether the machine was on
/// mains or on battery with any number taken from here; the modes exist because of that.
/// </summary>
[SupportedOSPlatform("windows10.0")]
public class NpuEmbeddingBenchmarks
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), $"neonsift-npu-bench-{Guid.NewGuid():N}");
    private Embedder _embedder = null!;
    private IEmbeddingSession _session = null!;
    private PixelBuffer _preview = null!;
    private float[] _tensor = [];
    private float[] _vector = [];
    private int[] _tokens = [];

    [Params("burst", "sustained_high_performance", "balanced", "power_saver")]
    public string Mode { get; set; } = QnnHtpBackend.DefaultPerformanceMode;

    [GlobalSetup]
    public void Setup()
    {
        var models = Environment.GetEnvironmentVariable("NEONSIFT_MODELS")
            ?? throw new InvalidOperationException("Set NEONSIFT_MODELS to the folder that holds the model.");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ModelStore.ModelsDirectoryKey] = models,
            [Embedder.BackendKey] = QnnHtpBackend.BackendId,
            [QnnHtpBackend.PerformanceModeKey] = Mode,
        }).Build();

        var catalog = new CatalogOptions(_data);
        var store = new ModelStore(catalog, configuration, NullLogger<ModelStore>.Instance);
        // Running this benchmark is the yes: it is for a machine whose owner has set the NPU up.
        var consent = new NpuConsent(catalog);
        consent.Accept(DateTimeOffset.UtcNow);
        var backend = new QnnHtpBackend(configuration, catalog, new WindowsMlNpuProvider(), consent, NullLogger<QnnHtpBackend>.Instance);
        _embedder = new Embedder(store, [backend], configuration, NullLogger<Embedder>.Instance);
        if (!_embedder.IsReady)
        {
            throw new InvalidOperationException(_embedder.Problem);
        }

        const int Width = 1600, Height = 1200;
        var pixels = new byte[Width * Height * 3];
        var random = new Random(1);
        for (var i = 0; i < pixels.Length; i += 3)
        {
            var (x, y) = (i / 3 % Width, i / 3 / Width);
            var grain = random.Next(-12, 13);
            pixels[i] = (byte)Math.Clamp((x * 255 / Width) + grain, 0, 255);
            pixels[i + 1] = (byte)Math.Clamp((y * 255 / Height) + grain, 0, 255);
            pixels[i + 2] = (byte)Math.Clamp(128 + (64 * Math.Sin(x / 300.0)) + grain, 0, 255);
        }

        _preview = new PixelBuffer(Width, Height, pixels);
        var model = _embedder.Model!;
        _tensor = new float[ImagePreprocessor.TensorLength(model.Image.Size)];
        ImagePreprocessor.ToTensor(_preview, model.Image.Size, _tensor);
        _vector = new float[_embedder.Dimensions];
        _tokens = new int[model.Text.Length];
        _tokens[0] = model.Text.EndToken;

        // A session of its own for the model-alone numbers; compiling happens here, not in a measurement.
        _session = backend.LoadAsync(model, store, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        _session.EmbedImagesAsync(_tensor, 1, _vector, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        _session.EmbedTextAsync(_tokens, _vector, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        _embedder.EmbedImageAsync(_preview, _vector, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        _embedder.EmbedTextAsync("warm up", CancellationToken.None).AsTask().GetAwaiter().GetResult();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _embedder.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Directory.Delete(_data, recursive: true);
    }

    /// <summary>The image encoder alone, on a tensor already prepared.</summary>
    [Benchmark]
    public async Task<float> ImageEncoder()
    {
        await _session.EmbedImagesAsync(_tensor, 1, _vector, CancellationToken.None);
        return _vector[0];
    }

    /// <summary>The text encoder alone, on token ids already prepared.</summary>
    [Benchmark]
    public async Task<float> TextEncoder()
    {
        await _session.EmbedTextAsync(_tokens, _vector, CancellationToken.None);
        return _vector[0];
    }

    /// <summary>Resize and inference: what the embedding stage does after the decode.</summary>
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
