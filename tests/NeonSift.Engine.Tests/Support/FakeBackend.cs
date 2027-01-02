using System.Numerics.Tensors;
using System.Text;
using NeonSift.Engine.Inference;

namespace NeonSift.Engine.Tests.Support;

/// <summary>
/// A backend that needs no model file: the "embedding" is a few averages of the pixels it is
/// given, so the same picture always gives the same vector and different pictures different
/// ones. It counts its calls and can be told to fail.
/// </summary>
internal sealed class FakeBackend : IEmbeddingBackend
{
    public const int DefaultDimensions = 8;

    private int _images;
    private int _loads;
    private int _texts;
    private int _letGo;

    public string Id => "fake";

    public int Dimensions { get; set; } = DefaultDimensions;

    /// <summary>Images embedded so far.</summary>
    public int Images => Volatile.Read(ref _images);

    /// <summary>Times the model was loaded.</summary>
    public int Loads => Volatile.Read(ref _loads);

    public BackendAvailability Availability { get; set; } = BackendAvailability.Available;

    /// <summary>Texts embedded so far.</summary>
    public int Texts => Volatile.Read(ref _texts);

    /// <summary>
    /// What every text embeds to; scaled to length one. The fake has no idea what words mean,
    /// so a test says which direction a query points in. Null gives the first axis.
    /// </summary>
    public float[]? TextAnswer { get; set; }

    /// <summary>Called with the token ids before each text inference; may throw.</summary>
    public Action<ReadOnlyMemory<int>>? BeforeText { get; set; }

    /// <summary>Called with the 1-based image number before each inference; may throw.</summary>
    public Action<int>? BeforeImage { get; set; }

    public void Reset() => Volatile.Write(ref _images, 0);

    /// <summary>While set, finding out whether this backend can run waits here, as it does on the NPU's software. Set it free to go on.</summary>
    public ManualResetEventSlim? ProbeHeld { get; set; }

    /// <summary>What finding out fails with, for a backend that does not answer a fault of its own.</summary>
    public Exception? ProbeFailure { get; set; }

    public bool IsProbeSlow => ProbeHeld is not null;

    /// <summary>Encoders let go of so far.</summary>
    public int LetGo => Volatile.Read(ref _letGo);

    /// <summary>What loading an encoder again, after it was let go of, fails with.</summary>
    public Exception? ReloadFailure { get; set; }

    public BackendAvailability Probe()
    {
        ProbeHeld?.Wait(TimeSpan.FromMinutes(1));
        return ProbeFailure is { } failure ? throw failure : Availability;
    }

    public ValueTask<IEmbeddingSession> LoadAsync(ModelManifest model, ModelStore store, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _loads);
        return ValueTask.FromResult<IEmbeddingSession>(new Session(this, model));
    }

    private sealed class Session(FakeBackend owner, ModelManifest model) : IEmbeddingSession
    {
        private bool _image = true;
        private bool _text = true;

        private void Need(ref bool encoder)
        {
            if (!encoder && owner.ReloadFailure is { } failure)
            {
                throw failure;
            }

            encoder = true;
        }

        public ValueTask<(bool Image, bool Text)> LetGoAsync(bool image, bool text, CancellationToken cancellationToken)
        {
            var gone = (Image: image && _image, Text: text && _text);
            _image &= !image;
            _text &= !text;
            Interlocked.Add(ref owner._letGo, (gone.Image ? 1 : 0) + (gone.Text ? 1 : 0));
            return ValueTask.FromResult(gone);
        }

        public int Dimensions => owner.Dimensions;

        public int MaxImageBatch => 1;

        public ValueTask EmbedImagesAsync(ReadOnlyMemory<float> pixels, int count, Memory<float> destination, CancellationToken cancellationToken)
        {
            Assert.Equal(1, count);
            Assert.Equal(3 * model.Image.Size * model.Image.Size, pixels.Length);
            Need(ref _image);
            var call = Interlocked.Increment(ref owner._images);
            owner.BeforeImage?.Invoke(call);

            // Averages over equal slices of the tensor: the planes first, then finer cuts.
            var source = pixels.Span;
            var vector = destination.Span;
            var slice = source.Length / vector.Length;
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] = TensorPrimitives.Sum(source.Slice(i * slice, slice)) / slice + 0.01f;
            }

            TensorPrimitives.Divide(vector, TensorPrimitives.Norm(vector), vector);
            return ValueTask.CompletedTask;
        }

        public ValueTask EmbedTextAsync(ReadOnlyMemory<int> tokenIds, Memory<float> destination, CancellationToken cancellationToken)
        {
            Need(ref _text);
            Interlocked.Increment(ref owner._texts);
            owner.BeforeText?.Invoke(tokenIds);

            var vector = destination.Span;
            vector.Clear();
            if (owner.TextAnswer is { } answer)
            {
                TensorPrimitives.Divide(answer, TensorPrimitives.Norm(answer), vector);
            }
            else
            {
                vector[0] = 1;
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>Writes a models folder the engine accepts: a manifest and files of the sizes it names.</summary>
internal static class FakeModel
{
    public const string Id = "fake-model";
    public const int ImageSize = 16;

    public static void Write(string directory, string version = "1", int dimensions = FakeBackend.DefaultDimensions)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, ModelStore.ManifestFileName), Manifest(version, dimensions), Encoding.UTF8);
        File.WriteAllBytes(Path.Combine(directory, "image.bin"), new byte[3]);
        File.WriteAllBytes(Path.Combine(directory, "text.bin"), new byte[5]);
        File.WriteAllBytes(Path.Combine(directory, "tokenizer.bin"), new byte[7]);
    }

    /// <summary>Stands in for SentencePiece, which the fake model has no file for: one id per character, padded or cut to length.</summary>
    public static Func<string, int[]> Tokenizer(string path, TextInput text)
    {
        Assert.True(File.Exists(path), "The tokenizer file the manifest names should be there before it is loaded.");
        return words =>
        {
            var ids = new int[text.Length];
            Array.Fill(ids, text.PadToken);
            for (var i = 0; i < Math.Min(words.Length, ids.Length); i++)
            {
                ids[i] = words[i];
            }

            return ids;
        };
    }

    public static string Manifest(string version = "1", int dimensions = FakeBackend.DefaultDimensions) =>
        $$"""
        {
          // comments and trailing commas are allowed
          "id": "{{Id}}",
          "version": "{{version}}",
          "license": "none",
          "source": "tests",
          "dimensions": {{dimensions}},
          "defaultSimilarityThreshold": 0.1,
          "somethingNewer": { "ignored": true },
          "image": { "size": {{ImageSize}}, "input": "image", "output": "image_embeds" },
          "text": {
            "length": 8, "input": "input_ids", "output": "text_embeds", "lowerCase": true, "endToken": 1, "padToken": 0,
            "tokenizer": { "path": "tokenizer.bin", "bytes": 7 }
          },
          "backends": {
            "default": {
              "imageEncoder": [ { "path": "image.bin", "bytes": 3 } ],
              "textEncoder": [ { "path": "text.bin", "bytes": 5 } ],
            }
          }
        }
        """;
}

/// <summary>Finds the real model, which is too large for Git and absent on CI.</summary>
internal static class RealModel
{
    /// <summary>The models folder: <c>NEONSIFT_MODELS</c>, or <c>models</c> beside the solution; null when the model is not there.</summary>
    public static string? Directory { get; } = Find();

    /// <summary>Skips the calling test, saying why, when the model is not installed.</summary>
    public static string Require()
    {
        Assert.SkipWhen(Directory is null,
            "The SigLIP2 model is not installed (set NEONSIFT_MODELS or put it in the repository's models folder), so this test cannot run here.");
        return Directory!;
    }

    private static string? Find()
    {
        static bool Holds(string path) =>
            File.Exists(Path.Combine(path, "siglip2-tokenizer", "tokenizer.model")) &&
            File.Exists(Path.Combine(path, "siglip2-float", "siglip2-onnx-float", "image_encoder_onnx", "image_encoder.onnx"));

        if (Environment.GetEnvironmentVariable("NEONSIFT_MODELS") is { Length: > 0 } configured)
        {
            return Holds(configured) ? configured : null;
        }

        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "NeonSift.slnx")))
            {
                var models = Path.Combine(folder.FullName, "models");
                return Holds(models) ? models : null;
            }
        }

        return null;
    }
}

/// <summary>
/// Measurements a test makes on real hardware (how close two backends are, how long a load
/// took). They go to the test's output, and to the file named by <c>NEONSIFT_TEST_REPORT</c>
/// when that is set, which is how the figures in the design document are collected.
/// </summary>
internal static class Measured
{
    private static readonly Lock s_gate = new();

    public static void Report(string line)
    {
        TestContext.Current.SendDiagnosticMessage(line);
        if (Environment.GetEnvironmentVariable("NEONSIFT_TEST_REPORT") is { Length: > 0 } path)
        {
            lock (s_gate)
            {
                File.AppendAllText(path, line + Environment.NewLine);
            }
        }
    }
}
