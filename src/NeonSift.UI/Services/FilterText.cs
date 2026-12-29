using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.UI.Services;

/// <summary>One filter in use, as the search bar shows it.</summary>
/// <param name="Text">What it lets through, in a few words.</param>
/// <param name="Detail">The whole of it, for a tooltip, when <paramref name="Text"/> is shortened.</param>
/// <param name="Without">The filters that are left when this one is taken off.</param>
public sealed record FilterChip(string Text, string? Detail, PhotoFilter Without);

/// <summary>How filters are worded, in one place.</summary>
public static class FilterText
{
    /// <summary>The filters in use. A folder and the volume it is on are one: neither means anything here without the other.</summary>
    public static IReadOnlyList<FilterChip> Chips(PhotoFilter filter, IReadOnlyList<VolumeInfo> volumes)
    {
        var chips = new List<FilterChip>();
        if (Dates(filter.CapturedFrom, filter.CapturedTo) is { } dates)
        {
            chips.Add(new FilterChip(dates, null, filter with { CapturedFrom = null, CapturedTo = null }));
        }

        if (filter.VolumeId is { } volumeId)
        {
            var volume = Volume(volumes.FirstOrDefault(known => known.VolumeId == volumeId));
            var without = filter with { VolumeId = null, Folder = null };
            chips.Add(filter.Folder is { } folder
                ? new FilterChip($"In {Leaf(folder)}", $"{folder} on {volume}", without)
                : new FilterChip($"On {volume}", null, without));
        }

        if (filter.Camera is { } camera)
        {
            chips.Add(new FilterChip(camera, null, filter with { Camera = null }));
        }

        if (filter.FileType is { } type)
        {
            chips.Add(new FilterChip(FileType(type), null, filter with { FileType = null }));
        }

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
