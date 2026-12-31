using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>How the library's folders and counts are worded in the native app.</summary>
public static class LibraryText
{
    /// <summary>The line of the folder tree that stands for the whole library.</summary>
    public const string AllPhotos = "All photos";

    /// <summary>"1 photo", "12,345 photos".</summary>
    public static string Photos(long count) => count == 1 ? "1 photo" : string.Create(CultureInfo.CurrentCulture, $"{count:N0} photos");

    /// <summary>"3 selected".</summary>
    public static string Selected(int count) => string.Create(CultureInfo.CurrentCulture, $"{count:N0} selected");

    /// <summary>Shift with a click, and the photo last ticked has left the list.</summary>
    public const string StretchBeginGone = "The photo you selected from is no longer in this list, so only this one was selected. Select to another from here.";

    /// <summary>Shift with a click on a photo that has left the list.</summary>
    public const string StretchEndGone = "That photo is no longer in this list. Nothing was selected.";

    /// <summary>A stretch too long for one answer, while a scan kept changing the list.</summary>
    public const string StretchListChanged = "The library changed while those photos were being selected, so nothing was selected. Try again in a moment.";

    /// <summary>
    /// A watched folder as the tree names it: "Trips (Pictures)", or the volume's name for a
    /// volume that is watched whole. One whose drive is away says so, in words and not by
    /// color alone.
    /// </summary>
    public static string Root(RootInfo root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var volume = root.VolumeLabel.Length == 0 ? "Unnamed volume" : root.VolumeLabel;
        var name = root.RelativePath.Length == 0 ? volume : $"{FilterText.Leaf(root.RelativePath)} ({volume})";
        return root.IsOnline ? name : $"{name}, not connected";
    }

    /// <summary>What a folder of the tree shows the photos of.</summary>
    public static PhotoFilter In(RootInfo root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new PhotoFilter((Guid[])[root.VolumeId], root.RelativePath.Length == 0 ? null : root.RelativePath);
    }

    /// <summary>The same for a folder inside one that is already shown.</summary>
    public static PhotoFilter Inside(PhotoFilter folder, string name)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return folder with { Folder = string.IsNullOrEmpty(folder.Folder) ? name : $@"{folder.Folder}\{name}" };
    }

    /// <summary>
    /// Where in the folder tree a filter's place is: the watched folder that holds it, the
    /// outermost when several do, and the names of the folders to open below it, in order. Null
    /// when the filter names no one place (no drive, or several), or one that is under no
    /// watched folder: the tree then shows nothing chosen.
    /// </summary>
    public static (RootInfo Root, IReadOnlyList<string> Inside)? PlaceOf(PhotoFilter filter, IReadOnlyList<RootInfo> roots)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(roots);
        if (filter.Volumes is not [var volume])
        {
            return null;
        }

        var folder = filter.Folder ?? "";
        var root = roots
            .Where(root => root.VolumeId == volume && (root.RelativePath.Length == 0 || folder == root.RelativePath || folder.StartsWith(root.RelativePath + '\\', StringComparison.Ordinal)))
            .MinBy(root => root.RelativePath.Length);
        if (root is null)
        {
            return null;
        }

        var below = folder[root.RelativePath.Length..].Trim('\\');
        return (root, below.Length == 0 ? [] : below.Split('\\'));
    }

    /// <summary>
    /// What is said about the photos on screen: how many, and in place of them when there are
    /// none, why, and whether clearing the filters is offered.
    /// </summary>
    /// <param name="query">What is shown.</param>
    /// <param name="count">How many photos the list holds.</param>
    /// <param name="found">What a search came back with; null when the photos are listed without one.</param>
    /// <param name="searching">What to say while another search is being waited for, in place of the count; null when none is.</param>
    public static GridNote Note(SearchQuery query, long count, SearchResponse? found, string? searching = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        var filter = query.Narrowed;
        if (count > 0)
        {
            return new GridNote(searching ?? (found is null ? Photos(count) : SearchText.Summary(found)));
        }

        if (found is not null)
        {
            return new GridNote(searching ?? "", SearchText.NothingFound(query), SearchText.NothingFoundAdvice(query, found), SearchText.OffersClearingFilters(query, found));
        }

        var none = searching ?? Photos(0);
        if (filter == PhotoFilter.None)
        {
            return new GridNote(none, "No photos yet", "Tell NeonSift which folder holds your photos. It only reads them: nothing in the folder is changed, moved or uploaded. Add one under Settings, Folders.", Lead: new("Add a folder", SettingsPart.Folders));
        }

        // A folder and nothing else: there is no filter to clear, the folder is just empty.
        return filter is { Cameras.Count: 0, FileTypes.Count: 0, Tags.Count: 0, CapturedFrom: null, CapturedTo: null, Volumes.Count: 1 }
            ? new GridNote(none, "No photos here", "This folder holds no photos that NeonSift has scanned.")
            : new GridNote(none, "No photos match", SearchText.NoneMatch(filter), OffersClearing: true);
    }

    /// <summary>What the photos on screen are, as the heading over them says it.</summary>
    public static string Heading(SearchQuery query, IReadOnlyList<RootInfo> roots)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(roots);
        if (query.IsActive)
        {
            var what = query.Describe();
            return char.ToUpper(what[0], CultureInfo.CurrentCulture) + what[1..];
        }

        return query.Filter switch
        {
            { Volumes: [_], Folder: { } folder } => FilterText.Leaf(folder),
            { Volumes: [var volume] } => roots.FirstOrDefault(root => root.VolumeId == volume) is { } root
                ? root.VolumeLabel.Length == 0 ? "Unnamed volume" : root.VolumeLabel
                : AllPhotos,
            _ => AllPhotos,
        };
    }

    /// <summary>
    /// Where a photo's file is on this computer, or null while its drive is away. The engine
    /// hands out no full path: it is put together from where the volume is mounted and the
    /// folder and name the catalog holds.
    /// </summary>
    public static string? PathOf(AssetDetail detail, IReadOnlyList<VolumeInfo> volumes)
    {
        ArgumentNullException.ThrowIfNull(detail);
        ArgumentNullException.ThrowIfNull(volumes);
        var mount = volumes.FirstOrDefault(volume => volume.VolumeId == detail.Asset.VolumeId && volume.IsOnline)?.MountPath;
        return mount is null ? null : Path.Combine(mount, detail.Folder, detail.Asset.FileName);
    }
}

/// <summary>What is said about the photos on screen (<see cref="LibraryText.Note"/>).</summary>
/// <param name="Count">Beside the heading: how many photos, or what a search says of itself.</param>
/// <param name="Heading">In place of the photos when there are none; null when there are.</param>
/// <param name="Text">Under the heading: what to do about it.</param>
/// <param name="OffersClearing">Whether a button to clear the filters is offered with it.</param>
/// <param name="Lead">The button that goes to where something can be done about it.</param>
public sealed record GridNote(string Count, string? Heading = null, string? Text = null, bool OffersClearing = false, GridLead? Lead = null);

/// <summary>A button in a message over the photos that opens a part of Settings.</summary>
public sealed record GridLead(string Label, SettingsPart Part);
