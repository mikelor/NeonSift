using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>What the Folders screen says about the watched folders, in every app that has one.</summary>
public static class FoldersText
{
    /// <summary>Under the heading: what watching a folder means, and what it never does.</summary>
    public const string About = "NeonSift catalogs the photos in these folders. It only reads them: nothing is changed, moved or sent anywhere.";

    /// <summary>A watched folder by its drive's name and its path on it.</summary>
    public static string Describe(RootInfo root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var volume = root.VolumeLabel.Length == 0 ? "Unnamed volume" : root.VolumeLabel;
        return root.RelativePath.Length == 0 ? $"{volume} (whole volume)" : $"{volume} › {root.RelativePath}";
    }

    /// <summary>How many photos it holds and whether its drive is here, in words and not by color alone.</summary>
    /// <param name="volumes">The drives as last heard of, for when one that is away was last seen.</param>
    public static string State(RootInfo root, IReadOnlyList<VolumeInfo> volumes)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(volumes);
        var photos = LibraryText.Photos(root.Photos);
        if (root.IsOnline)
        {
            return $"{photos}, connected";
        }

        return volumes.FirstOrDefault(volume => volume.VolumeId == root.VolumeId) is { } seen
            ? string.Create(CultureInfo.CurrentCulture, $"{photos}, not connected, last seen {seen.LastSeenUtc.ToLocalTime():d MMM yyyy}")
            : $"{photos}, not connected";
    }

    /// <summary>What removing a folder does, said before the second step that does it.</summary>
    public static string BeforeRemoving(RootInfo root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return root.Photos == 1
            ? "Its 1 photo leaves the catalog. The file itself is not touched."
            : string.Create(CultureInfo.CurrentCulture, $"Its {root.Photos:N0} photos leave the catalog. The files themselves are not touched.");
    }

    /// <summary>Whether a scan is going on, so that another is not offered meanwhile.</summary>
    public static bool IsScanning(IngestionStatus? status, bool connected) => connected && status is Scanning or Processing;

    /// <summary>The engine's reasons for not adding a folder, worded for the person who chose it.</summary>
    public static string Explain(ApiError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Code switch
        {
            "invalid_path" => $"That folder cannot be used. {error.Message}",
            "volume_unreadable" => "The drive that holds that folder cannot be read. Check that it is connected and try again.",
            "local_only" => "Folders can only be added from the computer NeonSift runs on.",
            _ => error.Message,
        };
    }
}
