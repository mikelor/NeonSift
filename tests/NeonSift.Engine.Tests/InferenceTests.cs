using System.Numerics.Tensors;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Inference.Backends;
using NeonSift.Engine.Media;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

public sealed class ModelStoreTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-models");

    private string Models => Path.Combine(_data.Path, "models");

    public void Dispose() => _data.Dispose();

    private ModelStore Open(string? modelsDirectory = null)
    {
        var settings = new Dictionary<string, string?>();
        if (modelsDirectory is not null)
        {
            settings[ModelStore.ModelsDirectoryKey] = modelsDirectory;
        }

        return new ModelStore(
            new CatalogOptions(_data.Path), new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), NullLogger<ModelStore>.Instance);
    }

    [Fact]
    public void Without_a_model_the_built_in_manifest_says_what_is_expected_and_what_is_missing()
    {
        var store = Open();

        Assert.True(store.HasManifest);
        Assert.Equal(Models, store.Directory);
        Assert.Equal(("siglip2-base-patch16-224", 768, 224, 64), (store.Manifest!.Id, store.Manifest.Dimensions, store.Manifest.Image.Size, store.Manifest.Text.Length));
        Assert.Equal("Apache-2.0", store.Manifest.Licence);
        Assert.Contains("is not installed", store.ImageProblem("cpu"), StringComparison.Ordinal);
        Assert.Contains("image_encoder.onnx", store.ImageProblem("cpu"), StringComparison.Ordinal);
        Assert.Contains("text_encoder.onnx", store.TextProblem("cpu"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_folder_with_its_own_manifest_and_every_file_is_ready()
    {
        FakeModel.Write(Models);

        var store = Open();

        Assert.Null(store.ImageProblem("anything"));
        Assert.Null(store.TextProblem("anything"));
        Assert.Equal((FakeModel.Id, "1", FakeBackend.DefaultDimensions), (store.Manifest!.Id, store.Manifest.Version, store.Manifest.Dimensions));
        Assert.Equal(Path.Combine(Models, "image.bin"), store.PathOf(store.Manifest.FilesFor("anything")!.ImageEncoder[0]));
    }

    [Fact]
    public void The_models_folder_can_be_set_and_environment_variables_in_it_are_expanded()
    {
        var elsewhere = Path.Combine(_data.Path, "elsewhere");
        FakeModel.Write(elsewhere);
        Environment.SetEnvironmentVariable("NEONSIFT_TEST_MODELS_ROOT", _data.Path);

        Assert.Null(Open(elsewhere).ImageProblem("anything"));
        Assert.Equal(elsewhere, Open(@"%NEONSIFT_TEST_MODELS_ROOT%\elsewhere").Directory);
    }

    [Fact]
    public void A_missing_file_is_named_and_only_holds_up_what_needs_it()
    {
        FakeModel.Write(Models);
        File.Delete(Path.Combine(Models, "text.bin"));

        var store = Open();

        Assert.Null(store.ImageProblem("anything"));
        Assert.Contains("text.bin is missing", store.TextProblem("anything"), StringComparison.Ordinal);

        File.WriteAllBytes(Path.Combine(Models, "text.bin"), new byte[5]);
        File.Delete(Path.Combine(Models, "tokenizer.bin"));
        Assert.Contains("tokenizer.bin is missing", Open().TextProblem("anything"), StringComparison.Ordinal);
    }

    [Fact]
    public void Another_backends_missing_files_do_not_hold_up_the_one_in_use()
    {
        FakeModel.Write(Models);
        File.WriteAllText(Path.Combine(Models, ModelStore.ManifestFileName), FakeModel.Manifest().Replace(
            "\"backends\": {",
            "\"backends\": { \"npu\": { \"imageEncoder\": [ { \"path\": \"q/image.bin\", \"bytes\": 9 } ], \"textEncoder\": [ { \"path\": \"q/text.bin\", \"bytes\": 9 } ] },",
            StringComparison.Ordinal));

        var store = Open();

        Assert.Null(store.ImageProblem("cpu"));
        Assert.Null(store.TextProblem("cpu"));
        Assert.Contains("q/image.bin is missing", store.ImageProblem("npu"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_of_the_wrong_size_is_a_download_that_did_not_finish()
    {
        FakeModel.Write(Models);
        File.WriteAllBytes(Path.Combine(Models, "image.bin"), new byte[2]);

        var store = Open();

        Assert.Contains("incomplete", store.ImageProblem("anything"), StringComparison.Ordinal);
        Assert.Contains("image.bin is 2 bytes, expected 3", store.ImageProblem("anything"), StringComparison.Ordinal);
        Assert.Null(store.TextProblem("anything"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{}")]
    [InlineData("null")]
    public void A_manifest_that_cannot_be_used_is_a_problem_not_a_crash(string manifest)
    {
        Directory.CreateDirectory(Models);
        File.WriteAllText(Path.Combine(Models, ModelStore.ManifestFileName), manifest);

        var store = Open();

        Assert.False(store.HasManifest);
        Assert.Null(store.Manifest);
        Assert.Contains("manifest", store.Problem, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(store.Problem, store.ImageProblem("cpu"));
        Assert.Equal(store.Problem, store.TextProblem("cpu"));
    }

    [Theory]
    [InlineData(@"..\\outside.bin")]
    [InlineData("sub/../../outside.bin")]
    [InlineData(@"C:\\Windows\\win.ini")]
    [InlineData("")]
    public void A_manifest_cannot_name_a_file_outside_the_models_folder(string path)
    {
        var json = FakeModel.Manifest().Replace("image.bin", path, StringComparison.Ordinal);

        Assert.Throws<InvalidDataException>(() => ModelManifest.Parse(System.Text.Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void A_backend_gets_its_own_files_when_the_manifest_lists_them_and_the_shared_ones_otherwise()
    {
        var json = FakeModel.Manifest().Replace(
            "\"backends\": {",
            "\"backends\": { \"npu\": { \"imageEncoder\": [ { \"path\": \"q/image.bin\", \"bytes\": 9 } ], \"textEncoder\": [ { \"path\": \"q/text.bin\", \"bytes\": 9 } ] },",
            StringComparison.Ordinal);

        var manifest = ModelManifest.Parse(System.Text.Encoding.UTF8.GetBytes(json));

        Assert.Equal("q/image.bin", manifest.FilesFor("npu")!.ImageEncoder[0].Path);
        Assert.Equal("image.bin", manifest.FilesFor("cpu")!.ImageEncoder[0].Path);
    }
}

public sealed class EmbedderTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-embedder");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _data.Dispose();

    private Embedder Create(string? backendSetting, params IEmbeddingBackend[] backends)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [Embedder.BackendKey] = backendSetting }).Build();
        var store = new ModelStore(new CatalogOptions(_data.Path), configuration, NullLogger<ModelStore>.Instance);
        return new Embedder(store, backends, configuration, NullLogger<Embedder>.Instance);
    }

    private void InstallModel() => FakeModel.Write(Path.Combine(_data.Path, "models"));

    [Fact]
    public async Task Without_a_model_there_is_no_backend_and_the_reason_is_the_models()
    {
        await using var embedder = Create(null, new FakeBackend());

        Assert.False(embedder.IsReady);
        Assert.Equal("none", embedder.BackendId);
        Assert.Contains("is not installed", embedder.Problem, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InferenceException>(async () => await embedder.EmbedTextAsync("anything", Token));
    }

    [Fact]
    public async Task Auto_takes_the_first_backend_that_can_run_here()
    {
        InstallModel();
        var npu = new NamedBackend("npu") { Availability = BackendAvailability.Unavailable("no NPU in this machine") };
        var fake = new FakeBackend();

        await using var embedder = Create("auto", npu, fake);

        Assert.True(embedder.IsReady, embedder.Problem);
        Assert.Equal("fake", embedder.BackendId);
        Assert.Equal(0, fake.Loads);                       // nothing is loaded until it is needed
        Assert.Equal("npu: no NPU in this machine", embedder.BackendNote);      // and it says what it passed over
    }

    [Fact]
    public async Task Auto_falls_back_when_the_first_backend_will_not_load_the_model_and_says_so()
    {
        InstallModel();
        var npu = new NamedBackend("npu") { LoadFailure = new InferenceException("The NPU could not load image.bin: graph not supported") };
        var fake = new FakeBackend();
        await using var embedder = Create("auto", npu, fake);

        Assert.Equal(("npu", null), (embedder.BackendId, embedder.BackendNote));    // it looked usable

        var vector = new float[FakeBackend.DefaultDimensions];
        await embedder.EmbedImageAsync(new PixelBuffer(4, 4, new byte[48]), vector, Token);
        await embedder.EmbedImageAsync(new PixelBuffer(4, 4, new byte[48]), vector, Token);

        Assert.Equal("fake", embedder.BackendId);
        Assert.Equal("npu: The NPU could not load image.bin: graph not supported", embedder.BackendNote);
        Assert.Equal((1, 1), (npu.Loads, fake.Loads));     // tried once, not again for every photo
        Assert.True(embedder.IsReady, embedder.Problem);
    }

    [Fact]
    public async Task A_backend_asked_for_by_name_that_will_not_load_is_the_problem_not_a_reason_to_use_another()
    {
        InstallModel();
        var npu = new NamedBackend("npu") { LoadFailure = new InferenceException("graph not supported") };
        var fake = new FakeBackend();
        await using var embedder = Create("npu", npu, fake);

        var failure = await Assert.ThrowsAsync<InferenceException>(
            async () => await embedder.EmbedImageAsync(new PixelBuffer(4, 4, new byte[48]), new float[FakeBackend.DefaultDimensions], Token));

        Assert.Contains("graph not supported", failure.Message, StringComparison.Ordinal);
        Assert.Equal(("npu", 0, null), (embedder.BackendId, fake.Loads, embedder.BackendNote));
    }

    [Fact]
    public async Task When_the_last_backend_will_not_load_either_the_failure_is_its_own()
    {
        InstallModel();
        var npu = new NamedBackend("npu") { LoadFailure = new InferenceException("graph not supported") };
        var other = new NamedBackend("other") { LoadFailure = new InferenceException("out of memory") };
        await using var embedder = Create("auto", npu, other);

        var failure = await Assert.ThrowsAsync<InferenceException>(
            async () => await embedder.EmbedImageAsync(new PixelBuffer(4, 4, new byte[48]), new float[FakeBackend.DefaultDimensions], Token));

        Assert.Contains("out of memory", failure.Message, StringComparison.Ordinal);
        Assert.Equal("other", embedder.BackendId);
        Assert.Contains("npu: graph not supported", embedder.BackendNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pictures_are_embedded_without_the_text_half_of_the_model_and_text_says_what_is_missing()
    {
        InstallModel();
        File.Delete(Path.Combine(_data.Path, "models", "text.bin"));

        await using var embedder = Create(null, new FakeBackend());

        Assert.True(embedder.IsReady, embedder.Problem);
        Assert.Equal("fake", embedder.BackendId);
        Assert.Contains("text.bin is missing", embedder.TextProblem, StringComparison.Ordinal);

        var vector = new float[FakeBackend.DefaultDimensions];
        await embedder.EmbedImageAsync(new PixelBuffer(4, 4, new byte[48]), vector, Token);
        var failure = await Assert.ThrowsAsync<InferenceException>(async () => await embedder.EmbedTextAsync("anything", Token));
        Assert.Contains("text.bin is missing", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Auto_passes_over_a_backend_whose_files_are_missing_and_names_them_when_nothing_else_can_run()
    {
        var models = Path.Combine(_data.Path, "models");
        InstallModel();
        File.WriteAllText(Path.Combine(models, ModelStore.ManifestFileName), FakeModel.Manifest().Replace(
            "\"backends\": {",
            "\"backends\": { \"npu\": { \"imageEncoder\": [ { \"path\": \"q/image.bin\", \"bytes\": 9 } ], \"textEncoder\": [ { \"path\": \"q/text.bin\", \"bytes\": 9 } ] },",
            StringComparison.Ordinal));

        await using var both = Create("auto", new NamedBackend("npu"), new FakeBackend());
        await using var named = Create("npu", new NamedBackend("npu"), new FakeBackend());
        await using var alone = Create("auto", new NamedBackend("npu"));

        Assert.Equal("fake", both.BackendId);
        Assert.Equal("none", named.BackendId);
        Assert.Contains("q/image.bin is missing", named.Problem, StringComparison.Ordinal);
        Assert.Contains("q/image.bin is missing", alone.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_backend_asked_for_by_name_is_never_swapped_for_another()
    {
        InstallModel();
        var npu = new NamedBackend("npu") { Availability = BackendAvailability.Unavailable("no NPU in this machine") };

        await using var unavailable = Create("npu", npu, new FakeBackend());
        await using var unknown = Create("gpu", npu, new FakeBackend());
        await using var named = Create("FAKE", npu, new FakeBackend());

        Assert.Equal(("none", false), (unavailable.BackendId, unavailable.IsReady));
        Assert.Contains("no NPU in this machine", unavailable.Problem, StringComparison.Ordinal);
        Assert.Equal("none", unknown.BackendId);
        Assert.Contains("'gpu'", unknown.Problem, StringComparison.Ordinal);
        Assert.Contains("npu, fake", unknown.Problem, StringComparison.Ordinal);
        Assert.Equal("fake", named.BackendId);
    }

    [Fact]
    public async Task The_model_is_loaded_once_however_many_callers_arrive_together()
    {
        InstallModel();
        var fake = new FakeBackend();
        await using var embedder = Create(null, fake);
        var picture = TestImages.Quadrants(64, 48);

        var vectors = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            var vector = new float[embedder.Dimensions];
            await embedder.EmbedImageAsync(picture, vector, Token);
            return vector;
        }));

        Assert.Equal((1, 8), (fake.Loads, fake.Images));
        Assert.All(vectors, vector => Assert.Equal(vectors[0], vector));
        Assert.Equal(1f, TensorPrimitives.Norm(vectors[0]), 4);
    }

    [Fact]
    public async Task A_model_that_loads_with_the_wrong_size_is_refused()
    {
        InstallModel();
        await using var embedder = Create(null, new FakeBackend { Dimensions = 5 });

        var ex = await Assert.ThrowsAsync<InferenceException>(
            async () => await embedder.EmbedImageAsync(TestImages.Quadrants(8, 8), new float[embedder.Dimensions], Token));

        Assert.Contains("5 dimensions", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Disabling_keeps_the_first_reason()
    {
        InstallModel();
        await using var embedder = Create(null, new FakeBackend());

        embedder.Disable("the first thing that went wrong");
        embedder.Disable("something later");

        Assert.Equal(("none", "the first thing that went wrong"), (embedder.BackendId, embedder.Problem));
    }

    private sealed class NamedBackend(string id) : IEmbeddingBackend
    {
        public string Id => id;

        public BackendAvailability Availability { get; set; } = BackendAvailability.Available;

        /// <summary>What loading the model fails with. Without one, loading is a mistake in the test.</summary>
        public Exception? LoadFailure { get; set; }

        public int Loads { get; private set; }

        public BackendAvailability Probe() => Availability;

        public ValueTask<IEmbeddingSession> LoadAsync(ModelManifest model, ModelStore store, CancellationToken cancellationToken)
        {
            Loads++;
            throw LoadFailure ?? new InvalidOperationException("not expected to be loaded");
        }
    }
}

public sealed class ImagePreprocessorTests
{
    /// <summary>The picture the reference files were made from: the same formula, in Python.</summary>
    private static PixelBuffer Source(int width, int height)
    {
        var bgr = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < 3; c++)             // c counts red, green, blue
                {
                    bgr[(((y * width) + x) * 3) + (2 - c)] = (byte)(((x * 7) + (y * 13) + (c * 29) + (x * y % 31 * 5)) % 256);
                }
            }
        }

        return new PixelBuffer(width, height, bgr);
    }

    /// <summary>
    /// The files hold what Pillow 12.3 gives for <c>Image.resize((24, 24), Image.BILINEAR)</c>,
    /// which is the resize the model's reference preprocessing uses. Pillow computes in fixed
    /// point, so a difference of one level in 255 is allowed and nothing more.
    /// </summary>
    [Theory]
    [InlineData(97, 61)]        // reduced by different factors each way
    [InlineData(1600, 1067)]    // a cached preview: reduced about seventy times
    [InlineData(10, 7)]         // a tiny picture: enlarged
    public void The_resize_is_the_reference_resize(int width, int height)
    {
        const int Size = 24;
        var expected = File.ReadAllBytes(TestImages.Sample($"resize-{width}x{height}-to-24.rgb"));
        var tensor = new float[ImagePreprocessor.TensorLength(Size)];

        ImagePreprocessor.ToTensor(Source(width, height), Size, tensor);

        var plane = Size * Size;
        var worst = 0;
        long total = 0;
        for (var i = 0; i < plane; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                var actual = (int)MathF.Round(tensor[(c * plane) + i] * 255f);
                var difference = Math.Abs(actual - expected[(i * 3) + c]);
                worst = Math.Max(worst, difference);
                total += difference;
            }
        }

        Assert.True(worst <= 1, $"A value is {worst} levels from the reference.");
        Assert.True(total <= plane * 3 / 20, $"{total} of {plane * 3} values differ from the reference; rounding should touch very few.");
    }

    [Fact]
    public void The_tensor_is_planar_red_green_blue_between_zero_and_one()
    {
        var tensor = new float[ImagePreprocessor.TensorLength(4)];

        ImagePreprocessor.ToTensor(TestImages.Quadrants(40, 40), 4, tensor);

        // Top left is red, top right green, bottom left blue, bottom right white.
        float At(int channel, int x, int y) => tensor[(channel * 16) + (y * 4) + x];
        Assert.Equal((1f, 0f, 0f), (At(0, 0, 0), At(1, 0, 0), At(2, 0, 0)));
        Assert.Equal((0f, 1f, 0f), (At(0, 3, 0), At(1, 3, 0), At(2, 3, 0)));
        Assert.Equal((0f, 0f, 1f), (At(0, 0, 3), At(1, 0, 3), At(2, 0, 3)));
        Assert.Equal((1f, 1f, 1f), (At(0, 3, 3), At(1, 3, 3), At(2, 3, 3)));
    }

    [Fact]
    public void A_picture_that_is_not_square_is_squashed_not_cropped()
    {
        var tensor = new float[ImagePreprocessor.TensorLength(4)];

        ImagePreprocessor.ToTensor(TestImages.Quadrants(400, 100), 4, tensor);

        // The four corners are still the four quadrants: nothing was cut off the long sides.
        float At(int channel, int x, int y) => tensor[(channel * 16) + (y * 4) + x];
        Assert.Equal((1f, 0f, 0f), (At(0, 0, 0), At(1, 0, 0), At(2, 0, 0)));
        Assert.Equal((0f, 1f, 0f), (At(0, 3, 0), At(1, 3, 0), At(2, 3, 0)));
        Assert.Equal((0f, 0f, 1f), (At(0, 0, 3), At(1, 0, 3), At(2, 0, 3)));
        Assert.Equal((1f, 1f, 1f), (At(0, 3, 3), At(1, 3, 3), At(2, 3, 3)));
    }

    [Fact]
    public void A_buffer_of_the_wrong_size_is_refused()
    {
        Assert.Throws<ArgumentException>(() => ImagePreprocessor.ToTensor(TestImages.Quadrants(8, 8), 4, new float[10]));
        Assert.Throws<ArgumentException>(() => ImagePreprocessor.ToTensor(new PixelBuffer(0, 0, []), 4, new float[48]));
    }
}

public sealed class TextTokenizerTests
{
    private static readonly TextInput s_text = new("input_ids", "text_embeds", 64, LowerCase: true, EndToken: 1, PadToken: 0, new ModelFile("x", 1));

    private static TextTokenizer Load() =>
        TextTokenizer.Load(Path.Combine(RealModel.Require(), "siglip2-tokenizer", "tokenizer.model"), s_text);

    /// <summary>
    /// <c>Samples/tokens.jsonl</c> holds the ids the model's own tokenizer (Hugging Face
    /// <c>tokenizers</c>, from the model's <c>tokenizer.json</c>) gives for each text. That file
    /// pads but does not cut; a text over 64 tokens was cut as the model's processor cuts it,
    /// to 63 tokens and the end token.
    /// </summary>
    [Fact]
    public void Ids_match_the_reference_tokenizer()
    {
        var tokenizer = Load();
        var lines = File.ReadAllLines(TestImages.Sample("tokens.jsonl"));
        Assert.True(lines.Length >= 15);

        foreach (var line in lines)
        {
            using var reference = JsonDocument.Parse(line);
            var text = reference.RootElement.GetProperty("text").GetString()!;
            var expected = reference.RootElement.GetProperty("ids").EnumerateArray().Select(id => id.GetInt32()).ToArray();

            Assert.True(expected.AsSpan().SequenceEqual(tokenizer.Encode(text)),
                $"\"{text}\" gave [{string.Join(", ", tokenizer.Encode(text).TakeWhile(id => id != 0))}], reference [{string.Join(", ", expected.TakeWhile(id => id != 0))}]");
        }
    }

    [Fact]
    public void Text_longer_than_the_model_takes_is_cut_and_still_ends_properly()
    {
        var ids = Load().Encode(string.Join(' ', Enumerable.Repeat("sunflower field", 100)));

        Assert.Equal(64, ids.Length);
        Assert.Equal(1, ids[^1]);
        Assert.DoesNotContain(0, ids);
    }

    [Fact]
    public void Case_does_not_change_the_ids()
    {
        var tokenizer = Load();

        Assert.Equal(tokenizer.Encode("golden retriever on a beach"), tokenizer.Encode("Golden Retriever on a BEACH"));
    }
}

/// <summary>
/// The CPU backend's own logic, run through ONNX Runtime on two graphs of a few hundred bytes
/// (<c>Samples/tiny-*.onnx</c>): the picture one answers the mean of each colour plane, the
/// text one its first three token ids. No model download is needed, so these run everywhere.
/// </summary>
public sealed class CpuBackendLogicTests : IDisposable
{
    private const int Pixels = 3 * FakeModel.ImageSize * FakeModel.ImageSize;

    private readonly TempFolder _data = new("neonsift-cpu-tiny");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _data.Dispose();

    private async Task<IEmbeddingSession> LoadAsync(int dimensions = 3, Func<string, string>? manifest = null, byte[]? imageFile = null)
    {
        var models = Path.Combine(_data.Path, "models");
        var samples = Path.Combine(AppContext.BaseDirectory, "Samples");
        FakeModel.Write(models, dimensions: dimensions);
        File.WriteAllBytes(Path.Combine(models, "image.bin"), imageFile ?? File.ReadAllBytes(Path.Combine(samples, "tiny-image.onnx")));
        File.Copy(Path.Combine(samples, "tiny-text.onnx"), Path.Combine(models, "text.bin"), overwrite: true);
        if (manifest is not null)
        {
            File.WriteAllText(Path.Combine(models, ModelStore.ManifestFileName), manifest(FakeModel.Manifest(dimensions: dimensions)));
        }

        var configuration = new ConfigurationBuilder().Build();
        var store = new ModelStore(new CatalogOptions(_data.Path), configuration, NullLogger<ModelStore>.Instance);
        return await new CpuBackend(configuration).LoadAsync(store.Manifest!, store, Token);
    }

    private static float[] Planes(float red, float green, float blue)
    {
        var tensor = new float[Pixels];
        var plane = Pixels / 3;
        tensor.AsSpan(0, plane).Fill(red);
        tensor.AsSpan(plane, plane).Fill(green);
        tensor.AsSpan(2 * plane, plane).Fill(blue);
        return tensor;
    }

    [Fact]
    public async Task What_the_model_answers_is_scaled_to_length_one()
    {
        await using var session = await LoadAsync();
        var picture = new float[3];
        var words = new float[3];

        await session.EmbedImagesAsync(Planes(0.2f, 0.4f, 0.4f), 1, picture, Token);
        await session.EmbedTextAsync(new[] { 3, 4, 0, 9, 9, 9, 9, 9 }, words, Token);

        Assert.Equal((3, 1), (session.Dimensions, session.MaxImageBatch));
        Assert.Equal([1 / 3f, 2 / 3f, 2 / 3f], picture.Select(v => MathF.Round(v, 5)), (a, b) => MathF.Abs(a - b) < 1e-4f);
        Assert.Equal([0.6f, 0.8f, 0f], words.Select(v => MathF.Round(v, 5)), (a, b) => MathF.Abs(a - b) < 1e-4f);
    }

    [Fact]
    public async Task An_answer_of_all_zeros_is_a_failure_not_a_vector()
    {
        await using var session = await LoadAsync();

        var failure = await Assert.ThrowsAsync<InferenceException>(
            async () => await session.EmbedImagesAsync(Planes(0, 0, 0), 1, new float[3], Token));

        Assert.Contains("zero or not a number", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_that_is_not_a_number_is_a_failure_too()
    {
        await using var session = await LoadAsync();

        await Assert.ThrowsAsync<InferenceException>(
            async () => await session.EmbedImagesAsync(Planes(float.NaN, 0.5f, 0.5f), 1, new float[3], Token));
    }

    [Fact]
    public async Task Buffers_of_the_wrong_size_are_refused_before_the_model_is_touched()
    {
        await using var session = await LoadAsync();

        await Assert.ThrowsAsync<ArgumentException>(async () => await session.EmbedImagesAsync(new float[Pixels - 1], 1, new float[3], Token));
        await Assert.ThrowsAsync<ArgumentException>(async () => await session.EmbedImagesAsync(new float[Pixels], 1, new float[4], Token));
        await Assert.ThrowsAsync<ArgumentException>(async () => await session.EmbedImagesAsync(new float[2 * Pixels], 2, new float[6], Token));
        await Assert.ThrowsAsync<ArgumentException>(async () => await session.EmbedImagesAsync(new float[Pixels], 0, new float[3], Token));
        await Assert.ThrowsAsync<ArgumentException>(async () => await session.EmbedTextAsync(new int[7], new float[3], Token));
        await Assert.ThrowsAsync<ArgumentException>(async () => await session.EmbedTextAsync(new int[8], new float[2], Token));
    }

    [Fact]
    public async Task A_model_that_answers_another_size_than_its_manifest_says_is_a_failure()
    {
        await using var session = await LoadAsync(dimensions: 4);

        var failure = await Assert.ThrowsAsync<InferenceException>(
            async () => await session.EmbedImagesAsync(Planes(0.2f, 0.4f, 0.4f), 1, new float[4], Token));

        Assert.Contains("produced 3 values where its manifest says 4", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_that_is_not_a_model_fails_when_first_used_and_names_the_file()
    {
        await using var session = await LoadAsync(imageFile: [1, 2, 3]);

        var failure = await Assert.ThrowsAsync<InferenceException>(
            async () => await session.EmbedImagesAsync(Planes(0.2f, 0.4f, 0.4f), 1, new float[3], Token));

        Assert.Contains("could not load image.bin", failure.Message, StringComparison.Ordinal);

        // The text encoder is a separate file and still works.
        await session.EmbedTextAsync(new[] { 3, 4, 0, 0, 0, 0, 0, 0 }, new float[3], Token);
    }

    [Fact]
    public async Task A_manifest_that_names_an_input_the_model_does_not_have_fails_at_the_run()
    {
        await using var session = await LoadAsync(
            manifest: json => json.Replace("\"input\": \"image\"", "\"input\": \"pixels\"", StringComparison.Ordinal));

        var failure = await Assert.ThrowsAsync<InferenceException>(
            async () => await session.EmbedImagesAsync(Planes(0.2f, 0.4f, 0.4f), 1, new float[3], Token));

        Assert.Contains("could not run the model", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_closed_session_refuses_work_and_can_be_closed_again()
    {
        var session = await LoadAsync();
        await session.EmbedImagesAsync(Planes(0.2f, 0.4f, 0.4f), 1, new float[3], Token);

        await session.DisposeAsync();
        await session.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            async () => await session.EmbedImagesAsync(Planes(0.2f, 0.4f, 0.4f), 1, new float[3], Token));
    }

    [Fact]
    public async Task Closing_waits_for_the_inference_that_is_running()
    {
        var session = await LoadAsync();
        var vectors = new float[16][];

        var work = Task.WhenAll(Enumerable.Range(0, vectors.Length).Select(i => Task.Run(async () =>
        {
            vectors[i] = new float[3];
            try
            {
                await session.EmbedImagesAsync(Planes(0.2f, 0.4f, 0.4f), 1, vectors[i], Token);
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }, Token)));
        await session.DisposeAsync();

        // Every caller either finished with a whole vector or was told the session is closed; none hangs or crashes.
        var finished = await work.WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.All(vectors.Where((_, i) => finished[i]), v => Assert.Equal(1f, TensorPrimitives.Norm(v), 4));
    }
}

/// <summary>The real model on the CPU. These need the model files, so they are skipped where it is not installed (CI).</summary>
public sealed class CpuBackendTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-cpu");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _data.Dispose();

    private Embedder Create()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ModelStore.ModelsDirectoryKey] = RealModel.Require(),
        }).Build();
        var store = new ModelStore(new CatalogOptions(_data.Path), configuration, NullLogger<ModelStore>.Instance);
        Assert.Null(store.ImageProblem("cpu"));
        Assert.Null(store.TextProblem("cpu"));
        return new Embedder(store, [new CpuBackend(configuration)], configuration, NullLogger<Embedder>.Instance);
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
    public async Task Pictures_and_words_meet_in_one_space()
    {
        await using var embedder = Create();
        Assert.Equal(("cpu", 768), (embedder.BackendId, embedder.Dimensions));

        var red = new float[768];
        var blue = new float[768];
        await embedder.EmbedImageAsync(Solid(220, 20, 20), red, Token);
        await embedder.EmbedImageAsync(Solid(20, 20, 220), blue, Token);
        var redWords = await embedder.EmbedTextAsync("a plain red background", Token);
        var blueWords = await embedder.EmbedTextAsync("a plain blue background", Token);

        Assert.Equal(1f, TensorPrimitives.Norm(red), 4);
        Assert.Equal(1f, TensorPrimitives.Norm(redWords), 4);
        Assert.True(TensorPrimitives.Dot(red, redWords) > TensorPrimitives.Dot(red, blueWords), "The red picture should be nearer the red words.");
        Assert.True(TensorPrimitives.Dot(blue, blueWords) > TensorPrimitives.Dot(blue, redWords), "The blue picture should be nearer the blue words.");

        // The same picture again gives the same vector.
        var again = new float[768];
        await embedder.EmbedImageAsync(Solid(220, 20, 20), again, Token);
        Assert.True(TensorPrimitives.Dot(red, again) > 0.9999f);
    }

    /// <summary>
    /// The embedding stage reads the cached 1600-pixel JPEG preview, never the original. To
    /// the model that must be the same picture: here a detailed 12-megapixel image embedded
    /// directly and through its preview.
    /// </summary>
    [Fact]
    public async Task The_cached_preview_embeds_like_the_original()
    {
        await using var embedder = Create();
        const int Width = 4000, Height = 3000;
        var bgr = new byte[Width * Height * 3];
        var random = new Random(3);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                // Sky over ground with a bright disc, stripes and grain: edges and texture at several scales.
                var i = ((y * Width) + x) * 3;
                var grain = random.Next(-10, 11);
                var sky = y < Height * 0.55;
                var disc = (((x - 2900) * (x - 2900)) + ((y - 700) * (y - 700))) < 350 * 350;
                var stripe = !sky && ((x + (y / 2)) / 60) % 2 == 0;
                var (b, g, r) = disc ? (190, 235, 255) : sky ? (230 - (y / 20), 170 - (y / 30), 90) : stripe ? (40, 120, 60) : (30, 80, 110);
                (bgr[i], bgr[i + 1], bgr[i + 2]) = ((byte)Math.Clamp(b + grain, 0, 255), (byte)Math.Clamp(g + grain, 0, 255), (byte)Math.Clamp(r + grain, 0, 255));
            }
        }

        var original = new PixelBuffer(Width, Height, bgr);
        var path = Path.Combine(_data.Path, "preview.jpg");
        File.WriteAllBytes(path, TestImages.Codec.EncodeJpeg(original, ThumbnailSize.Preview.LongEdge()));
        var preview = TestImages.Codec.Decode(path, "jpeg", int.MaxValue).Pixels;
        Assert.Equal(1600, preview.Width);

        var direct = new float[768];
        var viaPreview = new float[768];
        await embedder.EmbedImageAsync(original, direct, Token);
        await embedder.EmbedImageAsync(preview, viaPreview, Token);

        var similarity = TensorPrimitives.Dot<float>(direct, viaPreview);
        TestContext.Current.SendDiagnosticMessage($"original against preview: cosine {similarity:F4}");
        Assert.True(similarity > 0.99f, $"The preview embeds too far from the original: cosine {similarity:F4}.");
    }

    [Fact]
    public async Task A_buffer_of_the_wrong_size_is_refused_before_the_model_runs()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ModelStore.ModelsDirectoryKey] = RealModel.Require(),
        }).Build();
        var store = new ModelStore(new CatalogOptions(_data.Path), configuration, NullLogger<ModelStore>.Instance);
        await using var session = await new CpuBackend(configuration).LoadAsync(store.Manifest!, store, Token);

        Assert.Equal((768, 1), (session.Dimensions, session.MaxImageBatch));
        await Assert.ThrowsAsync<ArgumentException>(async () => await session.EmbedImagesAsync(new float[10], 1, new float[768], Token));
        await Assert.ThrowsAsync<ArgumentException>(async () => await session.EmbedTextAsync(new int[3], new float[768], Token));
    }
}
