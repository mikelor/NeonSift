namespace NeonSift.Engine.Volumes;

/// <summary>What the operating system says about a mounted volume right now.</summary>
/// <param name="MountPath">Where it is mounted, with a trailing separator, e.g. <c>D:\</c>.</param>
/// <param name="VolumeGuidPath"><c>\\?\Volume{...}\</c>; null for network shares and substituted drives.</param>
/// <param name="SerialNumber">File-system serial; changes on reformat, only 32 bits.</param>
internal sealed record VolumeIdentity(
    string MountPath,
    string? VolumeGuidPath,
    uint? SerialNumber,
    string Label,
    string? FileSystem,
    long? TotalSizeBytes,
    bool IsRemovable);

/// <summary>Asks the operating system about volumes. Replaced by a fake in tests.</summary>
internal interface IVolumeProbe
{
    /// <summary>The volume that holds <paramref name="path"/>, or null when it cannot be read (offline, ejected).</summary>
    VolumeIdentity? Probe(string path);

    /// <summary>Every volume mounted with a drive letter.</summary>
    IReadOnlyList<VolumeIdentity> GetMounted();

    /// <summary>The root of every drive letter in use (<c>C:\</c>), whether or not it can be read. Asks no drive anything.</summary>
    IReadOnlyList<string> GetDrives();
}

/// <summary>A row of the <c>Volumes</c> table.</summary>
internal sealed record VolumeRecord(
    Guid VolumeId,
    string? VolumeGuidPath,
    uint? SerialNumber,
    string Label,
    string? FileSystem,
    long? TotalSizeBytes,
    bool IsRemovable,
    string? LastMountPath,
    DateTimeOffset LastSeenUtc);
