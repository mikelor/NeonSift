namespace NeonSift.Contracts;

/// <summary>Describes the running engine. Returned by <c>GET /api/v1/system</c>.</summary>
/// <param name="Version">Engine version.</param>
/// <param name="OperatingSystem">Operating system description.</param>
/// <param name="Architecture">Process architecture, for example <c>Arm64</c>.</param>
/// <param name="Runtime">.NET runtime description.</param>
/// <param name="IsNativeAot">Whether the engine is running as a Native AOT executable.</param>
/// <param name="Backend">Identifier of the active inference backend, or <c>none</c>.</param>
/// <param name="Decoders">The image formats this machine can decode, for example <c>jpeg</c>, <c>heif</c>, <c>raw:cr3</c>. Depends on the codecs installed in Windows.</param>
/// <param name="StartedAtUtc">When the engine process started.</param>
public sealed record SystemInfo(
    string Version,
    string OperatingSystem,
    string Architecture,
    string Runtime,
    bool IsNativeAot,
    string Backend,
    IReadOnlyList<string> Decoders,
    DateTimeOffset StartedAtUtc);
