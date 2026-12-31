using System.Globalization;
using System.Text.Json;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// What the Windows app says and decides when albums and tags are exported to a file and read
/// back in (F2.14): what the file is called, whether the place chosen for it is a folder
/// NeonSift watches, and what reading one in came to.
/// </summary>
public static class KeepText
{
    public const string Command = "Export or read in";

    public const string CommandName = "Export albums and tags, or read them in from a file";

    public const string ExportCommand = "Export albums and tags…";

    public const string ImportCommand = "Read albums and tags from a file…";

    /// <summary>What the file picker calls the kind of file.</summary>
    public const string FileKind = "NeonSift albums and tags";

    public const string Extension = ".json";

    public const string Working = "Reading the file…";

    public const string WatchedHeading = "Save in a folder NeonSift watches?";

    public const string SaveThereButton = "Save there";

    public const string ElsewhereButton = "Choose another place";

    public const string ResultHeading = "Albums and tags read from the file";

    public const string ExportFailed = "The albums and tags could not be exported.";

    public const string ImportFailed = "The file could not be read in.";

    public const string NotAnswering = "NeonSift's engine is not answering. Nothing was changed. Try again in a moment.";

    public const string TooLarge = "The file is larger than NeonSift reads in. It does not look like a file of albums and tags.";

    /// <summary>The largest file the app opens: the engine takes no more.</summary>
    public const long MaxFileBytes = 64 * 1024 * 1024;

    /// <summary>The name offered for a new file, with the day, so that one made later does not ask to replace it.</summary>
    public static string SuggestedName(DateOnly today) =>
        string.Create(CultureInfo.InvariantCulture, $"NeonSift albums and tags {today:yyyy-MM-dd}");

    /// <summary>
    /// The watched folder a file at <paramref name="path"/> would be in, as its full path;
    /// null when it would be in none. NeonSift writes nothing into a photo folder unless the
    /// person says so, and a file put there by a picker is still NeonSift writing it.
    /// </summary>
    public static string? WatchedFolder(string path, IReadOnlyList<RootInfo> roots, IReadOnlyList<VolumeInfo> volumes)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(volumes);
        foreach (var root in roots)
        {
            if (volumes.FirstOrDefault(volume => volume.VolumeId == root.VolumeId)?.MountPath is not { Length: > 0 } mount)
            {
                continue;       // a drive that was never seen mounted has no path to compare with
            }

            var folder = Path.TrimEndingDirectorySeparator(Path.Combine(mount, root.RelativePath));
            var within = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;     // a drive's root keeps its own
            if (path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar).StartsWith(within, StringComparison.OrdinalIgnoreCase))
            {
                return folder;
            }
        }

        return null;
    }

    public static string WatchedQuestion(string folder) =>
        $"{folder} is a folder NeonSift watches for photos. NeonSift writes nothing into your photo folders unless you say so. " +
        "The file is not a photo and will not show up in the library.";

    /// <summary>What to say once the file is written. The text is the file's own, read to count what is in it.</summary>
    public static string Exported(string file, string path)
    {
        KeepFile? kept = null;
        try
        {
            kept = JsonSerializer.Deserialize(file, NeonSiftJsonContext.Default.KeepFile);
        }
        catch (JsonException)
        {
            // Counted when it can be; the file is written either way, as the engine gave it.
        }

        return kept?.Albums is null || kept.Tags is null
            ? $"Saved to {path}."
            : kept.Albums.Count + kept.Tags.Count == 0
                ? $"Saved to {path}. There are no albums or tags yet, and the file says so."
                : $"Saved {Count(kept.Albums.Count, "album")} and {Count(kept.Tags.Count, "tag")} to {path}.";
    }

    /// <summary>What reading a file in came to, a paragraph each: what changed, then the photos that wait, then those left out.</summary>
    public static IReadOnlyList<string> Result(KeepImportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var lines = new List<string>();
        var made = result.AlbumsMade + result.TagsMade;
        if (result.Added == 0 && made == 0)
        {
            lines.Add(result.Waiting + result.NotFound == 0
                ? "Nothing changed: the library already has everything in this file."
                : "Nothing was added: the library already has what could be read from this file.");
        }
        else
        {
            var names = new List<string>();
            if (result.AlbumsMade > 0)
            {
                names.Add(Count(result.AlbumsMade, "album"));
            }

            if (result.TagsMade > 0)
            {
                names.Add(Count(result.TagsMade, "tag"));
            }

            var there = result.AlbumsThere + result.TagsThere;
            lines.Add(
                (names.Count == 0 ? "" : $"Made {string.Join(" and ", names)}. ")
                + (result.Added == 0 ? "" : result.Added == 1 ? "1 photo was put back in an album or under a tag. " : string.Create(CultureInfo.CurrentCulture, $"Photos were put back in albums and under tags {result.Added:N0} times. "))
                + (there == 0 ? "" : "Albums and tags you already had kept everything they have."));
            lines[0] = lines[0].TrimEnd();
        }

        if (result.Waiting > 0)
        {
            lines.Add(
                $"{Count(result.Waiting, "photo")} {(result.Waiting == 1 ? "is" : "are")} not in the library now. NeonSift keeps {(result.Waiting == 1 ? "its place" : "their places")}: " +
                $"{(result.Waiting == 1 ? "it comes" : "they come")} back when {(result.Waiting == 1 ? "its" : "their")} folder is added in Settings, Folders, or {(result.Waiting == 1 ? "its" : "their")} drive is connected.");
            lines.Add(Named(result.WaitingNames, result.Waiting));
        }

        if (result.NotFound > 0)
        {
            lines.Add(
                $"{Count(result.NotFound, "photo")} {(result.NotFound == 1 ? "was" : "were")} left out: {(result.NotFound == 1 ? "it was" : "they were")} on a drive this library has no folder on, " +
                "and no photo here holds the same picture. Add the folder in Settings, Folders, then read the file in again.");
            lines.Add(Named(result.NotFoundNames, result.NotFound));
        }

        return lines;
    }

    /// <summary>What to say in one line, beside the albums, once the result has been read.</summary>
    public static string Said(KeepImportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Waiting + result.NotFound == 0
            ? result.Added == 0 && result.AlbumsMade + result.TagsMade == 0 ? "Read in. Nothing changed." : "Albums and tags read in."
            : $"Albums and tags read in. {Count(result.Waiting + result.NotFound, "photo")} could not be found now.";
    }

    /// <summary>
    /// Whether an empty file where the person pointed was made by the save picker, and so may
    /// be taken away when they choose another place: only when it was made after the picker
    /// was shown. A clock that disagrees (a file on another machine) leaves the file there.
    /// </summary>
    public static bool MadeByThePicker(DateTime createdUtc, DateTime askedUtc) => createdUtc >= askedUtc;

    /// <summary>What to say when the engine gave no file: its own sentence when there is more than one file holds.</summary>
    public static string ExportRefusal(NeonSiftApiException refused)
    {
        ArgumentNullException.ThrowIfNull(refused);
        return refused.Error.Code is "too_much" or "local_only" ? refused.Error.Message : AlbumsText.Failure(ExportFailed, null);
    }

    /// <summary>What to say when the engine would not take the file.</summary>
    public static string Refusal(NeonSiftApiException refused)
    {
        ArgumentNullException.ThrowIfNull(refused);
        return refused.Error.Code is "invalid_file" or "local_only" ? $"{refused.Error.Message} Nothing was changed." : $"{ImportFailed} Nothing was changed.";
    }

    private static string Named(IReadOnlyList<string> names, int all) =>
        string.Join('\n', names) + (all > names.Count ? string.Create(CultureInfo.CurrentCulture, $"\nand {all - names.Count:N0} more") : "");

    private static string Count(int count, string thing) =>
        count == 1 ? $"1 {thing}" : string.Create(CultureInfo.CurrentCulture, $"{count:N0} {thing}s");
}
