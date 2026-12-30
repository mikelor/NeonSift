using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>One filter in use, as the search bar shows it.</summary>
/// <param name="Text">What it lets through, in a few words.</param>
/// <param name="Detail">The whole of it, for a tooltip, when <paramref name="Text"/> is shortened.</param>
/// <param name="Without">The filters that are left when this one is taken off.</param>
public sealed record FilterChip(string Text, string? Detail, PhotoFilter Without);

/// <summary>How filters are worded, in one place.</summary>
public static class FilterText
{
    /// <summary>The filters in use, one for each thing chosen. A folder and the volume it is on are one: neither means anything here without the other.</summary>
    public static IReadOnlyList<FilterChip> Chips(PhotoFilter filter, IReadOnlyList<VolumeInfo> volumes)
    {
        var chips = new List<FilterChip>();
        if (Dates(filter.CapturedFrom, filter.CapturedTo) is { } dates)
        {
            chips.Add(new FilterChip(dates, null, filter with { CapturedFrom = null, CapturedTo = null }));
        }

        foreach (var volumeId in filter.Volumes)
        {
            var volume = Volume(volumes.FirstOrDefault(known => known.VolumeId == volumeId));
            var without = filter with { Volumes = [.. filter.Volumes.Where(other => other != volumeId)], Folder = null };
            chips.Add(filter.Folder is { } folder
                ? new FilterChip($"In {Leaf(folder)}", $"{folder} on {volume}", without)
                : new FilterChip($"On {volume}", null, without));
        }

        chips.AddRange(filter.Cameras.Select(camera =>
            new FilterChip(camera, null, filter with { Cameras = [.. filter.Cameras.Where(other => other != camera)] })));
        chips.AddRange(filter.FileTypes.Select(type =>
            new FilterChip(FileType(type), null, filter with { FileTypes = [.. filter.FileTypes.Where(other => other != type)] })));

        return chips;
    }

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

    /// <summary>The last part of a folder's path, which is the name it goes by.</summary>
    public static string Leaf(string folder) => folder[(folder.LastIndexOf('\\') + 1)..];
}
