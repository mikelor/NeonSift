using NeonSift.Engine.Inference;

namespace NeonSift.Engine.Tests.Support;

/// <summary>A backend known only by its id, which never runs a model: it is there to be chosen, or to fail.</summary>
internal sealed class NamedBackend(string id) : IEmbeddingBackend
{
    public string Id => id;

    public BackendAvailability Availability { get; set; } = BackendAvailability.Available;

    /// <summary>What loading the model fails with. Without one, loading is a mistake in the test.</summary>
    public Exception? LoadFailure { get; set; }

    public int Loads { get; private set; }

    public BackendAvailability Probe() => Availability;

    public ValueTask<IEmbeddingSession> LoadAsync(ModelManifest model, ModelStore store, CancellationToken cancellationToken)
    {
        Loads++;
        throw LoadFailure ?? new InvalidOperationException("not expected to be loaded");
    }
}
