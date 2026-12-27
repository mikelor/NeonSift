using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace NeonSift.Engine.Inference.Backends;

/// <summary>
/// Runs the model on the CPU through ONNX Runtime's built-in provider. It works on every PC,
/// so it is what contributors, CI and machines without an NPU use, and the reference other
/// backends are compared with.
/// </summary>
internal sealed class CpuBackend(IConfiguration configuration) : IEmbeddingBackend
{
    public const string ThreadsKey = "Engine:InferenceThreads";

    public string Id => "cpu";

    public BackendAvailability Probe() => BackendAvailability.Available;

    public ValueTask<IEmbeddingSession> LoadAsync(ModelManifest model, ModelStore store, CancellationToken cancellationToken)
    {
        var files = model.FilesFor(Id) ?? throw new InvalidDataException($"The manifest of {model.Id} lists no files for the {Id} backend.");
        return ValueTask.FromResult<IEmbeddingSession>(new Session(model, store.PathOf(files.ImageEncoder[0]), store.PathOf(files.TextEncoder[0]), Threads()));
    }

    /// <summary>
    /// Threads one inference may use. The default is half the cores, so embedding a library
    /// leaves the machine usable; <c>Engine:InferenceThreads</c> overrides it.
    /// </summary>
    private int Threads() =>
        int.TryParse(configuration[ThreadsKey], out var configured) && configured > 0
            ? Math.Min(configured, Environment.ProcessorCount)
            : Math.Max(1, Environment.ProcessorCount / 2);

    private sealed class Session(ModelManifest model, string imagePath, string textPath, int threads) : IEmbeddingSession
    {
        private readonly Lock _gate = new();
        private readonly RunOptions _runOptions = new();

        // One inference at a time. Each already spreads over `threads` cores; running two at
        // once would only make them fight for the same cores.
        private readonly SemaphoreSlim _oneAtATime = new(1, 1);

        private readonly long[] _imageShape = [1, 3, model.Image.Size, model.Image.Size];
        private readonly long[] _textShape = [1, model.Text.Length];
        private readonly string[] _imageInput = [model.Image.Input];
        private readonly string[] _imageOutput = [model.Image.Output];
        private readonly string[] _textInput = [model.Text.Input];
        private readonly string[] _textOutput = [model.Text.Output];

        // The encoders are large (the text one is over a gigabyte), so each is loaded only
        // when first needed: indexing never loads the text encoder.
        private InferenceSession? _image;
        private InferenceSession? _text;
        private bool _disposed;

        public int Dimensions => model.Dimensions;

        public int MaxImageBatch => 1;      // the export has a fixed batch of one

        public async ValueTask EmbedImagesAsync(
            ReadOnlyMemory<float> pixels, int count, Memory<float> destination, CancellationToken cancellationToken)
        {
            var perImage = 3 * model.Image.Size * model.Image.Size;
            if (count is < 1 || count > MaxImageBatch || pixels.Length != count * perImage || destination.Length != count * Dimensions)
            {
                throw new ArgumentException("The pixel or destination buffer does not match the image count.");
            }

            await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var session = Encoder(ref _image, imagePath);

                // ORT only reads the input; the cast is what its API asks for.
                using var input = OrtValue.CreateTensorValueFromMemory(
                    OrtMemoryInfo.DefaultInstance, MemoryMarshal.AsMemory(pixels), _imageShape);
                Run(session, _imageInput, input, _imageOutput, destination.Span);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }

        public async ValueTask EmbedTextAsync(ReadOnlyMemory<int> tokenIds, Memory<float> destination, CancellationToken cancellationToken)
        {
            if (tokenIds.Length != model.Text.Length || destination.Length != Dimensions)
            {
                throw new ArgumentException("The token or destination buffer has the wrong length.");
            }

            await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var session = Encoder(ref _text, textPath);
                using var input = OrtValue.CreateTensorValueFromMemory(
                    OrtMemoryInfo.DefaultInstance, MemoryMarshal.AsMemory(tokenIds), _textShape);
                Run(session, _textInput, input, _textOutput, destination.Span);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }

        private void Run(InferenceSession session, string[] inputNames, OrtValue input, string[] outputNames, Span<float> destination)
        {
            IDisposableReadOnlyCollection<OrtValue> results;
            try
            {
                results = session.Run(_runOptions, inputNames, [input], outputNames);
            }
            catch (OnnxRuntimeException ex)
            {
                throw new InferenceException($"ONNX Runtime could not run the model: {ex.Message}", ex);
            }

            using var owned = results;
            var vector = results[0].GetTensorDataAsSpan<float>();
            if (vector.Length != destination.Length)
            {
                throw new InferenceException(
                    $"The model produced {vector.Length} values where its manifest says {destination.Length}.");
            }

            // The export normalizes already; doing it here makes it a property of the backend
            // rather than of one export, and costs a few microseconds.
            var norm = TensorPrimitives.Norm(vector);
            if (!(norm > 0) || !float.IsFinite(norm))
            {
                throw new InferenceException("The model produced an embedding that is zero or not a number.");
            }

            TensorPrimitives.Divide(vector, norm, destination);
        }

        private InferenceSession Encoder(ref InferenceSession? slot, string path)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (slot is null)
                {
                    using var options = new Microsoft.ML.OnnxRuntime.SessionOptions
                    {
                        IntraOpNumThreads = threads,
                        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                    };
                    try
                    {
                        slot = new InferenceSession(path, options);
                    }
                    catch (OnnxRuntimeException ex)
                    {
                        throw new InferenceException($"ONNX Runtime could not load {Path.GetFileName(path)}: {ex.Message}", ex);
                    }
                }

                return slot;
            }
        }

        public async ValueTask DisposeAsync()
        {
            // Wait for an inference in flight: its native buffers must not be freed under it.
            await _oneAtATime.WaitAsync().ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _image?.Dispose();
                _text?.Dispose();
                _runOptions.Dispose();
            }

            _oneAtATime.Dispose();
        }
    }
}
