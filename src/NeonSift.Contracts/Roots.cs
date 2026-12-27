namespace NeonSift.Contracts;

/// <summary>A storage volume the catalog knows about, whether or not it is plugged in.</summary>
/// <param name="VolumeId">Identifier minted by NeonSift; stable across drive letters and machines.</param>
/// <param name="Label">The volume label, as last seen.</param>
/// <param name="FileSystem">For example "NTFS" or "exFAT".</param>
/// <param name="IsRemovable">True for memory cards, USB sticks and optical discs.</param>
/// <param name="IsOnline">Whether the volume is mounted right now.</param>
/// <param name="MountPath">Where it is, or was last, mounted, for example <c>E:\</c>.</param>
/// <param name="LastSeenUtc">When the engine last saw it mounted.</param>
public sealed record VolumeInfo(
    Guid VolumeId,
    string Label,
    string? FileSystem,
    bool IsRemovable,
    bool IsOnline,
    string? MountPath,
    DateTimeOffset LastSeenUtc);

/// <summary>A folder the user asked NeonSift to watch.</summary>
/// <param name="RootId">Identifier used to remove the root.</param>
/// <param name="VolumeId">The volume that holds the folder.</param>
/// <param name="VolumeLabel">That volume's label.</param>
/// <param name="RelativePath">The folder relative to the volume's mount point; empty for the whole volume.</param>
/// <param name="IsOnline">Whether the volume is mounted right now.</param>
/// <param name="Photos">Photos the catalog holds under this folder.</param>
public sealed record RootInfo(long RootId, Guid VolumeId, string VolumeLabel, string RelativePath, bool IsOnline, long Photos = 0);

/// <summary>Asks the engine to watch a folder on the machine the engine runs on.</summary>
/// <param name="Path">An absolute path to an existing folder, for example <c>D:\Photos</c>.</param>
public sealed record AddRootRequest(string Path);

/// <summary>Why a request was refused.</summary>
/// <param name="Code">Stable, machine-readable reason, for example <c>invalid_path</c>.</param>
/// <param name="Message">A sentence a person can read.</param>
public sealed record ApiError(string Code, string Message);
