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

    public const string WatchHeading = "Keep folders up to date";

    /// <summary>What the switch does.</summary>
    public const string WatchAbout = "NeonSift watches your folders on disks built into this computer, and a photo you copy into one appears within seconds.";

    /// <summary>What it costs, and what is done without it: what the person weighs.</summary>
    /// <param name="watching">What the engine said, or null before it did.</param>
    public static string WatchNote(FolderWatching? watching) => watching switch
    {
        null => "",
        { IsOffBySetting: true } => "This is off because the engine was started with the setting Engine:LiveFolders=false. Folders are looked through when NeonSift starts, when a drive returns and when you choose Scan for changes.",
        { IsOn: true } => "While NeonSift is open, Windows will not rename or move a folder that holds one of these folders. Turn this off to do that without closing NeonSift.",
        { ScanEveryMinutes: > 0 and var minutes } => $"Folders are still looked through when NeonSift starts, when a drive returns, {Every(minutes)} and when you choose Scan for changes.",
        _ => "Folders are still looked through when NeonSift starts, when a drive returns and when you choose Scan for changes.",
    };

    private static string Every(double minutes) => minutes == 1 ? "every minute" : string.Create(CultureInfo.CurrentCulture, $"every {minutes:0.##} minutes");

    /// <summary>Whether the switch can be used: not before the engine has answered, nor where whoever started the engine decided it.</summary>
    public static bool CanSwitchWatch(FolderWatching? watching) => watching is { IsOffBySetting: false };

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
