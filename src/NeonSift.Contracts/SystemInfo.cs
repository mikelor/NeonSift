namespace NeonSift.Contracts;

/// <summary>Describes the running engine. Returned by <c>GET /api/v1/system</c>.</summary>
/// <param name="Version">Engine version.</param>
/// <param name="OperatingSystem">Operating system description.</param>
/// <param name="Architecture">Process architecture, for example <c>Arm64</c>.</param>
/// <param name="Runtime">.NET runtime description.</param>
/// <param name="IsNativeAot">Whether the engine is running as a Native AOT executable.</param>
/// <param name="Backend">Identifier of the active inference backend, <c>none</c>, or <see cref="BackendStarting"/> while it is not known yet.</param>
/// <param name="Decoders">The image formats this machine can decode, for example <c>jpeg</c>, <c>heif</c>, <c>raw:cr3</c>. Depends on the codecs installed in Windows.</param>
/// <param name="StartedAtUtc">When the engine process started.</param>
/// <param name="Model">The embedding model this engine uses or expects, with its version; null when it knows of none.</param>
/// <param name="ModelProblem">Why photos cannot be embedded, in words for a person (for example the model is not installed); null when they can.</param>
/// <param name="BackendNote">The backends the engine would have preferred, each with why it is not in use (for example <c>qnn-htp: no NPU was found</c>); null when the first choice is running.</param>
/// <param name="SearchProblem">Why search text cannot be embedded although photos can (the text half of the model is missing); null when it can, and when <paramref name="ModelProblem"/> already says nothing works.</param>
/// <param name="ModelNote">Why photos that were searchable are being made searchable again (the model changed); null when they are not.</param>
public sealed record SystemInfo(
    string Version,
    string OperatingSystem,
    string Architecture,
    string Runtime,
    bool IsNativeAot,
    string Backend,
    IReadOnlyList<string> Decoders,
    DateTimeOffset StartedAtUtc,
    string? Model = null,
    string? ModelProblem = null,
    string? SearchProblem = null,
    string? BackendNote = null,
    string? ModelNote = null)
{
    /// <summary>What <see cref="Backend"/> says in the first moments after a start, while the engine is still finding out whether the NPU can be used. Ask again.</summary>
    public const string BackendStarting = "starting";
}
