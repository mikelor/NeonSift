using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>What the screen of identical files says, in one place.</summary>
public static class DuplicatesText
{
    public const string Title = "Identical files";

    /// <summary>Said on the screen whatever it lists: what NeonSift will not do, and what a person can.</summary>
    public const string Promise =
        "NeonSift never deletes or moves a file. Show in Explorer opens the folder a file is in, and what to keep is yours to decide there.";

    /// <summary>
    /// What "identical" rests on, said where a person decides what to keep. It is the size and
    /// a hash of the whole file that are compared (XxHash128), not the files byte by byte, and
    /// the screen must not claim more than that.
    /// </summary>
    public const string Compared =
        "Files are listed as identical when they are the same size and a fingerprint of their whole contents is the same. NeonSift does not compare them byte by byte.";

    /// <summary>
    /// Said in place of more groups when the groups changed after the list was opened: the
    /// rest would repeat a group or step over one.
    /// </summary>
    public const string ListChanged =
        "The identical files changed while this list was open, so the rest would not follow on from what is shown. Show the list again to see it as it is now.";

    /// <summary>On the button that asks for the list again from its start.</summary>
    public const string ShowAgain = "Show the list again";

    /// <summary>Said while photos are still being read, when some groups are already listed.</summary>
    public const string StillReading = "NeonSift is still reading your photos, so more may turn up.";

    /// <summary>How many groups there are and the space the extra copies take. Null when there are none.</summary>
    public static string? Summary(DuplicatePage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.TotalGroups == 0)
        {
            return null;
        }

        var groups = page.TotalGroups == 1 ? "1 group of identical files" : string.Create(CultureInfo.CurrentCulture, $"{page.TotalGroups:N0} groups of identical files");
        var extra = page.ExtraFiles == 1 ? "The 1 extra copy takes" : string.Create(CultureInfo.CurrentCulture, $"The {page.ExtraFiles:N0} extra copies take");
        return $"{groups}. {extra} {PhotoText.FileSize(page.ExtraBytes)}.";
    }

    /// <summary>"3 identical files, 4.2 MB each".</summary>
    public static string Heading(DuplicateGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return string.Create(CultureInfo.CurrentCulture, $"{group.Copies.Count:N0} identical files, {PhotoText.FileSize(group.FileSizeBytes)} each");
    }

    /// <summary>Where a file is: its folder and its drive, by the drive's name.</summary>
    public static string Place(DuplicateCopy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        var drive = copy.VolumeLabel.Length == 0 ? "an unnamed drive" : copy.VolumeLabel;
        return copy.Folder.Length == 0 ? $"At the top of {drive}" : $"{copy.Folder} on {drive}";
    }

    /// <summary>
    /// When the file was last changed, as its drive says, in the person's own time. Identical
    /// files were taken at the same moment, so the date taken would not tell them apart.
    /// Null when the engine could not say.
    /// </summary>
    public static string? Changed(DuplicateCopy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return copy.FileModifiedUtc is { } changed ? $"Last changed {changed.ToLocalTime().ToString("d MMMM yyyy, HH:mm", CultureInfo.CurrentCulture)}" : null;
    }

    /// <summary>Why a file cannot be shown in Explorer now. Null when it can.</summary>
    public static string? Away(DuplicateCopy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return copy.Asset.IsVolumeOnline ? null : "Its drive is not connected, so it cannot be shown in Explorer now.";
    }

    /// <summary>What a screen reader calls the button that shows one file.</summary>
    public static string RevealName(DuplicateCopy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return $"Show {copy.Asset.FileName} in Explorer, {Place(copy)}";
    }

    /// <summary>What the screen says in place of a list when there are no groups.</summary>
    /// <param name="reading">Photos are still being read, so the answer is not final.</param>
    public static (string Heading, string Text) Nothing(bool reading) => reading
        ? ("No identical files so far", "NeonSift is still reading your photos, so some may turn up. Come back when the status at the bottom says it has finished.")
        : ("No identical files", "No two files NeonSift has read are the same size with the same fingerprint of their contents. A resized or re-saved copy of a picture is not counted, and neither is a RAW file beside its JPEG.");

    /// <summary>Whether photos are still being read, so that more groups may turn up.</summary>
    public static bool IsReading(IngestionStatus status) => status is not (Idle or Paused or Faulted);
}
