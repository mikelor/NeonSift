using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>How facts about a photo are worded, in one place so the grid and the viewer agree.</summary>
public static class PhotoText
{
    /// <summary>"February 2024", or null when the photo has no capture time.</summary>
    public static string? Month(AssetInfo asset) => asset.CapturedAt?.ToString("MMMM yyyy", CultureInfo.CurrentCulture);

    /// <summary>"12 February 2024, 14:15" plus the time zone when the camera recorded one.</summary>
    public static string CapturedAt(AssetInfo asset)
    {
        if (asset.CapturedAt is not { } taken)
        {
            return "Not recorded";
        }

        var text = taken.ToString("d MMMM yyyy, HH:mm", CultureInfo.CurrentCulture);
        if (asset.CapturedAtOffsetMinutes is not { } minutes)
        {
            return $"{text} (camera time, zone not recorded)";
        }

        var offset = TimeSpan.FromMinutes(Math.Abs(minutes));
        return $"{text} (UTC{(minutes < 0 ? '-' : '+')}{offset:hh\\:mm})";
    }

    /// <summary>The one thing wrong with a photo that the grid should show, or null.</summary>
    public static PhotoMark? Mark(AssetInfo asset) => asset switch
    {
        { IsMissing: true } => new PhotoMark("missing", "File missing", "The volume is connected but the file is no longer where it was."),
        { IsVolumeOnline: false } => new PhotoMark("offline", "Offline", "The volume that holds this photo is not connected."),
        { ThumbnailKey: null, FailureReason: { } reason } => new PhotoMark("failed", "No preview", Failure(reason)),
        { ThumbnailKey: null } => new PhotoMark("pending", "Waiting", "This photo has not been processed yet."),
        _ => null,
    };

    /// <summary>The engine's failure reason as something a person can act on.</summary>
    public static string Failure(string reason) => reason switch
    {
        _ when reason.StartsWith("thumbnail: codec not installed", StringComparison.Ordinal) =>
            "Windows has no decoder for this format. Install the matching image extension from the Microsoft Store and scan again.",
        _ when reason.StartsWith("thumbnail: cannot decode", StringComparison.Ordinal) =>
            "The file is damaged or is not a picture.",
        _ when reason.StartsWith("thumbnail: unreadable", StringComparison.Ordinal) =>
            "The file could not be read. It may be open in another program; the next scan tries again.",
        _ when reason.StartsWith("thumbnail: could not be stored", StringComparison.Ordinal) =>
            "The preview could not be saved. Check free space on the disk that holds NeonSift's data.",
        _ => $"Could not be processed ({reason}).",
    };

    /// <summary>"4.2 MB".</summary>
    public static string FileSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:N0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):N1} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):N2} GB",
    };

    /// <summary>"JPEG", "HEIF", "RAW (RW2)".</summary>
    public static string Format(string mediaType) =>
        mediaType.StartsWith("raw:", StringComparison.Ordinal)
            ? $"RAW ({mediaType[4..].ToUpperInvariant()})"
            : mediaType.ToUpperInvariant();

    /// <summary>What a screen reader says for a photo in the grid.</summary>
    public static string Label(AssetInfo asset)
    {
        var when = asset.CapturedAt is { } taken ? $", taken {taken.ToString("d MMMM yyyy", CultureInfo.CurrentCulture)}" : string.Empty;
        var mark = Mark(asset) is { } m ? $", {m.Text.ToLower(CultureInfo.CurrentCulture)}" : string.Empty;
        return $"{asset.FileName}{when}{mark}";
    }
}

/// <summary>A state the grid marks on a photo.</summary>
/// <param name="Kind">Stable name used for styling: missing, offline, failed, pending.</param>
/// <param name="Text">Two words at most, shown on the photo.</param>
/// <param name="Explanation">A sentence for the tooltip and the viewer.</param>
public sealed record PhotoMark(string Kind, string Text, string Explanation);
