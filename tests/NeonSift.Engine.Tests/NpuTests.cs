using System.Numerics.Tensors;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Inference.Backends;
using NeonSift.Engine.Media;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>Where compiled models are kept. No NPU is needed: "compiling" here writes a small file.</summary>
public sealed class ContextCacheTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-npu-cache");

    public void Dispose() => _data.Dispose();

    private ContextCache Cache() => new(Path.Combine(_data.Path, "npu-cache"), NullLogger.Instance);

    private static ModelManifest Manifest(string version = "1", long imageBytes = 3) => ModelManifest.Parse(
        System.Text.Encoding.UTF8.GetBytes(FakeModel.Manifest(version).Replace("\"bytes\": 3", $"\"bytes\": {imageBytes}", StringComparison.Ordinal)));

    private static string KeyOf(ModelManifest model, string runtime = "ort 1|qnn 2|chip") =>
        ContextCache.Key(model, model.FilesFor("qnn-htp")!, runtime);

    private static string Compile(string writeTo, string content)
    {
        File.WriteAllText(writeTo, content);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(writeTo)!, "context_qnn.bin"), "weights");
        return "compiled:" + content;
    }

    private static bool Refused(Exception exception) => exception is InvalidDataException;

    [Fact]
    public void The_key_changes_with_everything_a_compiled_model_depends_on()
    {
        var key = KeyOf(Manifest());

        Assert.Equal(key, KeyOf(Manifest()));
        Assert.StartsWith("fake-model-", key, StringComparison.Ordinal);
        Assert.NotEqual(key, KeyOf(Manifest(version: "2")));
        Assert.NotEqual(key, KeyOf(Manifest(imageBytes: 4)));
        Assert.NotEqual(key, KeyOf(Manifest(), runtime: "ort 1|qnn 3|chip"));
        Assert.NotEqual(key, KeyOf(Manifest(), runtime: "ort 1|qnn 2|another chip"));
        Assert.DoesNotContain(key, c => Path.GetInvalidFileNameChars().Contains(c));
    }

    [Fact]
    public void The_first_load_compiles_and_keeps_it_and_the_second_loads_what_was_kept()
    {
        var cache = Cache();
        var compiles = 0;

        var first = cache.Load("key", "image", File.ReadAllText, to => { compiles++; return Compile(to, "v1"); }, Refused);
        var second = cache.Load("key", "image", File.ReadAllText, to => { compiles++; return Compile(to, "v2"); }, Refused);

        Assert.Equal(("compiled:v1", "v1", 1), (first, second, compiles));
        var kept = Path.Combine(cache.Root, "key", "image");
        Assert.Equal(["context.onnx", "context_qnn.bin"], Directory.GetFiles(kept).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(["image"], Directory.GetDirectories(Path.Combine(cache.Root, "key")).Select(Path.GetFileName));
    }

    [Fact]
    public void A_kept_model_that_will_not_load_is_compiled_again_not_given_up_on()
    {
        var cache = Cache();
        cache.Load("key", "text", File.ReadAllText, to => Compile(to, "old"), Refused);

        var again = cache.Load("key", "text", _ => throw new InvalidDataException("made by another provider version"), to => Compile(to, "new"), Refused);
        var after = cache.Load("key", "text", File.ReadAllText, to => Compile(to, "never"), Refused);

        Assert.Equal(("compiled:new", "new"), (again, after));
    }

    [Fact]
    public void A_failure_that_is_not_about_the_cache_is_not_hidden_by_compiling_again()
    {
        var cache = Cache();
        cache.Load("key", "text", File.ReadAllText, to => Compile(to, "old"), Refused);

        Assert.Throws<OperationCanceledException>(() =>
            cache.Load<string>("key", "text", _ => throw new OperationCanceledException(), to => Compile(to, "new"), Refused));
        Assert.Equal("old", cache.Load("key", "text", File.ReadAllText, to => Compile(to, "never"), Refused));
    }

    [Fact]
    public void A_write_cut_short_is_never_taken_for_a_cache()
    {
        var cache = Cache();

        // The engine stopped while compiling: a folder with half a binary and no finished name.
        var left = Path.Combine(cache.Root, "key", "image.building-0123");
        Directory.CreateDirectory(left);
        File.WriteAllText(Path.Combine(left, "context_qnn.bin"), "half");

        // And a kept folder that lost its context file.
        var broken = Path.Combine(cache.Root, "key", "text");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "context_qnn.bin"), "orphan");

        var image = cache.Load("key", "image", File.ReadAllText, to => Compile(to, "image"), Refused);
        var text = cache.Load("key", "text", File.ReadAllText, to => Compile(to, "text"), Refused);
        cache.Prune("key");

        Assert.Equal(("compiled:image", "compiled:text"), (image, text));
        Assert.Equal(["image", "text"], Directory.GetDirectories(Path.Combine(cache.Root, "key")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("weights", File.ReadAllText(Path.Combine(broken, "context_qnn.bin")));
    }

    [Fact]
    public void A_compile_that_fails_leaves_nothing_behind()
    {
        var cache = Cache();

        Assert.Throws<InferenceException>(() => cache.Load<string>("key", "image", File.ReadAllText, to =>
        {
            File.WriteAllText(to, "partial");
            throw new InferenceException("the NPU refused the graph");
        }, Refused));

        Assert.Empty(Directory.GetDirectories(Path.Combine(cache.Root, "key")));
    }

    [Fact]
    public void A_provider_that_writes_nothing_still_gives_a_loaded_model()
    {
        var cache = Cache();

        var loaded = cache.Load("key", "image", File.ReadAllText, _ => "loaded without a cache", Refused);

        Assert.Equal("loaded without a cache", loaded);
        Assert.Empty(Directory.GetDirectories(Path.Combine(cache.Root, "key")));
    }

    [Fact]
    public void Pruning_removes_the_compiled_models_of_other_versions_and_keeps_the_current_one()
    {
        var cache = Cache();
        cache.Load("current", "image", File.ReadAllText, to => Compile(to, "a"), Refused);
        cache.Load("last-month", "image", File.ReadAllText, to => Compile(to, "b"), Refused);
        File.WriteAllText(Path.Combine(_data.Path, "catalog.db"), "not the cache's to touch");

        cache.Prune("current");
        new ContextCache(Path.Combine(_data.Path, "never-made"), NullLogger.Instance).Prune("current");

        Assert.Equal(["current"], Directory.GetDirectories(cache.Root).Select(Path.GetFileName));
        Assert.True(File.Exists(Path.Combine(cache.Root, "current", "image", "context.onnx")));
        Assert.True(File.Exists(Path.Combine(_data.Path, "catalog.db")));
    }
}

/// <summary>What the NPU backend says about itself on any machine, with or without an NPU.</summary>
public sealed class QnnHtpBackendLogicTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-npu-logic");

    public void Dispose() => _data.Dispose();

    [Fact]
    public void The_probe_answers_without_a_model_and_says_why_when_the_npu_cannot_be_used()
    {
        var backend = new QnnHtpBackend(new ConfigurationBuilder().Build(), new CatalogOptions(_data.Path), NullLogger<QnnHtpBackend>.Instance);

        var availability = backend.Probe();

        Assert.Equal("qnn-htp", backend.Id);
        Assert.Same(availability, backend.Probe());      // asked once, however often it is read
        Assert.StartsWith(_data.Path, backend.CacheDirectory, StringComparison.OrdinalIgnoreCase);
        if (!availability.IsAvailable)
        {
            Assert.False(string.IsNullOrWhiteSpace(availability.Reason));
        }

        Assert.False(Directory.Exists(backend.CacheDirectory), "Probing must not write anything.");
    }

    [Fact]
    public async Task Loading_where_there_is_no_npu_is_a_failure_with_the_reason_not_a_crash()
    {
        var backend = new QnnHtpBackend(new ConfigurationBuilder().Build(), new CatalogOptions(_data.Path), NullLogger<QnnHtpBackend>.Instance);
        Assert.SkipWhen(backend.Probe().IsAvailable, "This machine has an NPU, so there is no refusal to test.");

        FakeModel.Write(Path.Combine(_data.Path, "models"));
        var store = new ModelStore(new CatalogOptions(_data.Path), new ConfigurationBuilder().Build(), NullLogger<ModelStore>.Instance);

        var failure = await Assert.ThrowsAsync<InferenceException>(
            async () => await backend.LoadAsync(store.Manifest!, store, TestContext.Current.CancellationToken));

        Assert.Contains("cannot run on this machine", failure.Message, StringComparison.Ordinal);
    }
}

/// <summary>The real model on the real NPU. Skipped where either is missing, which includes CI.</summary>
[Collection(ProcessWideMeasurements.Name)]
public sealed class QnnHtpBackendTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-npu");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _data.Dispose();

    private (Embedder Embedder, QnnHtpBackend Backend) Create()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ModelStore.ModelsDirectoryKey] = RealModel.Require(),
            [Embedder.BackendKey] = QnnHtpBackend.BackendId,
        }).Build();
        var catalog = new CatalogOptions(_data.Path);
        var backend = new QnnHtpBackend(configuration, catalog, NullLogger<QnnHtpBackend>.Instance);
        Assert.SkipWhen(backend.Probe() is { IsAvailable: false }, $"No NPU to test on: {backend.Probe().Reason}");

        var store = new ModelStore(catalog, configuration, NullLogger<ModelStore>.Instance);
        return (new Embedder(store, [backend], configuration, NullLogger<Embedder>.Instance), backend);
    }

    private static PixelBuffer Solid(byte red, byte green, byte blue)
    {
        var bgr = new byte[320 * 240 * 3];
        for (var i = 0; i < bgr.Length; i += 3)
        {
            (bgr[i], bgr[i + 1], bgr[i + 2]) = (blue, green, red);
        }

        return new PixelBuffer(320, 240, bgr);
    }

    [Fact]
    public async Task Pictures_and_words_meet_in_one_space_on_the_npu_and_a_second_start_does_not_compile_again()
    {
        var red = new float[768];
        var blue = new float[768];
        string cache;
        TimeSpan compiling;
        var began = System.Diagnostics.Stopwatch.GetTimestamp();
        await using (var first = Create().Embedder)
        {
            Assert.Equal(("qnn-htp", 768), (first.BackendId, first.Dimensions));

            await first.EmbedImageAsync(Solid(220, 20, 20), red, Token);
            compiling = System.Diagnostics.Stopwatch.GetElapsedTime(began);
            await first.EmbedImageAsync(Solid(20, 20, 220), blue, Token);
            var redWords = await first.EmbedTextAsync("a plain red background", Token);
            var blueWords = await first.EmbedTextAsync("a plain blue background", Token);

            Assert.Equal(1f, TensorPrimitives.Norm(red), 4);
            Assert.Equal(1f, TensorPrimitives.Norm(redWords), 4);
            Assert.True(TensorPrimitives.Dot(red, redWords) > TensorPrimitives.Dot(red, blueWords), "The red picture should be nearer the red words.");
            Assert.True(TensorPrimitives.Dot(blue, blueWords) > TensorPrimitives.Dot(blue, redWords), "The blue picture should be nearer the blue words.");
        }

        // What the first start compiled is there, whole, for both encoders.
        cache = Directory.GetDirectories(Path.Combine(_data.Path, "npu-cache")).Single();
        Assert.Equal(["image", "text"], Directory.GetDirectories(cache).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        var written = Directory.GetFiles(cache, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.GetLastWriteTimeUtc);
        Assert.Equal(4, written.Count);

        // A second start loads it: the same vectors, far sooner, and nothing written again.
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var again = new float[768];
        await using (var second = Create().Embedder)
        {
            await second.EmbedImageAsync(Solid(220, 20, 20), again, Token);
        }

        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        Measured.Report($"first start to first embedding: {compiling.TotalMilliseconds:F0} ms; second start: {elapsed.TotalMilliseconds:F0} ms");
        Assert.True(TensorPrimitives.Dot<float>(red, again) > 0.9999f);
        Assert.Equal(written, Directory.GetFiles(cache, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.GetLastWriteTimeUtc));

        // Sooner than the start that compiled, measured in this same run: a fixed limit
        // was missed now and then on a busy machine, with nothing wrong. That nothing was
        // compiled again is what the unchanged files above show.
        Assert.True(elapsed < compiling, $"Loading the compiled image encoder took {elapsed.TotalMilliseconds:F0} ms; the start that compiled it took {compiling.TotalMilliseconds:F0} ms.");
    }

    [Fact]
    public async Task Both_encoders_are_compiled_before_the_first_picture_so_no_search_waits_on_a_compile()
    {
        await using var embedder = Create().Embedder;

        await embedder.EmbedImageAsync(Solid(220, 20, 20), new float[768], Token);

        // No text has been asked for yet, and the text encoder is there all the same: had
        // the NPU refused it, the embedder would have known while it could still say so.
        var cache = Directory.GetDirectories(Path.Combine(_data.Path, "npu-cache")).Single();
        Assert.Equal(["image", "text"], Directory.GetDirectories(cache).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await embedder.EmbedTextAsync("a plain red background", Token);
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        Measured.Report($"first text after loading: {elapsed.TotalMilliseconds:F0} ms");
        Assert.True(elapsed < TimeSpan.FromSeconds(2), $"The first text took {elapsed.TotalMilliseconds:F0} ms; compiling the text encoder takes about five seconds.");
    }

    [Fact]
    public async Task A_performance_mode_the_npu_does_not_know_is_refused_by_name_before_anything_is_compiled()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ModelStore.ModelsDirectoryKey] = RealModel.Require(),
            [QnnHtpBackend.PerformanceModeKey] = "brust",
        }).Build();
        var catalog = new CatalogOptions(_data.Path);
        var backend = new QnnHtpBackend(configuration, catalog, NullLogger<QnnHtpBackend>.Instance);
        Assert.SkipWhen(backend.Probe() is { IsAvailable: false }, $"No NPU to test on: {backend.Probe().Reason}");
        var store = new ModelStore(catalog, configuration, NullLogger<ModelStore>.Instance);

        var failure = await Assert.ThrowsAsync<InferenceException>(async () => await backend.LoadAsync(store.Manifest!, store, Token));

        Assert.Contains("'brust'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("sustained_high_performance", failure.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(backend.CacheDirectory));
    }

    [Fact]
    public async Task A_compiled_model_that_is_damaged_is_made_again()
    {
        var vector = new float[768];
        await using (var first = Create().Embedder)
        {
            await first.EmbedImageAsync(Solid(10, 200, 10), vector, Token);
        }

        string Binary() => Directory.GetFiles(Path.Combine(_data.Path, "npu-cache"), "*.bin", SearchOption.AllDirectories)
            .Single(file => Path.GetFileName(Path.GetDirectoryName(file)) == "image");
        File.WriteAllBytes(Binary(), new byte[1024]);

        var again = new float[768];
        await using (var second = Create().Embedder)
        {
            await second.EmbedImageAsync(Solid(10, 200, 10), again, Token);
        }

        Assert.True(TensorPrimitives.Dot<float>(vector, again) > 0.9999f);
        Assert.True(new FileInfo(Binary()).Length > 1024 * 1024);
    }
}

/// <summary>
/// The promise that lets a library change backend: the NPU's vectors are close enough to the
/// CPU reference that photos embedded on one are found by a query embedded on the other.
/// Synthetic pictures only. Skipped where the model or the NPU is missing.
/// </summary>
public sealed class CrossBackendRecallTests : IDisposable
{
    private const int Pictures = 48;
    private const int TopK = 5;

    private static readonly string[] s_queries =
    [
        "a red sun over dark hills", "a blue sky", "green hills", "an orange sunset", "a purple night sky",
        "yellow stripes", "a pink sky over mountains", "a dark landscape", "a bright white circle", "teal water",
        "a desert at noon", "hills in the mist",
    ];

    private readonly TempFolder _data = new("neonsift-recall");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _data.Dispose();

    private Embedder Create(string backendId)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ModelStore.ModelsDirectoryKey] = RealModel.Require(),
            [Embedder.BackendKey] = backendId,
        }).Build();
        var catalog = new CatalogOptions(Path.Combine(_data.Path, backendId));
        var npu = new QnnHtpBackend(configuration, catalog, NullLogger<QnnHtpBackend>.Instance);
        Assert.SkipWhen(npu.Probe() is { IsAvailable: false }, $"No NPU to compare with: {npu.Probe().Reason}");

        var store = new ModelStore(catalog, configuration, NullLogger<ModelStore>.Instance);
        return new Embedder(store, [npu, new CpuBackend(configuration)], configuration, NullLogger<Embedder>.Instance);
    }

    /// <summary>A sky, a sun or moon, two ranges of hills, sometimes stripes: different enough that neighbours mean something.</summary>
    private static PixelBuffer Scene(int seed)
    {
        const int Width = 320, Height = 240;
        var random = new Random(seed);
        (int R, int G, int B) Colour() => (random.Next(256), random.Next(256), random.Next(256));

        var (skyTop, skyBottom, disc, far, near) = (Colour(), Colour(), Colour(), Colour(), Colour());
        var (discX, discY, discRadius) = (random.Next(40, Width - 40), random.Next(30, 110), random.Next(12, 40));
        var (farHeight, nearHeight, wave) = (random.Next(110, 160), random.Next(160, 210), random.Next(2, 9));
        var stripes = random.Next(4) == 0;

        var bgr = new byte[Width * Height * 3];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var farEdge = farHeight + (18 * Math.Sin((x * wave / 90.0) + seed));
                var nearEdge = nearHeight + (12 * Math.Sin((x * (wave + 3) / 70.0) + (seed * 2)));
                var blend = y / (double)Height;
                var colour =
                    y > nearEdge ? (stripes && (x / 16) % 2 == 0 ? disc : near)
                    : y > farEdge ? far
                    : (((x - discX) * (x - discX)) + ((y - discY) * (y - discY))) < discRadius * discRadius ? disc
                    : ((int)(skyTop.R + ((skyBottom.R - skyTop.R) * blend)), (int)(skyTop.G + ((skyBottom.G - skyTop.G) * blend)), (int)(skyTop.B + ((skyBottom.B - skyTop.B) * blend)));

                var i = ((y * Width) + x) * 3;
                (bgr[i], bgr[i + 1], bgr[i + 2]) = ((byte)colour.Item3, (byte)colour.Item2, (byte)colour.Item1);
            }
        }

        return new PixelBuffer(Width, Height, bgr);
    }

    private static int[] Top(float[] query, float[][] pictures, int except = -1) =>
        [.. Enumerable.Range(0, pictures.Length).Where(i => i != except)
            .OrderByDescending(i => TensorPrimitives.Dot<float>(query, pictures[i])).ThenBy(i => i).Take(TopK)];

    private static double Overlap(int[] reference, int[] other) => reference.Intersect(other).Count() / (double)reference.Length;

    [Fact]
    public async Task The_npu_and_the_cpu_agree_closely_enough_to_share_a_library()
    {
        var cpuPictures = new float[Pictures][];
        var npuPictures = new float[Pictures][];
        var cpuWords = new float[s_queries.Length][];
        var npuWords = new float[s_queries.Length][];

        await using (var cpu = Create("cpu"))
        await using (var npu = Create(QnnHtpBackend.BackendId))
        {
            Assert.Equal(("cpu", "qnn-htp"), (cpu.BackendId, npu.BackendId));
            for (var i = 0; i < Pictures; i++)
            {
                var scene = Scene(i + 1);
                await cpu.EmbedImageAsync(scene, cpuPictures[i] = new float[768], Token);
                await npu.EmbedImageAsync(scene, npuPictures[i] = new float[768], Token);
            }

            for (var q = 0; q < s_queries.Length; q++)
            {
                cpuWords[q] = await cpu.EmbedTextAsync(s_queries[q], Token);
                npuWords[q] = await npu.EmbedTextAsync(s_queries[q], Token);
            }
        }

        // The same thing through both backends: how far apart are the two vectors?
        var pictureCosine = Enumerable.Range(0, Pictures).Select(i => TensorPrimitives.Dot<float>(cpuPictures[i], npuPictures[i])).ToArray();
        var wordCosine = Enumerable.Range(0, s_queries.Length).Select(q => TensorPrimitives.Dot<float>(cpuWords[q], npuWords[q])).ToArray();

        // Every score a search could compute, all four ways of mixing the backends, against all-CPU.
        var worstScoreError = 0f;
        foreach (var (words, pictures) in new[] { (npuWords, npuPictures), (cpuWords, npuPictures), (npuWords, cpuPictures) })
        {
            for (var q = 0; q < s_queries.Length; q++)
            {
                for (var i = 0; i < Pictures; i++)
                {
                    var error = MathF.Abs(TensorPrimitives.Dot<float>(words[q], pictures[i]) - TensorPrimitives.Dot<float>(cpuWords[q], cpuPictures[i]));
                    worstScoreError = MathF.Max(worstScoreError, error);
                }
            }
        }

        // What a person sees: the five best for each query, and the five most like each picture.
        double Recall(float[][] words, float[][] pictures) =>
            Enumerable.Range(0, s_queries.Length).Average(q => Overlap(Top(cpuWords[q], cpuPictures), Top(words[q], pictures)));

        var allNpu = Recall(npuWords, npuPictures);
        var cpuWordsNpuPictures = Recall(cpuWords, npuPictures);
        var npuWordsCpuPictures = Recall(npuWords, cpuPictures);
        var similar = Enumerable.Range(0, Pictures).Average(i => Overlap(Top(cpuPictures[i], cpuPictures, i), Top(npuPictures[i], npuPictures, i)));
        var similarMixed = Enumerable.Range(0, Pictures).Average(i => Overlap(Top(cpuPictures[i], cpuPictures, i), Top(cpuPictures[i], npuPictures, i)));

        Measured.Report(
            $"picture cosine mean {pictureCosine.Average():F5} min {pictureCosine.Min():F5}; text cosine mean {wordCosine.Average():F5} min {wordCosine.Min():F5}; " +
            $"worst score error {worstScoreError:F4}; top-{TopK} recall: all NPU {allNpu:P0}, CPU text x NPU pictures {cpuWordsNpuPictures:P0}, " +
            $"NPU text x CPU pictures {npuWordsCpuPictures:P0}, find-similar {similar:P0}, find-similar mixed {similarMixed:P0}");

        Assert.True(pictureCosine.Min() > 0.995f, $"A picture embeds too differently on the NPU: cosine {pictureCosine.Min():F5}.");
        Assert.True(wordCosine.Min() > 0.995f, $"A query embeds too differently on the NPU: cosine {wordCosine.Min():F5}.");
        Assert.True(worstScoreError < 0.02f, $"A search score differs by {worstScoreError:F4} between backends.");
        Assert.True(allNpu >= 0.9, $"All-NPU top-{TopK} recall against the CPU reference is {allNpu:P0}.");
        Assert.True(cpuWordsNpuPictures >= 0.9, $"CPU query over NPU pictures: top-{TopK} recall {cpuWordsNpuPictures:P0}.");
        Assert.True(npuWordsCpuPictures >= 0.9, $"NPU query over CPU pictures: top-{TopK} recall {npuWordsCpuPictures:P0}.");
        Assert.True(similar >= 0.9, $"Find-similar on the NPU: top-{TopK} recall {similar:P0}.");
        Assert.True(similarMixed >= 0.9, $"Find-similar across backends: top-{TopK} recall {similarMixed:P0}.");
    }
}
