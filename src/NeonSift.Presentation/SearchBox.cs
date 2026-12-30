using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// What the search bar decides, apart from any control: what a pause in typing, Enter or
/// leaving the box sends; when the box takes its words from the search; what ticking one of a
/// list of choices makes the filter; and what choosing a folder makes the search.
/// </summary>
public static class SearchBox
{
    /// <summary>
    /// What to send for the words in the box, or null when there is nothing to send. Words
    /// replace a photo being compared against: a search is one or the other.
    /// </summary>
    /// <param name="shown">The search on screen.</param>
    /// <param name="typed">The words in the box.</param>
    /// <param name="paused">Typing paused, so more may follow; false for Enter and for leaving the box.</param>
    /// <param name="enter">The person pressed Enter: the same search is then run anew.</param>
    public static SearchChange? Typed(SearchQuery shown, string typed, bool paused, bool enter = false)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(typed);
        var same = shown.SimilarTo is null
            ? string.Equals(typed.Trim(), shown.Text.Trim(), StringComparison.Ordinal)
            : string.IsNullOrWhiteSpace(typed);
        if (!same)
        {
            return new SearchChange(shown with { Text = typed, SimilarTo = null }, paused);
        }

        // Nothing new to show, but the stretch of typing ends here.
        return paused ? null : new SearchChange(shown, Again: enter);
    }

    /// <summary>
    /// Whether the box takes its words from a search it is given. It does when someone else
    /// changed what is searched for (Back, find similar, cleared). It does not when only the
    /// filters or the folder changed: the person may be typing ahead of the pause, and a folder
    /// that a scan chose anew must not take the words from under them.
    /// </summary>
    /// <param name="before">The search the bar showed until now.</param>
    /// <param name="now">The search it is given.</param>
    /// <param name="typed">The words in the box.</param>
    public static bool Follows(SearchQuery before, SearchQuery now, string typed)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(typed);
        var words = now.Text.Trim();
        return !string.Equals(typed.Trim(), words, StringComparison.Ordinal)
            && (!string.Equals(before.Text.Trim(), words, StringComparison.Ordinal) || before.SimilarTo?.AssetId != now.SimilarTo?.AssetId);
    }

    /// <summary>
    /// The search once Escape is pressed in the box: the words go, and the photo being compared
    /// with. The filters stay. They are set apart from the box, each with its own way off, and
    /// a key pressed in the box must not take away what was chosen elsewhere.
    /// </summary>
    public static SearchQuery Escaped(SearchQuery shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        return shown with { Text = string.Empty, SimilarTo = null };
    }

    /// <summary>
    /// What is chosen of a list once one of it is ticked or unticked. Always in the order of
    /// the list, so that the same things chosen are the same filter whatever order they were
    /// ticked in.
    /// </summary>
    public static T[] Ticked<T>(IReadOnlyList<T> offered, IReadOnlyList<T> chosen, T value, bool on)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(offered);
        ArgumentNullException.ThrowIfNull(chosen);
        return offered.Where(other => other.Equals(value) ? on : chosen.Contains(other)).Distinct().ToArray();
    }

    /// <summary>
    /// The search once a folder is chosen in the tree: the folder is its place, and its words
    /// and other filters stay. Null when the search is in that place already, so that the tree
    /// following a search does not start another.
    /// </summary>
    public static SearchQuery? InFolder(SearchQuery shown, PhotoFilter folder)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(folder);
        return IsSamePlace(folder, shown.Filter) ? null : shown with { Filter = shown.Filter with { Volumes = folder.Volumes, Folder = folder.Folder } };
    }

    /// <summary>
    /// Whether a screen that takes up a search has its tree start on "All photos". It does when
    /// the search is everywhere. A search in a folder or on a drive must not: choosing "All
    /// photos" there would be the person leaving the place, and the search taken up after an
    /// engine started again would lose it. The tree goes to the place once the folders are listed.
    /// </summary>
    public static bool OpensOnAllPhotos(SearchQuery taken) => InFolder(taken, PhotoFilter.None) is null;

    /// <summary>Whether two filters narrow to the same drives and folder, whatever else they narrow by.</summary>
    public static bool IsSamePlace(PhotoFilter one, PhotoFilter other)
    {
        ArgumentNullException.ThrowIfNull(one);
        ArgumentNullException.ThrowIfNull(other);
        return one.Volumes.SequenceEqual(other.Volumes) && string.Equals(one.Folder ?? "", other.Folder ?? "", StringComparison.Ordinal);
    }
}
