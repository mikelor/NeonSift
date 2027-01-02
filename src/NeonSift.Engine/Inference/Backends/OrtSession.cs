using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace NeonSift.Engine.Inference.Backends;

/// <summary>
/// A model loaded through ONNX Runtime, whichever provider runs it. The backends differ only
/// in how each encoder's session is made, which they pass in; everything after that (one
/// inference at a time, loading on first use, normalizing, releasing native memory) is here.
/// </summary>
/// <param name="Name">What to call the encoder when it will not load: its file name.</param>
/// <param name="Load">Makes the session. Called once, when the encoder is first needed.</param>
internal sealed record OrtEncoder(string Name, Func<InferenceSession> Load);

internal sealed class OrtSession(ModelManifest model, OrtEncoder image, OrtEncoder text) : IEmbeddingSession
{
    private readonly Lock _gate = new();
    private readonly RunOptions _runOptions = new();

    // One inference at a time. On the CPU each already spreads over several cores, and the
    // NPU runs one graph at a time anyway; two at once would only wait on each other.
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
        if (count < 1 || count > MaxImageBatch || pixels.Length != count * perImage || destination.Length != count * Dimensions)
        {
            throw new ArgumentException("The pixel or destination buffer does not match the image count.");
        }

        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // ORT only reads the input; the cast is what its API asks for.
            Run(Encoder(ref _image, image), _imageInput, MemoryMarshal.AsMemory(pixels), _imageShape, _imageOutput, destination.Span);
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
            Run(Encoder(ref _text, text), _textInput, MemoryMarshal.AsMemory(tokenIds), _textShape, _textOutput, destination.Span);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private void Run<T>(
        InferenceSession session, string[] inputNames, Memory<T> values, long[] shape, string[] outputNames, Span<float> destination)
        where T : unmanaged
    {
        OrtValue? input = null;
        IDisposableReadOnlyCollection<OrtValue>? results = null;
        try
        {
            ReadOnlySpan<float> vector;
            try
            {
                input = OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, values, shape);
                results = session.Run(_runOptions, inputNames, [input], outputNames);
                vector = results[0].GetTensorDataAsSpan<float>();
            }
            catch (Exception ex) when (IsRuntimeFailure(ex))
            {
                throw new InferenceException($"ONNX Runtime could not run the model: {ex.Message}", ex);
            }

            Normalize(vector, destination);
        }
        finally
        {
            results?.Dispose();
            input?.Dispose();
        }
    }

    private static void Normalize(ReadOnlySpan<float> vector, Span<float> destination)
    {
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

    /// <summary>Loads the image encoder now instead of at the first picture, for a backend that must know whether it can.</summary>
    /// <exception cref="InferenceException">It would not load.</exception>
    public void LoadImageEncoder() => Encoder(ref _image, image);

    /// <summary>The same for the text encoder, which is otherwise loaded by the first search.</summary>
    /// <exception cref="InferenceException">It would not load.</exception>
    public void LoadTextEncoder() => Encoder(ref _text, text);

    private InferenceSession Encoder(ref InferenceSession? slot, OrtEncoder encoder)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (slot is null)
            {
                try
                {
                    // The loader makes the first call into the native library, so all of it is inside the try.
                    slot = encoder.Load();
                }
                catch (Exception ex) when (IsRuntimeFailure(ex))
                {
                    throw new InferenceException($"ONNX Runtime could not load {encoder.Name}: {ex.Message}", ex) { IsLoadFailure = true };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The NPU's loader reads and writes files of its own (ContextCache). An encoder that was let go of is
                    // loaded again in the middle of a run, where only an InferenceException is expected.
                    throw new InferenceException($"The files of {encoder.Name} could not be read or written: {ex.Message}", ex) { IsLoadFailure = true };
                }
            }

            return slot;
        }
    }

    /// <summary>
    /// What ONNX Runtime throws when a model will not load or run, and what the loader
    /// throws when the native library itself is missing or built for another machine.
    /// All of them mean "this backend cannot embed", which the engine reports and lives with.
    /// </summary>
    internal static bool IsRuntimeFailure(Exception exception) => exception is
        OnnxRuntimeException or DllNotFoundException or BadImageFormatException or
        EntryPointNotFoundException or TypeInitializationException;

    public async ValueTask<(bool Image, bool Text)> LetGoAsync(bool image, bool text, CancellationToken cancellationToken)
    {
        // With the turn taken no inference is running, and none begins with an encoder that is being closed.
        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                return _disposed ? (false, false) : (image && Close(ref _image), text && Close(ref _text));
            }
        }
        finally
        {
            _oneAtATime.Release();
        }

        static bool Close(ref InferenceSession? slot)
        {
            var session = slot;
            slot = null;
            session?.Dispose();
            return session is not null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            // From here Encoder refuses new work, so only an inference already running is waited for.
            _disposed = true;
        }

        // Its native buffers must not be freed under it.
        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        _image?.Dispose();
        _text?.Dispose();
        _runOptions.Dispose();

        // Released, not disposed: a caller that was already waiting gets through to
        // Encoder and is told the session is gone, where a disposed semaphore would leave it waiting.
        _oneAtATime.Release();
    }
}
