using System.Globalization;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>What the Albums screen says, and what is said after photos are put in an album or taken out.</summary>
public static class AlbumsText
{
    public const string Title = "Albums";

    public const string NoneHeading = "No albums yet";

    /// <summary>For the Windows app, where an album can be made.</summary>
    public const string NoneText = "An album keeps photos together without moving their files. Make one here, or select photos in Photos and choose Add to album.";

    /// <summary>For a phone or a browser, which shows albums and does not change them.</summary>
    public const string NoneTextViewing = "An album keeps photos together without moving their files. Albums are made in NeonSift on the PC and show up here.";

    public const string EmptyHeading = "No photos in this album";

    public const string EmptyText = "Select photos in Photos and choose Add to album. A photo whose file cannot be found now is kept in the album and shown again when the file is back.";

    public const string EmptyTextViewing = "Photos are added in NeonSift on the PC. A photo whose file cannot be found now is shown again when the file is back.";

    public const string NewAlbum = "New album";

    public const string MakeButton = "Make album";

    public const string RenameButton = "Rename";

    public const string AddButton = "Add";

    public const string NameLabel = "Name";

    /// <summary>Over the list of albums in the question which album to add to.</summary>
    public const string ExistingLabel = "An album you have";

    /// <summary>Over the box for a new album's name: after the list, or alone when there are no albums.</summary>
    public static string NewLabel(bool afterOthers) => afterOthers ? "Or a new album" : "A new album";

    public const string FilesStay = "The photos' files stay where they are.";

    public const string Adding = "Adding…";

    public const string TakingOut = "Taking out…";

    public const string NotAnswering = "The engine is not answering. Try again.";

    public static string Failed(string log) => $"That did not work. {log}";

    public const string AddFailed = "The photos could not be added to the album.";

    public const string TakeOutFailed = "The photos could not be taken out of the album.";

    public const string DeleteFailed = "The album could not be deleted.";

    /// <summary>A failure, with what to do: try again when the engine may answer next time, or look in the log.</summary>
    public static string Failure(string what, string? log) => log is null ? $"{what} Try again." : $"{what} {log}";

    /// <summary>How many albums there are, beside the heading; nothing when there are none.</summary>
    public static string Count(int albums) => albums switch
    {
        0 => "",
        1 => "1 album",
        _ => string.Create(CultureInfo.CurrentCulture, $"{albums:N0} albums"),
    };

    public static string Made(string name) => $"Made the album “{name}”. Select photos in Photos and choose Add to album.";

    public static string RenameHeading(string name) => $"Rename “{name}”";

    public static string Renamed(string was, string now) => $"Renamed “{was}” to “{now}”.";

    /// <summary>
    /// Whether the question which album can be answered: an album is chosen, or a name is
    /// typed. They exclude each other on the screen: choosing empties the name, typing lets go of the album.
    /// </summary>
    public static bool CanAdd(bool albumChosen, string? typed) => albumChosen || !string.IsNullOrWhiteSpace(typed);

    public const string NamePlaceholder = "Name of the album";

    public const string Gone = "That album is no longer there. It may have been deleted.";

    /// <summary>The heading over an open album's photos: its name, and what of it is shown when that is not all.</summary>
    public static string Heading(string album, SearchQuery query, IReadOnlyList<RootInfo> roots)
    {
        var inside = LibraryText.Heading(query, roots);
        return inside == LibraryText.AllPhotos ? album : $"{album}: {inside}";
    }

    /// <summary>
    /// What <see cref="LibraryText.Note"/> says, as it is said in an open album: an album with
    /// no photos is not a library with no folders, and sends nobody to Settings.
    /// </summary>
    /// <param name="note">What would be said of the same list outside an album.</param>
    /// <param name="query">What is shown, without the album.</param>
    /// <param name="count">How many photos the list holds.</param>
    /// <param name="searched">Whether the list is what a search found.</param>
    /// <param name="viewing">On a phone or in a browser, where nothing can be added.</param>
    public static GridNote Note(GridNote note, SearchQuery query, long count, bool searched, bool viewing = false)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(query);
        if (count > 0 || searched || note.OffersClearing)
        {
            return note;
        }

        return query.Narrowed == PhotoFilter.None
            ? note with { Heading = EmptyHeading, Text = viewing ? EmptyTextViewing : EmptyText, Lead = null }
            : note with { Heading = "No photos here", Text = "This album holds no photos from this drive or folder.", Lead = null };
    }

    /// <summary>The heading of the question which album to add to.</summary>
    public static string AddHeading(int photos) => photos == 1
        ? "Add 1 photo to an album"
        : string.Create(CultureInfo.CurrentCulture, $"Add {photos:N0} photos to an album");

    /// <summary>What a screen reader says for an album in the list, and what its tile says under the name.</summary>
    public static string Label(AlbumInfo album)
    {
        ArgumentNullException.ThrowIfNull(album);
        return $"{album.Name}, {LibraryText.Photos(album.Photos)}";
    }

    /// <summary>What is wrong with a name before the engine is asked, or null. The engine has the last word (<see cref="Refusal"/>).</summary>
    public static string? NameProblem(string? name)
    {
        var clean = (name ?? string.Empty).Trim();
        return clean.Length == 0 ? "Give the album a name."
            : clean.Length > AlbumInfo.MaxNameLength ? string.Create(CultureInfo.CurrentCulture, $"A name can be up to {AlbumInfo.MaxNameLength} characters. This one has {clean.Length}.")
            : clean.Any(char.IsControl) ? "A name cannot have line breaks or tabs in it."
            : null;
    }

    /// <summary>What to say when the engine would not make or rename an album.</summary>
    public static string Refusal(NeonSiftApiException refused, string name)
    {
        ArgumentNullException.ThrowIfNull(refused);
        return refused.Error.Code switch
        {
            "name_taken" => $"There is already an album called “{(name ?? string.Empty).Trim()}”. Choose another name.",
            _ => refused.Error.Message,
        };
    }

    public static string DeleteHeading(AlbumInfo album)
    {
        ArgumentNullException.ThrowIfNull(album);
        return $"Delete the album “{album.Name}”?";
    }

    /// <summary>The second step of deleting: what goes and, above all, what stays.</summary>
    public static string DeleteText(AlbumInfo album)
    {
        ArgumentNullException.ThrowIfNull(album);
        return album.Photos switch
        {
            0 => "Only the album is deleted. No photo and no file is touched.",
            1 => "Only the album is deleted. Its photo stays in your library, and its file stays where it is.",
            _ => string.Create(CultureInfo.CurrentCulture, $"Only the album is deleted. Its {album.Photos:N0} photos stay in your library, and their files stay where they are."),
        };
    }

    public const string DeleteButton = "Delete album";

    public static string Deleted(string name) => $"The album “{name}” was deleted. Its photos are still in your library.";

    /// <summary>What happened when photos were put in an album.</summary>
    public static string Added(AlbumChange change, string name)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.AlbumGone)
        {
            return Gone;
        }

        var said = change.Changed switch
        {
            0 when change.Unchanged > 0 => change.Unchanged == 1 ? $"That photo is already in “{name}”." : $"Those photos are already in “{name}”.",
            0 => $"Nothing was added to “{name}”.",
            1 => $"Added 1 photo to “{name}”.",
            _ => string.Create(CultureInfo.CurrentCulture, $"Added {change.Changed:N0} photos to “{name}”."),
        };

        if (change.Changed > 0 && change.Unchanged > 0)
        {
            said += change.Unchanged == 1 ? " 1 was already in it." : string.Create(CultureInfo.CurrentCulture, $" {change.Unchanged:N0} were already in it.");
        }

        return said + NotFound(change);
    }

    /// <summary>What happened when photos were taken out of an album.</summary>
    public static string Removed(AlbumChange change, string name)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.AlbumGone)
        {
            return Gone;
        }

        var said = change.Changed switch
        {
            0 => $"Nothing was taken out of “{name}”.",
            1 => $"Took 1 photo out of “{name}”. It is still in your library.",
            _ => string.Create(CultureInfo.CurrentCulture, $"Took {change.Changed:N0} photos out of “{name}”. They are still in your library."),
        };

        return said + NotFound(change);
    }

    private static string NotFound(AlbumChange change) => change.NotFound switch
    {
        0 => "",
        1 => " 1 is no longer in the library.",
        _ => string.Create(CultureInfo.CurrentCulture, $" {change.NotFound:N0} are no longer in the library."),
    };

    /// <summary>The command, for one photo or several.</summary>
    public static string RemoveCommand(int photos) => photos > 1
        ? string.Create(CultureInfo.CurrentCulture, $"Take {photos:N0} photos out of this album")
        : "Take out of this album";
}

/// <summary>What putting photos in an album, or taking them out, came to over all the requests it took.</summary>
/// <param name="Changed">Photos put in, or taken out.</param>
/// <param name="Unchanged">Photos that were in it already, or were not in it.</param>
/// <param name="NotFound">Photos the library no longer holds.</param>
/// <param name="Album">The album as it is now, or null when it is gone.</param>
public sealed record AlbumChange(int Changed, int Unchanged, int NotFound, AlbumInfo? Album)
{
    public bool AlbumGone => Album is null;
}
