using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>How facts about a photo are worded, in one place so the grid and the viewer agree.</summary>
public static class PhotoText
{
    /// <summary>
    /// Whether "find similar" is offered for a photo: only once the engine has made it
    /// searchable. Offered for another, it would be refused after the person had asked.
    /// </summary>
    public static bool CanBeCompared(AssetInfo asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return asset.IsSearchable;
    }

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

    /// <summary>
    /// "RAW+JPEG" for a photo the camera saved as a RAW file and a JPEG (or "RAW+HEIF"), which
    /// the library lists once; null for a photo that is one file. Words, since a sign alone
    /// would have to be learned.
    /// </summary>
    public static string? Pair(AssetInfo asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return asset.Paired is { Count: > 0 } ? $"RAW+{Format(asset.MediaType)}" : null;
    }

    /// <summary>"One photo in 2 files: IMG_1.JPG and IMG_1.CR2", for the tooltip of a pair; null for a photo that is one file.</summary>
    public static string? PairExplanation(AssetInfo asset)
    {
        if (Pair(asset) is null)
        {
            return null;
        }

        var behind = asset.Paired!.Select(file => file.FileName).ToList();
        return $"One photo in {behind.Count + 1} files: {asset.FileName}{(behind.Count > 1 ? ", " + string.Join(", ", behind[..^1]) : "")} and {behind[^1]}";
    }

    /// <summary>
    /// A tile's tooltip: what it would say anyway, and under it the files of a pair. On the
    /// tile itself, since the words RAW+JPEG on it take no pointer of their own.
    /// </summary>
    public static string Tip(AssetInfo asset, string tip) => PairExplanation(asset) is { } files ? $"{tip}\n{files}" : tip;

    /// <summary>
    /// The files of a photo that is more than one file, the one shown first: each with its
    /// kind and size, and whether it can be shown where it is. Empty for a photo that is one
    /// file, whose kind and size are among <see cref="Facts"/>.
    /// </summary>
    /// <param name="asset">The photo.</param>
    /// <param name="detail">Its details when they are here: the size of the file that is shown comes with them.</param>
    public static IReadOnlyList<PhotoFile> Files(AssetInfo asset, AssetDetail? detail)
    {
        if (Pair(asset) is null)
        {
            return [];
        }

        // The files of a pair are in one folder, so on one drive: away together.
        var files = new List<PhotoFile>
        {
            new(asset.AssetId, asset.FileName, About(asset.MediaType, detail?.FileSizeBytes, asset.IsMissing), !asset.IsMissing && asset.IsVolumeOnline),
        };
        files.AddRange(asset.Paired!.Select(file =>
            new PhotoFile(file.AssetId, file.FileName, About(file.MediaType, file.FileSizeBytes, file.IsMissing), !file.IsMissing && asset.IsVolumeOnline)));
        return files;

        static string About(string mediaType, long? bytes, bool missing) =>
            Format(mediaType) + (bytes is { } size ? $", {FileSize(size)}" : "") + (missing ? ", file missing" : "");
    }

    /// <summary>The camera as one name. Most cameras repeat the maker's name in the model.</summary>
    public static string? Camera(AssetInfo asset) => (asset.CameraMake, asset.CameraModel) switch
    {
        (null, null) => null,
        ({ } make, null) => make,
        (null, { } model) => model,
        ({ } make, { } model) => model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model : $"{make} {model}",
    };

    /// <summary>"the volume “Trips”", for a sentence; "its volume" when it has no label or is not known yet.</summary>
    public static string VolumeName(AssetDetail? detail) => detail is { VolumeLabel.Length: > 0 } ? $"the volume “{detail.VolumeLabel}”" : "its volume";

    /// <summary>What the viewer says above the facts when the original cannot be reached, or null.</summary>
    public static string? Notice(AssetInfo asset, AssetDetail? detail) => asset switch
    {
        { IsMissing: true } => $"The file is missing. {Capital(VolumeName(detail))} is connected, but the file is no longer in this folder. If it was moved to a watched folder, the next scan finds it again.",
        { IsVolumeOnline: false } => $"This photo is on {VolumeName(detail)}, which is not connected. Connect it to scan or open the original.",
        _ => null,
    };

    private static string Capital(string text) => char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    /// <summary>The facts the viewer lists beside a photo, each with its name. Those of the file come with <paramref name="detail"/>.</summary>
    public static IReadOnlyList<(string Name, string Value)> Facts(AssetInfo asset, AssetDetail? detail)
    {
        var culture = CultureInfo.CurrentCulture;
        var facts = new List<(string, string)> { ("Taken", CapturedAt(asset)) };
        if (asset is { Width: { } width, Height: { } height })
        {
            facts.Add(("Size", string.Create(culture, $"{width:N0} × {height:N0} ({width * (double)height / 1e6:N1} MP)")));
        }

        if (Camera(asset) is { } camera)
        {
            facts.Add(("Camera", camera));
        }

        if (asset.LensModel is { } lens)
        {
            facts.Add(("Lens", lens));
        }

        if (asset is { Latitude: { } latitude, Longitude: { } longitude })
        {
            facts.Add(("Location", string.Create(culture, $"{latitude:F5}, {longitude:F5}")));
        }

        var pair = Pair(asset);
        facts.Add(("Format", pair is null ? Format(asset.MediaType) : $"{pair}, {asset.Paired!.Count + 1} files"));
        if (TagsText.Fact(detail) is { } tags)
        {
            facts.Add(("Tags", tags));
        }

        if (detail is not null)
        {
            if (pair is null)
            {
                facts.Add(("File size", FileSize(detail.FileSizeBytes)));       // of a pair, each file says its own (Files)
            }

            facts.Add(("Volume", detail.VolumeLabel.Length == 0 ? "Unnamed volume" : detail.VolumeLabel));
            facts.Add(("Folder", detail.Folder.Length == 0 ? "Top level" : detail.Folder));
        }

        return facts;
    }

    /// <summary>What a screen reader says for a place whose photo is not here yet: not the name of the one it showed before.</summary>
    public const string Loading = "Loading…";

    /// <summary>What a screen reader says for a photo in the grid.</summary>
    /// <param name="asset">The photo.</param>
    /// <param name="byName">Whether a search found it by a name and not by what is in the picture.</param>
    public static string Label(AssetInfo asset, bool byName) => byName ? $"{Label(asset)}, found by name" : Label(asset);

    /// <summary>The same for a photo that can be selected, which the ring and the tick say to the eye.</summary>
    public static string Label(AssetInfo asset, bool byName, bool selected) => selected ? $"{Label(asset, byName)}, selected" : Label(asset, byName);

    /// <summary>What a screen reader says for a photo in the grid.</summary>
    public static string Label(AssetInfo asset)
    {
        var when = asset.CapturedAt is { } taken ? $", taken {taken.ToString("d MMMM yyyy", CultureInfo.CurrentCulture)}" : string.Empty;
        var mark = Mark(asset) is { } m ? $", {m.Text.ToLower(CultureInfo.CurrentCulture)}" : string.Empty;
        var pair = Pair(asset) is { } both ? $", {both.Replace("+", " and ", StringComparison.Ordinal)}" : string.Empty;     // read aloud as words
        return $"{asset.FileName}{pair}{when}{mark}";
    }
}

/// <summary>One file of a photo that is more than one file: a RAW and its JPEG.</summary>
/// <param name="AssetId">The file's own identifier, to ask the engine where it is.</param>
/// <param name="FileName">Its name.</param>
/// <param name="About">"RAW (CR2), 24.1 MB", and "file missing" when it is.</param>
/// <param name="CanBeShown">Whether the file can be reached now: it is not missing and its drive is connected.</param>
public sealed record PhotoFile(long AssetId, string FileName, string About, bool CanBeShown);

/// <summary>A state the grid marks on a photo.</summary>
/// <param name="Kind">Stable name used for styling: missing, offline, failed, pending.</param>
/// <param name="Text">Two words at most, shown on the photo.</param>
/// <param name="Explanation">A sentence for the tooltip and the viewer.</param>
public sealed record PhotoMark(string Kind, string Text, string Explanation);
