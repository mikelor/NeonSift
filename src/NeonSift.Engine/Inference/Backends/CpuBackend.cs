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
        var threads = Threads();
        var imagePath = store.PathOf(files.ImageEncoder[0]);
        var textPath = store.PathOf(files.TextEncoder[0]);
        return ValueTask.FromResult<IEmbeddingSession>(new OrtSession(
            model,
            new OrtEncoder(Path.GetFileName(imagePath), () => Load(imagePath, threads)),
            new OrtEncoder(Path.GetFileName(textPath), () => Load(textPath, threads))));
    }

    /// <summary>
    /// Threads one inference may use. The default is half the cores, so embedding a library
    /// leaves the machine usable; <c>Engine:InferenceThreads</c> overrides it.
    /// </summary>
    private int Threads() =>
        int.TryParse(configuration[ThreadsKey], out var configured) && configured > 0
            ? Math.Min(configured, Environment.ProcessorCount)
            : Math.Max(1, Environment.ProcessorCount / 2);

    private static InferenceSession Load(string path, int threads)
    {
        using var options = new Microsoft.ML.OnnxRuntime.SessionOptions
        {
            IntraOpNumThreads = threads,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        };
        return new InferenceSession(path, options);
    }
}
