using System.Buffers;
using NeonSift.Contracts;
using NeonSift.Engine.Media;

namespace NeonSift.Engine.Inference;

/// <summary>A backend could not load or run the model. Backends raise this in place of their runtime's own exceptions.</summary>
internal sealed class InferenceException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The model would not load, which says nothing about the picture or the words it was wanted for.</summary>
    public bool IsLoadFailure { get; init; }
}

/// <summary>
/// The engine's one way to turn a picture or a piece of text into a vector: picks the
/// backend, loads the model when it is first needed, and does the preprocessing and
/// tokenizing that every backend shares.
/// </summary>
internal sealed partial class Embedder : IAsyncDisposable
{
    public const string BackendKey = "Engine:Backend";
    public const string NoBackend = "none";

    /// <summary>What <see cref="BackendId"/> says until a backend has been chosen.</summary>
    public const string Starting = SystemInfo.BackendStarting;

    private readonly ModelStore _store;

    // What `auto` may use, best first; one entry when a backend was asked for by name.
    private IEmbeddingBackend[] _candidates = [];
    private IEmbeddingBackend? _backend;
    private string? _note;
    private string? _textProblem;
    private readonly ILogger<Embedder> _logger;
    private readonly SemaphoreSlim _loading = new(1, 1);

    private IEmbeddingSession? _session;
    private readonly Func<string, TextInput, Func<string, int[]>> _loadTokenizer;
    private Func<string, int[]>? _tokenizer;
    private string? _problem;
    private bool _disposed;

    // When each encoder was last wanted. Both count as wanted when the model is loaded.
    private readonly TimeProvider _time;
    private long _imageUsed;
    private long _textUsed;

    // Set last, when everything the choice decides has been written: until then the properties say "starting".
    private bool _chosen;
    private readonly Task _choice;
    private readonly TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="loadTokenizer">
    /// Reads the tokenizer file the manifest names and returns what turns text into token
    /// ids. Left out everywhere but in tests, which have no SentencePiece file to read.
    /// </param>
    public Embedder(
        ModelStore store,
        IEnumerable<IEmbeddingBackend> backends,
        IConfiguration configuration,
        ILogger<Embedder> logger,
        Func<string, TextInput, Func<string, int[]>>? loadTokenizer = null,
        TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _loadTokenizer = loadTokenizer ?? (static (path, text) => TextTokenizer.Load(path, text).Encode);
        _store = store;
        _logger = logger;

        IEmbeddingBackend[] all = [.. backends];
        var configured = configuration[BackendKey];
        if (store.HasManifest && all.Any(backend => backend.IsProbeSlow && (IsAuto(configured) || IsNamed(backend, configured!))))
        {
            _choice = Task.Run(() => ChooseBehind(all, configured));
        }
        else
        {
            Take(Choose(store, all, configured));
            _choice = Task.CompletedTask;
            Settle();
        }
    }

    private void ChooseBehind(IEmbeddingBackend[] backends, string? configured)
    {
        try
        {
            Take(Choose(_store, backends, configured));
        }
        catch (Exception ex)
        {
            // A backend answers a fault in its own start-up with "not available". Whatever gets past
            // that must not leave every search waiting for a choice that will never come.
            LogNotChosen(ex);
            Take(([], "What runs the search model could not be chosen. The engine's log says why.", []));
        }
    }

    private void Take((IEmbeddingBackend[] Candidates, string? Problem, List<string> PassedOver) choice)
    {
        (_candidates, var problem, var passedOver) = choice;

        // Switched off while the choice was being made: that reason stays.
        Interlocked.CompareExchange(ref _problem, problem, null);
        _backend = _candidates.FirstOrDefault();
        var store = _store;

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

        Volatile.Write(ref _chosen, true);
    }

    /// <summary>
    /// True while the backend is still being chosen, which the NPU's software can make take a second
    /// (design 5.2). Nothing is ready then and nothing is wrong either.
    /// </summary>
    public bool IsStarting => !Volatile.Read(ref _chosen);

    /// <summary>Ends when a backend has been chosen, or none can be. It never fails.</summary>
    public Task Choice => _choice;

    /// <summary>
    /// Ends when the backend is chosen and the catalog has been brought into line with its model
    /// (<see cref="Ingestion.EmbeddingReconciler"/>). Whatever embeds or searches waits for this first:
    /// going on without would mean the CPU where the NPU was asked for, or another model's vectors.
    /// </summary>
    public Task Settled => _settled.Task;

    /// <summary>Called once the start-up check is over, whatever came of it.</summary>
    public void Settle() => _settled.TrySetResult();

    /// <summary>The model in use, or the one that is expected but not usable; null when no manifest could be read.</summary>
    public ModelManifest? Model => _store.Manifest;

    /// <summary>The backend in use, <see cref="NoBackend"/>, or <see cref="Starting"/> until it is known which.</summary>
    public string BackendId => IsStarting ? Starting : IsReady ? Volatile.Read(ref _backend)!.Id : NoBackend;

    /// <summary>
    /// The backends preferred over the one in use, each with why it is not the one in use
    /// (no NPU in this machine, or it would not load the model); null when the first choice
    /// is running.
    /// </summary>
    public string? BackendNote => IsReady ? Volatile.Read(ref _note) : null;

    /// <summary>Why nothing can be embedded, in words for a person; null when it can.</summary>
    /// <remarks>
    /// Set when the backend is chosen, and at most once more by <see cref="Disable"/> from a pipeline
    /// worker (a compare-and-swap, so the first reason wins). Every other thread reads it
    /// here; the volatile read is what lets them see that one late write.
    /// </remarks>
    public string? Problem => Volatile.Read(ref _problem);

    /// <summary>True when pictures can be embedded. Text is a separate question: see <see cref="TextProblem"/>.</summary>
    public bool IsReady => !IsStarting && Volatile.Read(ref _backend) is not null && Problem is null;

    /// <summary>
    /// Why search text cannot be embedded although pictures can (the text encoder or the
    /// tokenizer is missing); null when it can, and when <see cref="Problem"/> says it all.
    /// </summary>
    public string? TextProblem => IsStarting ? null : Volatile.Read(ref _textProblem);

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
            Volatile.Write(ref _imageUsed, _time.GetTimestamp());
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
        await ChosenAsync(cancellationToken).ConfigureAwait(false);
        if (TextProblem is { } problem)
        {
            throw new InferenceException(problem);
        }

        var session = await SessionAsync(cancellationToken).ConfigureAwait(false);
        var tokenizer = await TokenizerAsync(cancellationToken).ConfigureAwait(false);
        var vector = new float[session.Dimensions];
        Volatile.Write(ref _textUsed, _time.GetTimestamp());
        await session.EmbedTextAsync(tokenizer(text), vector, cancellationToken).ConfigureAwait(false);
        return vector;
    }

    /// <summary>
    /// Gives back the memory of an encoder that has not been used for that long. The next picture or
    /// search loads it again, on the same backend.
    /// </summary>
    public async ValueTask LetGoUnusedAsync(TimeSpan unusedFor, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _session) is not { } session)
        {
            return;
        }

        var image = _time.GetElapsedTime(Volatile.Read(ref _imageUsed)) >= unusedFor;
        var text = _time.GetElapsedTime(Volatile.Read(ref _textUsed)) >= unusedFor;
        if (!image && !text)
        {
            return;
        }

        // One wanted between the look and this is loaded again: a delay, and nothing wrong.
        var gone = await session.LetGoAsync(image, text, cancellationToken).ConfigureAwait(false);
        if (gone.Image || gone.Text)
        {
            LogLetGo(gone is (true, true) ? "image and text encoders" : gone.Image ? "image encoder" : "text encoder", unusedFor);
        }
    }

    private async ValueTask<IEmbeddingSession> SessionAsync(CancellationToken cancellationToken)
    {
        await ChosenAsync(cancellationToken).ConfigureAwait(false);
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
                        var session = await LoadAsync(backend, cancellationToken).ConfigureAwait(false);
                        _imageUsed = _textUsed = _time.GetTimestamp();
                        Volatile.Write(ref _session, session);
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

    // Not once embedding is switched off: the engine is closing, and the NPU's software may take half a minute.
    private Task ChosenAsync(CancellationToken cancellationToken) =>
        Problem is null ? _choice.WaitAsync(cancellationToken) : Task.CompletedTask;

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

        if (!IsAuto(configured))
        {
            var wanted = configured!.Trim();
            var named = backends.FirstOrDefault(b => IsNamed(b, wanted));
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

    private static bool IsAuto(string? configured) =>
        string.IsNullOrWhiteSpace(configured) || configured.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase);

    private static bool IsNamed(IEmbeddingBackend backend, string configured) => backend.Id.Equals(configured.Trim(), StringComparison.OrdinalIgnoreCase);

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Let go of the {Encoders}, unused for {Limit}; loaded again when wanted")]
    private partial void LogLetGo(string encoders, TimeSpan limit);

    [LoggerMessage(Level = LogLevel.Error, Message = "No inference backend could be chosen")]
    private partial void LogNotChosen(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Embedding is switched off until the engine restarts: {Reason}")]
    private partial void LogDisabled(string reason);
}
