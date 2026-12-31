using NeonSift.Contracts;

namespace NeonSift.Engine.Data;

/// <summary>What a filter from outside must be, the same for browsing and for a search.</summary>
internal static class PhotoFilterRules
{
    /// <summary>
    /// Nothing chosen is nothing, however it was sent; a folder has no slash at its end; and the
    /// same choices are the same filter, in whatever order they were made.
    /// </summary>
    public static PhotoFilter Normalize(PhotoFilter filter)
    {
        static string[] Names(IReadOnlyList<string> names) =>
            [.. names.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        var folder = filter.Folder?.TrimEnd('\\');
        return filter with
        {
            Volumes = [.. filter.Volumes.Distinct().Order()],
            Folder = string.IsNullOrWhiteSpace(folder) ? null : folder,
            Cameras = Names(filter.Cameras),
            FileTypes = Names(filter.FileTypes),
            Tags = [.. filter.Tags.Distinct().Order()],
        };
    }

    /// <summary>Why a filter cannot be used, as a sentence for a person; null when it can.</summary>
    // An album or a tag is not looked up: any number may be asked for, and one that is no album's or tag's holds no photo.
    public static string? Problem(PhotoFilter filter) => filter switch
    {
        _ when filter.CapturedFrom > filter.CapturedTo => "The date range ends before it starts.",
        { Folder: not null, Volumes.Count: not 1 } => "A folder needs the one volume it is on.",
        { Folder.Length: > PhotoFilter.MaxFolderLength } => $"The folder's path is longer than {PhotoFilter.MaxFolderLength} characters.",
        { Volumes.Count: > PhotoFilter.MaxChoices } or { Cameras.Count: > PhotoFilter.MaxChoices } or { FileTypes.Count: > PhotoFilter.MaxChoices } or { Tags.Count: > PhotoFilter.MaxChoices } =>
            $"More than {PhotoFilter.MaxChoices} volumes, cameras, file types or tags are chosen.",
        _ when filter.Cameras.Concat(filter.FileTypes).Any(name => name.Length > PhotoFilter.MaxNameLength) =>
            $"The name of a camera or file type is longer than {PhotoFilter.MaxNameLength} characters.",
        _ => null,
    };
}
