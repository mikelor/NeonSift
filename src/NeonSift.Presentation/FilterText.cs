using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>One filter in use, as the search bar shows it.</summary>
/// <param name="Text">What it lets through, in a few words.</param>
/// <param name="Detail">The whole of it, for a tooltip, when <paramref name="Text"/> is shortened.</param>
/// <param name="Without">The filters that are left when this one is taken off.</param>
/// <param name="Key">What the chip stands for (the kind and the id), the same however it reads: two tags not yet named read alike.</param>
public sealed record FilterChip(string Text, string? Detail, PhotoFilter Without, string Key);

/// <summary>The kinds of filter there are, in the order the toolbar holds them.</summary>
public enum FilterKind
{
    Taken,
    Drive,
    Folder,
    Camera,
    FileType,
    Tag,
}

/// <summary>One kind of filter as the toolbar shows it, in use or not.</summary>
/// <param name="Kind">Which filter it is.</param>
/// <param name="Label">Its name, and after it what it lets through when it is in use.</param>
/// <param name="Detail">The whole of it, for a tooltip, when <paramref name="Label"/> is shortened.</param>
/// <param name="InUse">Whether it narrows the photos now.</param>
/// <param name="Without">The filters that are left when this one is taken off.</param>
public sealed record FilterSlot(FilterKind Kind, string Label, string? Detail, bool InUse, PhotoFilter Without)
{
    /// <summary>What the button that takes it off is called.</summary>
    public string Removal => $"Remove filter: {Detail ?? Label}";

    /// <summary>
    /// When it gives way in a toolbar too narrow for every filter: the lowest goes under "More"
    /// first. The last filters go first, and one in use outstays every one that is not, so
    /// that what narrows the photos is in view for as long as there is room.
    /// </summary>
    public int GivesWay => (InUse ? 10 : 0) + 7 - (int)Kind;     // from 2: what is in the toolbar and is not a filter has NotAFilter, and goes first

    /// <summary>
    /// When what is in the toolbar and is not a filter (Identical files, and the line before
    /// it) gives way: before every filter, in use or not. Not nought, which leaves it to the bar.
    /// </summary>
    public const int NotAFilter = 1;
}

/// <summary>How filters are worded, in one place.</summary>
public static class FilterText
{
    /// <summary>The filters in use, one for each thing chosen. A folder and the volume it is on are one: neither means anything here without the other.</summary>
    /// <param name="tags">The tags there are, to name the ones chosen by.</param>
    public static IReadOnlyList<FilterChip> Chips(PhotoFilter filter, IReadOnlyList<VolumeInfo> volumes, IReadOnlyList<TagInfo>? tags = null)
    {
        var chips = new List<FilterChip>();
        if (Dates(filter.CapturedFrom, filter.CapturedTo) is { } dates)
        {
            chips.Add(new FilterChip(dates, null, filter with { CapturedFrom = null, CapturedTo = null }, "taken"));
        }

        foreach (var volumeId in filter.Volumes)
        {
            var volume = Volume(volumes.FirstOrDefault(known => known.VolumeId == volumeId));
            var without = filter with { Volumes = [.. filter.Volumes.Where(other => other != volumeId)], Folder = null };
            chips.Add(filter.Folder is { } folder
                ? new FilterChip($"In {Leaf(folder)}", $"{folder} on {volume}", without, $"drive {volumeId}")
                : new FilterChip($"On {volume}", null, without, $"drive {volumeId}"));
        }

        chips.AddRange(filter.Cameras.Select(camera =>
            new FilterChip(camera, null, filter with { Cameras = [.. filter.Cameras.Where(other => other != camera)] }, $"camera {camera}")));
        chips.AddRange(filter.FileTypes.Select(type =>
            new FilterChip(FileType(type), null, filter with { FileTypes = [.. filter.FileTypes.Where(other => other != type)] }, $"type {type}")));
        chips.AddRange(filter.Tags.Select(tag =>
            new FilterChip($"Tagged {Tag(tags, tag)}", null, filter with { Tags = [.. filter.Tags.Where(other => other != tag)] }, string.Create(CultureInfo.InvariantCulture, $"tag {tag}"))));

        return chips;
    }

    /// <summary>
    /// Every kind of filter, in the toolbar's order, each with what it is set to. A folder is
    /// on a drive, and neither means anything here without the other: the folder is then the
    /// one in use, its drive is named beside it, and taking the folder off takes off both.
    /// </summary>
    /// <param name="tags">The tags there are, to name the ones chosen by.</param>
    public static IReadOnlyList<FilterSlot> Slots(PhotoFilter filter, IReadOnlyList<VolumeInfo> volumes, IReadOnlyList<TagInfo>? tags = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(volumes);
        var drives = filter.Volumes.Select(id => Volume(volumes.FirstOrDefault(known => known.VolumeId == id))).ToArray();
        var nowhere = filter with { Volumes = [], Folder = null };
        var taken = Dates(filter.CapturedFrom, filter.CapturedTo);
        return
        [
            new FilterSlot(FilterKind.Taken, taken is null ? "Taken" : $"Taken: {taken}", null, taken is not null,
                filter with { CapturedFrom = null, CapturedTo = null }),
            filter.Folder is null || drives.Length == 0
                ? Slot(FilterKind.Drive, "Drive", drives, nowhere)

                // A folder's drive goes with the folder, and says so, having no button of its own.
                : Slot(FilterKind.Drive, "Drive", drives, nowhere) with { InUse = false, Detail = $"Drive: {string.Join(", ", drives)}. Taken off with the folder." },
            filter.Folder is { } folder
                ? new FilterSlot(FilterKind.Folder, $"Folder: {(Leaf(folder) is { Length: > 0 } leaf ? leaf : folder)}",
                    drives.Length == 0 ? $"Folder: {folder}" : $"Folder: {folder} on {string.Join(", ", drives)}", true, nowhere)
                : new FilterSlot(FilterKind.Folder, "Folder", null, false, nowhere),
            Slot(FilterKind.Camera, "Camera", filter.Cameras, filter with { Cameras = [] }),
            Slot(FilterKind.FileType, "File type", [.. filter.FileTypes.Select(FileType)], filter with { FileTypes = [] }),
            Slot(FilterKind.Tag, "Tag", [.. filter.Tags.Select(tag => Tag(tags, tag))], filter with { Tags = [] }),
        ];
    }

    // One thing chosen is named. Several are counted, and named in the tooltip.
    private static FilterSlot Slot(FilterKind kind, string name, IReadOnlyList<string> chosen, PhotoFilter without) => chosen.Count switch
    {
        0 => new FilterSlot(kind, name, null, false, without),
        1 => new FilterSlot(kind, $"{name}: {chosen[0]}", null, true, without),
        _ => new FilterSlot(kind, $"{name}: {chosen.Count} chosen", $"{name}: {string.Join(", ", chosen)}", true, without),
    };

    private static string? Dates(DateOnly? from, DateOnly? to)
    {
        static string Day(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
        return (from, to) switch
        {
            (null, null) => null,
            ({ } first, null) => $"From {Day(first)}",
            (null, { } last) => $"Until {Day(last)}",
            ({ } first, { } last) when first == last => Day(first),
            ({ } first, { } last) => first < last ? $"{Day(first)} – {Day(last)}" : $"{Day(last)} – {Day(first)}",
        };
    }

    public static string FileType(string type) => type == PhotoFilter.AnyRaw ? "RAW, any kind" : PhotoText.Format(type);

    public static string Volume(VolumeInfo? volume) => volume switch
    {
        null => "a volume no longer known",
        { Label.Length: 0 } => "Unnamed volume",
        _ => volume.Label,
    };

    /// <summary>A chosen tag's name. One that is not among the tags known was removed, or the tags have not been asked for yet.</summary>
    public static string Tag(IReadOnlyList<TagInfo>? tags, long tagId) =>
        tags?.FirstOrDefault(tag => tag.TagId == tagId)?.Name ?? (tags is null ? "one chosen" : "one no longer there");

    /// <summary>The last part of a folder's path, which is the name it goes by.</summary>
    public static string Leaf(string folder) => folder[(folder.LastIndexOf('\\') + 1)..];
}
