using NeonSift.Contracts;
using NeonSift.Engine.Map;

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
            Area = filter.Area is { } area ? Normalize(area) : null,
            Group = string.IsNullOrWhiteSpace(filter.Group) ? null : filter.Group,
        };
    }

    /// <summary>
    /// The same area with its west and east edges from -180 to 180: a map dragged around the
    /// world has them beyond, and one that shows the world more than once is the whole world wide.
    /// </summary>
    public static MapArea Normalize(MapArea area)
    {
        static double Turned(double longitude) => longitude is >= -180 and <= 180 ? longitude : Math.IEEERemainder(longitude, 360);

        return area.East - area.West is >= 360 and < double.PositiveInfinity
            ? area with { West = -180, East = 180 }
            : area with { West = Turned(area.West), East = Turned(area.East) };
    }

    /// <summary>Why an area cannot be used, as a sentence for a person; null when it can.</summary>
    public static string? Problem(MapArea area) => area switch
    {
        _ when !double.IsFinite(area.West + area.East + area.South + area.North) => "The area's edges must be numbers.",
        _ when area.South > area.North => "The area's south edge is north of its north edge.",
        _ => null,
    };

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
        { Area: { } area } when Problem(area) is { } problem => problem,
        { Group.Length: > PhotoFilter.MaxGroupLength } => "That is no group of the map.",
        { Group: { } group } when GroupCells.Parse(group) is null => "That is no group of the map.",
        _ => null,
    };
}
