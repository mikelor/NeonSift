using NeonSift.Engine.Data;

namespace NeonSift.Engine.Inference;

/// <summary>
/// Finds the embedding model on disk and says whether it can be used. A missing or damaged
/// model is an ordinary state, not an error: the engine still catalogs and browses, and
/// embedding waits until the model is there.
/// </summary>
internal sealed partial class ModelStore
{
    public const string ModelsDirectoryKey = "Engine:ModelsDirectory";
    public const string ManifestFileName = "manifest.json";

    private const string EmbeddedManifest = "NeonSift.Engine.Inference.Manifests.default.json";

    public ModelStore(CatalogOptions catalog, IConfiguration configuration, ILogger<ModelStore> logger)
    {
        var configured = configuration[ModelsDirectoryKey];
        Directory = Path.GetFullPath(string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(catalog.DataDirectory, "models")
            : Environment.ExpandEnvironmentVariables(configured));

        try
        {
            Manifest = ReadManifest(Directory);
            Problem = FindProblem(Manifest, Directory);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Problem = ex.Message;
        }

        if (Problem is null)
        {
            LogReady(logger, Manifest!.Id, Manifest.Version, Directory);
        }
        else
        {
            LogUnavailable(logger, Problem, Directory);
        }
    }

    /// <summary>Where model files are looked for.</summary>
    public string Directory { get; }

    /// <summary>The manifest, when one could be read. Its files may still be missing; see <see cref="Problem"/>.</summary>
    public ModelManifest? Manifest { get; }

    /// <summary>Why the model cannot be used, in words for a person; null when it can.</summary>
    public string? Problem { get; }

    /// <summary>True when the manifest is readable and every file it names is in place.</summary>
    public bool IsReady => Problem is null;

    /// <summary>The full path of a file the manifest names.</summary>
    public string PathOf(ModelFile file) => Path.Combine(Directory, file.Path);

    /// <summary>
    /// A <c>manifest.json</c> in the models folder describes what is in it; without one the
    /// folder is expected to hold the model this build was made for.
    /// </summary>
    private static ModelManifest ReadManifest(string directory)
    {
        var own = Path.Combine(directory, ManifestFileName);
        if (File.Exists(own))
        {
            return ModelManifest.Parse(File.ReadAllBytes(own));
        }

        using var stream = typeof(ModelStore).Assembly.GetManifestResourceStream(EmbeddedManifest)
            ?? throw new InvalidDataException("The built-in model manifest is missing from this build.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return ModelManifest.Parse(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
    }

    /// <summary>
    /// Checks presence and exact size. Size catches a download that stopped half way, which
    /// is what goes wrong in practice; hashing 1.4 GB at every start would cost seconds.
    /// </summary>
    private static string? FindProblem(ModelManifest manifest, string directory)
    {
        var files = manifest.Backends.Values
            .SelectMany(backend => backend.ImageEncoder.Concat(backend.TextEncoder))
            .Append(manifest.Text.Tokenizer)
            .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var info = new FileInfo(Path.Combine(directory, file.Path));
            if (!info.Exists)
            {
                return $"The model {manifest.Id} is not installed: {file.Path} is missing from the models folder.";
            }

            if (info.Length != file.Bytes)
            {
                return $"The model {manifest.Id} is incomplete: {file.Path} is {info.Length:N0} bytes, expected {file.Bytes:N0}.";
            }
        }

        return null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Embedding model {Id} ({Version}) found in {Directory}")]
    private static partial void LogReady(ILogger logger, string id, string version, string directory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No usable embedding model, so photos are cataloged but not embedded: {Problem} (models folder: {Directory})")]
    private static partial void LogUnavailable(ILogger logger, string problem, string directory);
}
