namespace NeonSift.Engine.Inference;

/// <summary>Whether a backend can run on this machine, and if not, why.</summary>
internal sealed record BackendAvailability(bool IsAvailable, string? Reason = null)
{
    public static BackendAvailability Available { get; } = new(true);

    public static BackendAvailability Unavailable(string reason) => new(false, reason);
}

/// <summary>
/// One way of running the model: CPU now, the NPU in sprint 8, others later. The rest of the
/// engine sees only this and <see cref="IEmbeddingSession"/>; nothing outside
/// <c>Inference/Backends</c> knows which runtime is underneath.
/// </summary>
internal interface IEmbeddingBackend
{
    /// <summary>Stable identifier, for example <c>cpu</c> or <c>qnn-htp</c>.</summary>
    string Id { get; }

    /// <summary>Cheap check: are the hardware, driver and runtime present on this machine?</summary>
    BackendAvailability Probe();

    /// <summary>Prepares the model. Encoders may be loaded on first use.</summary>
    ValueTask<IEmbeddingSession> LoadAsync(ModelManifest model, ModelStore store, CancellationToken cancellationToken);
}

/// <summary>A loaded model. Safe to call from several threads at once.</summary>
internal interface IEmbeddingSession : IAsyncDisposable
{
    /// <summary>Length of one embedding.</summary>
    int Dimensions { get; }

    /// <summary>The most images one call may carry.</summary>
    int MaxImageBatch { get; }

    /// <summary>
    /// Embeds <paramref name="count"/> images. Input: planar RGB floats in 0..1,
    /// [count, 3, size, size]. Output: L2-normalized vectors, one after another.
    /// </summary>
    ValueTask EmbedImagesAsync(ReadOnlyMemory<float> pixels, int count, Memory<float> destination, CancellationToken cancellationToken);

    /// <summary>Embeds one text from its token ids. Output: one L2-normalized vector.</summary>
    ValueTask EmbedTextAsync(ReadOnlyMemory<int> tokenIds, Memory<float> destination, CancellationToken cancellationToken);
}
