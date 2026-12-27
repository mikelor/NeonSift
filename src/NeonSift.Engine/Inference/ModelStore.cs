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
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Problem = ex.Message;
        }

        if (Problem is not null)
        {
            LogUnavailable(logger, Problem, Directory);
        }
    }

    /// <summary>Where model files are looked for.</summary>
    public string Directory { get; }

    /// <summary>
    /// The manifest, when one could be read. Its files may still be missing; see
    /// <see cref="ImageProblem"/> and <see cref="TextProblem"/>.
    /// </summary>
    public ModelManifest? Manifest { get; }

    /// <summary>Why no manifest could be read, in words for a person; null when one was.</summary>
    public string? Problem { get; }

    /// <summary>True when there is a manifest. Whether its files are in place is asked per backend.</summary>
    public bool HasManifest => Manifest is not null;

    /// <summary>
    /// Why this backend cannot embed pictures, in words for a person; null when it can. Only
    /// the image encoder's files are looked at: indexing needs nothing else, so a missing
    /// text encoder or another backend's files do not hold it up.
    /// </summary>
    public string? ImageProblem(string backendId) =>
        Problem ?? (Manifest!.FilesFor(backendId) is { } files
            ? FindProblem(Manifest, Directory, files.ImageEncoder)
            : NoFiles(backendId));

    /// <summary>Why this backend cannot embed search text; null when it can. Looks at the text encoder and the tokenizer.</summary>
    public string? TextProblem(string backendId) =>
        Problem ?? (Manifest!.FilesFor(backendId) is { } files
            ? FindProblem(Manifest, Directory, files.TextEncoder.Append(Manifest.Text.Tokenizer))
            : NoFiles(backendId));

    private string NoFiles(string backendId) => $"The model {Manifest!.Id} has no files for the {backendId} backend.";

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
    private static string? FindProblem(ModelManifest manifest, string directory, IEnumerable<ModelFile> files)
    {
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "No usable model manifest, so photos are cataloged but not embedded: {Problem} (models folder: {Directory})")]
    private static partial void LogUnavailable(ILogger logger, string problem, string directory);
}
