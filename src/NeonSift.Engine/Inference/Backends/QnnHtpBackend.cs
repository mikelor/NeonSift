using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using NeonSift.Engine.Data;
using SessionOptions = Microsoft.ML.OnnxRuntime.SessionOptions;

namespace NeonSift.Engine.Inference.Backends;

/// <summary>
/// Runs the model on the Hexagon NPU of a Snapdragon PC, through ONNX Runtime's QNN
/// execution provider. The whole graph runs on the NPU or the session fails: nothing is
/// quietly handed to the CPU, so a number measured here is an NPU number.
/// <para>
/// QNN is a plug-in provider. Its library is registered with ONNX Runtime once per process,
/// after which the NPU appears as a device; that list is also the availability check, since
/// <c>GetAvailableProviders()</c> never names QNN.
/// </para>
/// </summary>
internal sealed partial class QnnHtpBackend : IEmbeddingBackend
{
    public const string BackendId = "qnn-htp";
    public const string PerformanceModeKey = "Engine:Npu:PerformanceMode";
    public const string DefaultPerformanceMode = "burst";

    // The literal name. The package's own helper for it reads Assembly.Location, which a Native AOT build cannot answer.
    private const string Provider = "QNNExecutionProvider";
    private const string ProviderLibrary = "onnxruntime_providers_qnn.dll";
    private const string HtpLibrary = "QnnHtp.dll";

    // The provider only warns about a mode it does not know and carries on in its default,
    // so a typing mistake would go unnoticed. These are the ones it accepts.
    private static readonly string[] s_performanceModes =
    [
        "burst", "sustained_high_performance", "high_performance", "balanced", "low_balanced",
        "power_saver", "low_power_saver", "high_power_saver", "extreme_power_saver", "default",
    ];

    private static readonly Lock s_registering = new();
    private static string? s_registeredFrom;

    private readonly ILogger<QnnHtpBackend> _logger;
    private readonly ContextCache _cache;
    private readonly string _performanceMode;
    private readonly Lazy<BackendAvailability> _availability;

    public QnnHtpBackend(IConfiguration configuration, CatalogOptions catalog, ILogger<QnnHtpBackend> logger)
    {
        _logger = logger;
        _cache = new ContextCache(Path.Combine(catalog.DataDirectory, "npu-cache"), logger);
        _performanceMode = configuration[PerformanceModeKey] is { Length: > 0 } mode ? mode.Trim() : DefaultPerformanceMode;
        _availability = new Lazy<BackendAvailability>(ProbeOnce);
    }

    public string Id => BackendId;

    /// <summary>Where compiled models are kept.</summary>
    public string CacheDirectory => _cache.Root;

    public BackendAvailability Probe() => _availability.Value;

    private BackendAvailability ProbeOnce()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
        {
            return BackendAvailability.Unavailable("the Hexagon NPU is only reachable from an ARM64 build on a Snapdragon PC.");
        }

        if (FindLibrary() is not { } library)
        {
            return BackendAvailability.Unavailable($"the QNN provider library ({ProviderLibrary}) is not beside the engine.");
        }

        try
        {
            Register(library);
            return Devices().Count > 0
                ? BackendAvailability.Available
                : BackendAvailability.Unavailable("ONNX Runtime found no NPU through the QNN provider (no Hexagon NPU, or its driver is missing).");
        }
        catch (Exception ex)
        {
            // Everything, not only what ONNX Runtime is known to throw: the answer is kept
            // for the life of the process, and whatever went wrong in a plug-in's native
            // start-up, "no NPU" is the right reading of it. The engine goes on without.
            LogProbeFailed(ex);
            return BackendAvailability.Unavailable($"the QNN provider could not be started: {ex.Message}");
        }
    }

    public ValueTask<IEmbeddingSession> LoadAsync(ModelManifest model, ModelStore store, CancellationToken cancellationToken)
    {
        if (Probe() is { IsAvailable: false, Reason: var reason })
        {
            throw new InferenceException($"The {Id} backend cannot run on this machine: {reason}");
        }

        if (!s_performanceModes.Contains(_performanceMode, StringComparer.Ordinal))
        {
            throw new InferenceException(
                $"{PerformanceModeKey} is '{_performanceMode}', which the NPU does not know. It can be: {string.Join(", ", s_performanceModes)}.");
        }

        var files = model.FilesFor(Id) ?? throw new InvalidDataException($"The manifest of {model.Id} lists no files for the {Id} backend.");
        var key = ContextCache.Key(model, files, RuntimeIdentity() + '|' + Written(files, store));

        // shortcut: everything else under npu-cache goes, on the understanding that one
        // engine owns its data folder. Two engines with different models sharing one would
        // delete each other's compiled models and compile at every start.
        _cache.Prune(key);

        var imagePath = store.PathOf(files.ImageEncoder[0]);
        var textPath = store.PathOf(files.TextEncoder[0]);
        var withText = store.TextProblem(Id) is null;
        var session = new OrtSession(
            model,
            new OrtEncoder(Path.GetFileName(imagePath), () => LoadEncoder(key, "image", imagePath)),
            new OrtEncoder(Path.GetFileName(textPath), () => LoadEncoder(key, "text", textPath)));
        return ProveAsync(session, withText, cancellationToken);
    }

    /// <summary>
    /// Whether the NPU will take this model is only known once it has compiled it, so both
    /// encoders are loaded before the session is handed out: a refusal of either then
    /// reaches the embedder while it can still choose another backend, and no search ever
    /// waits on a compile. A library embedded here with a text encoder the NPU refused
    /// could otherwise not be searched at all. The text encoder is left for the first
    /// search only when its files are not installed, which the engine reports already.
    /// <para>
    /// Compiling takes seconds and blocks, so it is kept off the caller's thread. It cannot
    /// be stopped half way: a cancel during it is seen when the encoder is done, and
    /// disposing the session waits for it, which is the delay a shutdown during a first
    /// compile shows.
    /// </para>
    /// </summary>
    private static async ValueTask<IEmbeddingSession> ProveAsync(OrtSession session, bool withText, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Run(
                () =>
                {
                    session.LoadImageEncoder();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (withText)
                    {
                        session.LoadTextEncoder();
                    }
                },
                cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private InferenceSession LoadEncoder(string key, string encoder, string modelPath)
    {
        var started = Stopwatch.GetTimestamp();
        var session = _cache.Load(
            key,
            encoder,
            fromCache: compiled =>
            {
                using var options = NpuOptions();
                return new InferenceSession(compiled, options);
            },
            compile: writeTo =>
            {
                // Compiles the graph for the NPU (seconds) and writes the result as it goes:
                // a small ONNX file naming a binary beside it.
                using var options = NpuOptions();
                options.AddSessionConfigEntry("ep.context_enable", "1");
                options.AddSessionConfigEntry("ep.context_file_path", writeTo);
                options.AddSessionConfigEntry("ep.context_embed_mode", "0");
                return new InferenceSession(modelPath, options);
            },
            OrtSession.IsRuntimeFailure);

        LogLoaded(encoder, Stopwatch.GetElapsedTime(started).TotalMilliseconds, _performanceMode);
        return session;
    }

    private SessionOptions NpuOptions()
    {
        var options = new SessionOptions();
        try
        {
            // The device is named outright. This is the one overload that both targets a
            // plug-in provider and takes its options; the "QNN" + dictionary form throws,
            // and the selection policy cannot carry options.
            options.AppendExecutionProvider(OrtEnv.Instance(), Devices(), new Dictionary<string, string>
            {
                ["htp_performance_mode"] = _performanceMode,
            });

            // Any part of the graph the NPU cannot run is an error, not a silent detour through the CPU.
            options.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
            return options;
        }
        catch
        {
            options.Dispose();
            throw;
        }
    }

    private static List<OrtEpDevice> Devices() => [.. OrtEnv.Instance().GetEpDevices()
        .Where(device => device.EpName == Provider && device.HardwareDevice.Type == OrtHardwareDeviceType.NPU)];

    /// <summary>
    /// A RID-specific build and a publish put native libraries beside the executable; a
    /// portable build (tests, <c>dotnet run</c>) keeps them under <c>runtimes</c>.
    /// </summary>
    private static string? FindLibrary()
    {
        string[] folders =
        [
            AppContext.BaseDirectory,
            Path.Combine(AppContext.BaseDirectory, "runtimes", "win-arm64", "native"),
        ];

        return folders.Select(folder => Path.Combine(folder, ProviderLibrary)).FirstOrDefault(File.Exists);
    }

    /// <summary>ONNX Runtime refuses a second registration under the same name, so it is done once for the process.</summary>
    private static void Register(string library)
    {
        lock (s_registering)
        {
            if (s_registeredFrom is null)
            {
                OrtEnv.Instance().RegisterExecutionProviderLibrary(Provider, library);
                s_registeredFrom = library;
            }
        }
    }

    /// <summary>
    /// What a compiled model depends on besides the model: the runtime, the provider, the
    /// QNN libraries and the chip. Any of them changing means compiling again.
    /// </summary>
    private static string RuntimeIdentity()
    {
        var folder = Path.GetDirectoryName(s_registeredFrom) ?? AppContext.BaseDirectory;
        return string.Join('|',
            OrtEnv.Instance().GetVersionString(),
            Stamp(Path.Combine(folder, ProviderLibrary)),
            Stamp(Path.Combine(folder, HtpLibrary)),
            Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "");

        static string Stamp(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? $"{file.Name}:{FileVersionInfo.GetVersionInfo(path).FileVersion}:{file.Length}" : $"{file.Name}:missing";
        }
    }

    /// <summary>
    /// When each model file was last written. The manifest gives sizes only, and a file
    /// replaced by another of the same size must not go on being served from a compiled
    /// model made of the old one.
    /// </summary>
    private static string Written(BackendFiles files, ModelStore store) => string.Join(',', files.ImageEncoder.Concat(files.TextEncoder)
        .Select(file => File.GetLastWriteTimeUtc(store.PathOf(file)).Ticks));

    [LoggerMessage(Level = LogLevel.Information, Message = "NPU: the {Encoder} encoder is ready after {Milliseconds:F0} ms (performance mode {Mode})")]
    private partial void LogLoaded(string encoder, double milliseconds, string mode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "NPU: the QNN provider could not be started")]
    private partial void LogProbeFailed(Exception exception);
}
