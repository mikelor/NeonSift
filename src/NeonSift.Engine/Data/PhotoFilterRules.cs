using NeonSift.Contracts;

namespace NeonSift.Engine.Data;

/// <summary>What a filter from outside must be, the same for browsing and for a search.</summary>
internal static class PhotoFilterRules
{
    public const int MaxFolderLength = 2000;
    public const int MaxNameLength = 200;

    /// <summary>Nothing chosen is null, however it was sent, and a folder has no slash at its end.</summary>
    public static PhotoFilter Normalize(PhotoFilter filter)
    {
        static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
        return filter with { Folder = Blank(filter.Folder?.TrimEnd('\\')), Camera = Blank(filter.Camera), FileType = Blank(filter.FileType) };
    }

    /// <summary>Why a filter cannot be used, as a sentence for a person; null when it can.</summary>
    public static string? Problem(PhotoFilter filter) => filter switch
    {
        _ when filter.CapturedFrom > filter.CapturedTo => "The date range ends before it starts.",
        { Folder: not null, VolumeId: null } => "A folder needs the volume it is on.",
        { Folder.Length: > MaxFolderLength } => $"The folder's path is longer than {MaxFolderLength} characters.",
        { Camera.Length: > MaxNameLength } or { FileType.Length: > MaxNameLength } =>
            $"The name of a camera or file type is longer than {MaxNameLength} characters.",
        _ => null,
    };
}
