using System.Buffers;
using NeonSift.Engine.Media;

namespace NeonSift.Engine.Inference;

/// <summary>A backend could not load or run the model. Backends raise this in place of their runtime's own exceptions.</summary>
internal sealed class InferenceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The engine's one way to turn a picture or a piece of text into a vector: picks the
/// backend, loads the model when it is first needed, and does the preprocessing and
/// tokenizing that every backend shares.
/// </summary>
internal sealed partial class Embedder : IAsyncDisposable
{
    public const string BackendKey = "Engine:Backend";
    public const string NoBackend = "none";

    private readonly ModelStore _store;
    private readonly IEmbeddingBackend? _backend;
    private readonly ILogger<Embedder> _logger;
    private readonly SemaphoreSlim _loading = new(1, 1);

    private IEmbeddingSession? _session;
    private TextTokenizer? _tokenizer;
    private string? _problem;
    private bool _disposed;

    public Embedder(ModelStore store, IEnumerable<IEmbeddingBackend> backends, IConfiguration configuration, ILogger<Embedder> logger)
    {
        _store = store;
        _logger = logger;
        (_backend, _problem) = Choose(store, [.. backends], configuration[BackendKey]);

        if (_backend is not null)
        {
            LogBackend(_backend.Id, store.Manifest!.Id);
        }
        else if (store.IsReady)
        {
            LogNoBackend(_problem!);
        }
    }

    /// <summary>The model in use, or the one that is expected but not usable; null when no manifest could be read.</summary>
    public ModelManifest? Model => _store.Manifest;

    /// <summary>The backend in use, or <see cref="NoBackend"/>.</summary>
    public string BackendId => IsReady ? _backend!.Id : NoBackend;

    /// <summary>Why nothing can be embedded, in words for a person; null when it can.</summary>
    public string? Problem => Volatile.Read(ref _problem);

    public bool IsReady => _backend is not null && Problem is null;

    /// <summary>Length of one embedding.</summary>
    public int Dimensions => _store.Manifest?.Dimensions ?? 0;

    /// <summary>
    /// Stops embedding for the life of this process, with the reason shown to the user. For
    /// a model that will not load or run at all: better said once than recorded against
    /// every photo.
    /// </summary>
    public void Disable(string reason)
    {
        if (Interlocked.CompareExchange(ref _problem, reason, null) is null)
        {
            LogDisabled(reason);
        }
    }

    /// <summary>Embeds a decoded picture into <paramref name="destination"/> (<see cref="Dimensions"/> floats).</summary>
    public async ValueTask EmbedImageAsync(PixelBuffer image, Memory<float> destination, CancellationToken cancellationToken)
    {
        var session = await SessionAsync(cancellationToken).ConfigureAwait(false);
        var size = _store.Manifest!.Image.Size;
        var length = ImagePreprocessor.TensorLength(size);

        var pixels = ArrayPool<float>.Shared.Rent(length);
        try
        {
            ImagePreprocessor.ToTensor(image, size, pixels.AsSpan(0, length));
            await session.EmbedImagesAsync(pixels.AsMemory(0, length), 1, destination, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(pixels);
        }
    }

    /// <summary>Embeds search text.</summary>
    public async ValueTask<float[]> EmbedTextAsync(string text, CancellationToken cancellationToken)
    {
        var session = await SessionAsync(cancellationToken).ConfigureAwait(false);
        var tokenizer = await TokenizerAsync(cancellationToken).ConfigureAwait(false);
        var vector = new float[session.Dimensions];
        await session.EmbedTextAsync(tokenizer.Encode(text), vector, cancellationToken).ConfigureAwait(false);
        return vector;
    }

    private async ValueTask<IEmbeddingSession> SessionAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _session) is { } loaded)
        {
            return loaded;
        }

        await _loading.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!IsReady)
            {
                throw new InferenceException(Problem ?? "No inference backend is available.");
            }

            if (_session is null)
            {
                var manifest = _store.Manifest!;
                try
                {
                    var session = await _backend!.LoadAsync(manifest, _store, cancellationToken).ConfigureAwait(false);
                    if (session.Dimensions != manifest.Dimensions)
                    {
                        await session.DisposeAsync().ConfigureAwait(false);
                        throw new InferenceException(
                            $"The {_backend.Id} backend loaded a model with {session.Dimensions} dimensions; the manifest says {manifest.Dimensions}.");
                    }

                    Volatile.Write(ref _session, session);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                {
                    throw new InferenceException($"The model {manifest.Id} could not be loaded: {ex.Message}", ex);
                }
            }

            return _session!;
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>The tokenizer is only needed for text, so indexing never loads it.</summary>
    private async ValueTask<TextTokenizer> TokenizerAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _tokenizer) is { } loaded)
        {
            return loaded;
        }

        await _loading.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var text = _store.Manifest!.Text;
            try
            {
                _tokenizer ??= TextTokenizer.Load(_store.PathOf(text.Tokenizer), text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                throw new InferenceException($"The tokenizer {text.Tokenizer.Path} could not be loaded: {ex.Message}", ex);
            }

            return _tokenizer;
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>
    /// <c>auto</c> takes the first backend, in registration order, that can run here and has
    /// files in the manifest. A backend asked for by name is used or reported as the
    /// problem; it is never quietly swapped for another.
    /// </summary>
    private static (IEmbeddingBackend? Backend, string? Problem) Choose(ModelStore store, IEmbeddingBackend[] backends, string? configured)
    {
        if (!store.IsReady)
        {
            return (null, store.Problem);
        }

        var wanted = string.IsNullOrWhiteSpace(configured) ? "auto" : configured.Trim();
        if (!wanted.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var named = backends.FirstOrDefault(b => b.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (named is null)
            {
                return (null, $"{BackendKey} asks for the backend '{wanted}', which this build does not have (it has: {string.Join(", ", backends.Select(b => b.Id))}).");
            }

            var availability = named.Probe();
            if (!availability.IsAvailable)
            {
                return (null, $"The {named.Id} backend cannot run on this machine: {availability.Reason}");
            }

            return store.Manifest!.FilesFor(named.Id) is null
                ? (null, $"The model {store.Manifest.Id} has no files for the {named.Id} backend.")
                : (named, null);
        }

        var reasons = new List<string>();
        foreach (var backend in backends)
        {
            var availability = backend.Probe();
            if (availability.IsAvailable && store.Manifest!.FilesFor(backend.Id) is not null)
            {
                return (backend, null);
            }

            reasons.Add($"{backend.Id}: {availability.Reason ?? "no model files"}");
        }

        return (null, reasons.Count > 0 ? $"No inference backend can run here ({string.Join("; ", reasons)})." : "This build has no inference backend.");
    }

    public async ValueTask DisposeAsync()
    {
        await _loading.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_session is { } session)
            {
                _session = null;
                await session.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _loading.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Inference backend {Backend} will run {Model}")]
    private partial void LogBackend(string backend, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The model is installed but nothing can run it: {Problem}")]
    private partial void LogNoBackend(string problem);

    [LoggerMessage(Level = LogLevel.Error, Message = "Embedding is switched off until the engine restarts: {Reason}")]
    private partial void LogDisabled(string reason);
}
