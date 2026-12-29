namespace NeonSift.Engine.Inference.Npu;

/// <summary>
/// The NPU's execution provider, which is Qualcomm's software and not part of NeonSift.
/// Windows installs it, keeps one copy for the machine and updates it (Windows ML's
/// provider catalog). Everything that touches that catalog is behind this, so the rest of
/// the engine, and its tests, can do without Windows ML.
/// </summary>
internal interface INpuProvider
{
    /// <summary>
    /// Why this machine is not offered the NPU at all, from what the process already knows
    /// (its architecture, the Windows version); null when it could have one. Asks nothing of
    /// Windows ML, so it is safe before the person has accepted anything.
    /// </summary>
    string? WhyNotOffered { get; }

    /// <summary>True once <see cref="Register"/> has succeeded in this process.</summary>
    bool IsRegistered { get; }

    /// <summary>
    /// What the registered provider is, for the key of the compiled models: a new version
    /// from Windows means compiling again. Empty until registered.
    /// </summary>
    string Identity { get; }

    /// <summary>
    /// Has Windows download and install the provider if it is not on the machine. May take
    /// minutes. Only ever called after the person accepted.
    /// </summary>
    /// <returns>Null when the provider is installed; otherwise why not, in words for a person.</returns>
    Task<string?> InstallAsync(IProgress<double> progress, CancellationToken cancellationToken);

    /// <summary>
    /// Registers a provider that is already on the machine with ONNX Runtime. Downloads
    /// nothing: one that is missing is reported, not fetched.
    /// </summary>
    /// <returns>Null when registered; otherwise why not, in words for a person.</returns>
    string? Register();
}
