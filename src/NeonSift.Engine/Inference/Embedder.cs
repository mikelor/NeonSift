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

    // What `auto` may use, best first; one entry when a backend was asked for by name.
    private readonly IEmbeddingBackend[] _candidates;
    private IEmbeddingBackend? _backend;
    private string? _note;
    private string? _textProblem;
    private string? _modelNote;
    private readonly ILogger<Embedder> _logger;
    private readonly SemaphoreSlim _loading = new(1, 1);

    private IEmbeddingSession? _session;
    private readonly Func<string, TextInput, Func<string, int[]>> _loadTokenizer;
    private Func<string, int[]>? _tokenizer;
    private string? _problem;
    private bool _disposed;

    /// <param name="loadTokenizer">
    /// Reads the tokenizer file the manifest names and returns what turns text into token
    /// ids. Left out everywhere but in tests, which have no SentencePiece file to read.
    /// </param>
    public Embedder(
        ModelStore store,
        IEnumerable<IEmbeddingBackend> backends,
        IConfiguration configuration,
        ILogger<Embedder> logger,
        Func<string, TextInput, Func<string, int[]>>? loadTokenizer = null)
    {
        _loadTokenizer = loadTokenizer ?? (static (path, text) => TextTokenizer.Load(path, text).Encode);
        _store = store;
        _logger = logger;
        (_candidates, _problem, var passedOver) = Choose(store, [.. backends], configuration[BackendKey]);
        _backend = _candidates.FirstOrDefault();

        if (_backend is not null)
        {
            LogBackend(_backend.Id, store.Manifest!.Id, store.Manifest.Version, store.Directory);
            if (passedOver.Count > 0)
            {
                // Said, not only done: a library quietly embedded on the CPU would look like a slow NPU.
                _note = string.Join("; ", passedOver);
                LogPassedOver(_backend.Id, _note);
            }

            _textProblem = store.TextProblem(_backend.Id);
            if (_textProblem is not null)
            {
                LogNoText(_textProblem, store.Directory);
            }
        }
        else if (store.HasManifest)
        {
            // An unreadable manifest has been reported by the store already.
            LogNotEmbedding(_problem!, store.Directory);
        }
    }

    /// <summary>The model in use, or the one that is expected but not usable; null when no manifest could be read.</summary>
    public ModelManifest? Model => _store.Manifest;

    /// <summary>The backend in use, or <see cref="NoBackend"/>.</summary>
    public string BackendId => IsReady ? Volatile.Read(ref _backend)!.Id : NoBackend;

    /// <summary>
    /// The backends preferred over the one in use, each with why it is not the one in use
    /// (no NPU in this machine, or it would not load the model); null when the first choice
    /// is running.
    /// </summary>
    public string? BackendNote => IsReady ? Volatile.Read(ref _note) : null;

    /// <summary>Why photos that were searchable are being embedded again, in words for a person; null when they are not.</summary>
    public string? ModelNote => IsReady ? Volatile.Read(ref _modelNote) : null;

    /// <summary>Sets <see cref="ModelNote"/> for the life of this process.</summary>
    public void Explain(string note) => Volatile.Write(ref _modelNote, note);

    /// <summary>Why nothing can be embedded, in words for a person; null when it can.</summary>
    /// <remarks>
    /// Set in the constructor, and at most once more by <see cref="Disable"/> from a pipeline
    /// worker (a compare-and-swap, so the first reason wins). Every other thread reads it
    /// here; the volatile read is what lets them see that one late write.
    /// </remarks>
    public string? Problem => Volatile.Read(ref _problem);

    /// <summary>True when pictures can be embedded. Text is a separate question: see <see cref="TextProblem"/>.</summary>
    public bool IsReady => Volatile.Read(ref _backend) is not null && Problem is null;

    /// <summary>
    /// Why search text cannot be embedded although pictures can (the text encoder or the
    /// tokenizer is missing); null when it can, and when <see cref="Problem"/> says it all.
    /// </summary>
    public string? TextProblem => Volatile.Read(ref _textProblem);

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
        if (TextProblem is { } problem)
        {
            throw new InferenceException(problem);
        }

        var session = await SessionAsync(cancellationToken).ConfigureAwait(false);
        var tokenizer = await TokenizerAsync(cancellationToken).ConfigureAwait(false);
        var vector = new float[session.Dimensions];
        await session.EmbedTextAsync(tokenizer(text), vector, cancellationToken).ConfigureAwait(false);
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
                // `auto` goes down its list when a backend that looked usable will not load
                // the model, and says so. A backend asked for by name is the whole list.
                for (var i = Array.IndexOf(_candidates, _backend); ; i++)
                {
                    var backend = _candidates[i];
                    try
                    {
                        Volatile.Write(ref _session, await LoadAsync(backend, cancellationToken).ConfigureAwait(false));
                        break;
                    }
                    catch (InferenceException ex) when (i + 1 < _candidates.Length)
                    {
                        var next = _candidates[i + 1];
                        var note = $"{backend.Id}: {ex.Message}";
                        LogFellBack(ex, backend.Id, next.Id);

                        Volatile.Write(ref _note, _note is { } earlier ? $"{earlier}; {note}" : note);
                        Volatile.Write(ref _textProblem, _store.TextProblem(next.Id));
                        Volatile.Write(ref _backend, next);
                    }
                }
            }

            return _session!;
        }
        finally
        {
            _loading.Release();
        }
    }

    private async ValueTask<IEmbeddingSession> LoadAsync(IEmbeddingBackend backend, CancellationToken cancellationToken)
    {
        var manifest = _store.Manifest!;
        try
        {
            var session = await backend.LoadAsync(manifest, _store, cancellationToken).ConfigureAwait(false);
            if (session.Dimensions != manifest.Dimensions)
            {
                await session.DisposeAsync().ConfigureAwait(false);
                throw new InferenceException(
                    $"The {backend.Id} backend loaded a model with {session.Dimensions} dimensions; the manifest says {manifest.Dimensions}.");
            }

            return session;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            throw new InferenceException($"The model {manifest.Id} could not be loaded: {ex.Message}", ex);
        }
    }

    /// <summary>The tokenizer is only needed for text, so indexing never loads it.</summary>
    private async ValueTask<Func<string, int[]>> TokenizerAsync(CancellationToken cancellationToken)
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
                _tokenizer ??= _loadTokenizer(_store.PathOf(text.Tokenizer), text);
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
    /// <c>auto</c> lists every backend, in registration order, that can run here and has
    /// files in the manifest: the first is used, the rest are what it falls back to, and the
    /// ones before it that could not be used are named. A backend asked for by name is used
    /// or reported as the problem; it is never swapped for another.
    /// </summary>
    private static (IEmbeddingBackend[] Candidates, string? Problem, List<string> PassedOver) Choose(
        ModelStore store, IEmbeddingBackend[] backends, string? configured)
    {
        if (!store.HasManifest)
        {
            return ([], store.Problem, []);
        }

        var wanted = string.IsNullOrWhiteSpace(configured) ? "auto" : configured.Trim();
        if (!wanted.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var named = backends.FirstOrDefault(b => b.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (named is null)
            {
                return ([], $"{BackendKey} asks for the backend '{wanted}', which this build does not have (it has: {string.Join(", ", backends.Select(b => b.Id))}).", []);
            }

            var availability = named.Probe();
            if (!availability.IsAvailable)
            {
                return ([], $"The {named.Id} backend cannot run on this machine: {availability.Reason}", []);
            }

            return store.ImageProblem(named.Id) is { } problem ? ([], problem, []) : ([named], null, []);
        }

        // Every backend that can run here and has its image encoder in place, best first.
        // One that cannot run, or whose files are missing, is passed over and named.
        var usable = new List<IEmbeddingBackend>();
        var reasons = new List<string>();
        var passedOver = new List<string>();
        string? missing = null;
        foreach (var backend in backends)
        {
            var availability = backend.Probe();
            string? reason = null;
            if (!availability.IsAvailable)
            {
                reason = $"{backend.Id}: {availability.Reason}";
                reasons.Add(reason);
            }
            else if (store.ImageProblem(backend.Id) is { } problem)
            {
                missing ??= problem;
                reason = $"{backend.Id}: {problem}";
            }
            else if (usable.Count > 0 && !SameImageFiles(store.Manifest!, usable[0].Id, backend.Id))
            {
                // Other files make other vectors. Falling back to them half way through a run
                // would mix the two, so they are not a fallback. (Named in the settings, or
                // first on its own, such a backend is used, and counts as another model.)
                continue;
            }
            else
            {
                usable.Add(backend);
            }

            // Only what was passed over on the way to the one in use is worth a note.
            if (reason is not null && usable.Count == 0)
            {
                passedOver.Add(reason);
            }
        }

        return usable.Count > 0
            ? ([.. usable], null, passedOver)
            : ([], missing ?? (reasons.Count > 0
                ? $"No inference backend can run here ({string.Join("; ", reasons)})."
                : "This build has no inference backend."), []);
    }

    private static bool SameImageFiles(ModelManifest manifest, string one, string other) =>
        manifest.FilesFor(one)!.ImageEncoder.SequenceEqual(manifest.FilesFor(other)!.ImageEncoder);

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Inference backend {Backend} will run {Model} ({Version}) from {Directory}")]
    private partial void LogBackend(string backend, string model, string version, string directory);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inference runs on {Backend}. Not in use: {Note}")]
    private partial void LogPassedOver(string backend, string note);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Backend} backend could not load the model; falling back to {Next}")]
    private partial void LogFellBack(Exception exception, string backend, string next);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photos are cataloged but not embedded: {Problem} (models folder: {Directory})")]
    private partial void LogNotEmbedding(string problem, string directory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photos can be embedded but search text cannot: {Problem} (models folder: {Directory})")]
    private partial void LogNoText(string problem, string directory);

    [LoggerMessage(Level = LogLevel.Error, Message = "Embedding is switched off until the engine restarts: {Reason}")]
    private partial void LogDisabled(string reason);
}
