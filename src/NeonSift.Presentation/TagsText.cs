using System.Globalization;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>What is said about tags: on a photo, on a selection, and where they are renamed and removed.</summary>
public static class TagsText
{
    /// <summary>The command, on a button.</summary>
    public const string Command = "Tags";

    /// <summary>The command in a menu, where it opens a question.</summary>
    public const string MenuCommand = "Tags…";

    public const string CommandHint = "See the tags on the selected photos, add one or take one off";

    public const string CommandHintOne = "See this photo's tags, add one or take one off";

    public const string AddLabel = "Add a tag";

    public const string Placeholder = "A word of your own: a person, a place, a thing";

    public const string AddButton = "Add";

    public const string Done = "Done";

    public const string FilesStay = "Tags are kept in NeonSift. Nothing is written to the photos' files.";

    public const string Working = "One moment…";

    public const string NotAnswering = "The engine is not answering. Try again.";

    public static string Failed(string log) => $"That did not work. {log}";

    public const string ListFailed = "The tags could not be listed.";

    public const string Gone = "That tag is no longer there. It is removed when it is on no photo.";

    /// <summary>The most tags offered while a name is typed.</summary>
    public const int MostSuggested = 8;

    /// <summary>The heading of the question: whose tags these are.</summary>
    public static string Heading(int photos) => photos == 1
        ? "Tags on this photo"
        : string.Create(CultureInfo.CurrentCulture, $"Tags on {photos:N0} photos");

    public static string NoneOn(int photos) => photos == 1 ? "This photo has no tags yet." : "None of these photos has a tag yet.";

    /// <summary>A tag as the question lists it: with how many of the photos it is on, when there are several.</summary>
    public static string On(TagInfo tag, int photos)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return photos <= 1 ? tag.Name
            : tag.Photos >= photos ? string.Create(CultureInfo.CurrentCulture, $"{tag.Name}, on all {photos:N0}")
            : string.Create(CultureInfo.CurrentCulture, $"{tag.Name}, on {tag.Photos:N0} of {photos:N0}");
    }

    /// <summary>What the button that takes a tag off is called.</summary>
    public static string TakeOff(TagInfo tag, int photos)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return photos <= 1 ? $"Take “{tag.Name}” off this photo" : $"Take “{tag.Name}” off these photos";
    }

    /// <summary>
    /// The tags to offer while a name is typed: those whose name holds what is typed, the ones
    /// that begin with it first, and not the ones every photo has already. With nothing typed,
    /// the tags most used.
    /// </summary>
    /// <param name="all">Every tag there is.</param>
    /// <param name="on">The tags on the photos, each with how many of them it is on.</param>
    /// <param name="typed">What is in the box.</param>
    /// <param name="photos">How many photos the question is about.</param>
    public static IReadOnlyList<string> Suggestions(IReadOnlyList<TagInfo> all, IReadOnlyList<TagInfo> on, string? typed, int photos)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(on);
        var text = (typed ?? string.Empty).Trim();
        var onAll = on.Where(tag => tag.Photos >= photos).Select(tag => tag.TagId).ToHashSet();
        var offered = all.Where(tag => !onAll.Contains(tag.TagId) && tag.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase));
        offered = text.Length == 0
            ? offered.OrderByDescending(tag => tag.Photos).ThenBy(tag => tag.Name, StringComparer.CurrentCultureIgnoreCase)
            : offered.OrderByDescending(tag => tag.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase)).ThenBy(tag => tag.Name, StringComparer.CurrentCultureIgnoreCase);
        return [.. offered.Take(MostSuggested).Select(tag => tag.Name)];
    }

    /// <summary>
    /// Whether the photos on screen may be other photos now that tags changed: those of a
    /// chosen tag, and what words found, since a search by words also finds a tag by its name
    /// (a photo found by a tag that was just taken off it, or renamed, is no longer found).
    /// Photos found by their likeness to another are the same whatever their tags.
    /// </summary>
    /// <param name="found">Whether what is shown is what a search found.</param>
    public static bool Stale(SearchQuery shown, bool found)
    {
        ArgumentNullException.ThrowIfNull(shown);
        return shown.Filter.Tags.Count > 0 || (found && !string.IsNullOrWhiteSpace(shown.Text));
    }

    /// <summary>What is wrong with a name before the engine is asked, or null. The engine has the last word (<see cref="Refusal"/>).</summary>
    public static string? NameProblem(string? name)
    {
        var clean = (name ?? string.Empty).Trim();
        return clean.Length == 0 ? "Type a tag first."
            : clean.Length > TagInfo.MaxNameLength ? string.Create(CultureInfo.CurrentCulture, $"A tag can be up to {TagInfo.MaxNameLength} characters. This one has {clean.Length}.")
            : clean.Any(char.IsControl) ? "A tag cannot have line breaks or tabs in it."
            : null;
    }

    /// <summary>What to say when the engine would not take a name.</summary>
    public static string Refusal(NeonSiftApiException refused, string name)
    {
        ArgumentNullException.ThrowIfNull(refused);
        return refused.Error.Code switch
        {
            "name_taken" => $"There is already a tag “{(name ?? string.Empty).Trim()}”. Choose another name.",
            _ => refused.Error.Message,
        };
    }

    /// <summary>What happened when a tag was put on photos.</summary>
    public static string Added(TagChange change, string name)
    {
        ArgumentNullException.ThrowIfNull(change);
        var said = change.Changed switch
        {
            0 when change.Unchanged > 0 => change.Unchanged == 1 ? $"That photo already has “{name}”." : $"Those photos already have “{name}”.",
            0 => $"“{name}” was put on nothing.",
            1 => $"Put “{name}” on 1 photo.",
            _ => string.Create(CultureInfo.CurrentCulture, $"Put “{name}” on {change.Changed:N0} photos."),
        };

        if (change.Changed > 0 && change.Unchanged > 0)
        {
            said += change.Unchanged == 1 ? " 1 had it already." : string.Create(CultureInfo.CurrentCulture, $" {change.Unchanged:N0} had it already.");
        }

        return said + NotFound(change);
    }

    /// <summary>What happened when a tag was taken off photos.</summary>
    public static string Removed(TagChange change, string name)
    {
        ArgumentNullException.ThrowIfNull(change);
        var said = change.Changed switch
        {
            0 => $"“{name}” was on none of them.",
            1 => $"Took “{name}” off 1 photo.",
            _ => string.Create(CultureInfo.CurrentCulture, $"Took “{name}” off {change.Changed:N0} photos."),
        };

        return said + (change.Changed > 0 && change.Tag is null ? " It is on no photo now, so the tag is gone." : "") + NotFound(change);
    }

    private static string NotFound(TagChange change) => change.NotFound switch
    {
        0 => "",
        1 => " 1 is no longer in the library.",
        _ => string.Create(CultureInfo.CurrentCulture, $" {change.NotFound:N0} are no longer in the library."),
    };

    // ---- every tag: renaming one and removing one, everywhere ----

    public const string ManageCommand = "Rename or remove tags…";

    public const string ManageHeading = "Your tags";

    public const string ManageNone = "No tags yet. Open a photo, or select some, and choose Tags.";

    public const string ManageText = "A tag renamed or removed here is renamed or removed on every photo that has it.";

    public const string RenameButton = "Rename";

    public const string SaveButton = "Save";

    public const string KeepButton = "Keep";

    public const string RemoveButton = "Remove";

    public const string RemoveEverywhereButton = "Remove tag";

    public const string NameLabel = "New name";

    /// <summary>A tag in the list of every tag: its name and how many photos have it.</summary>
    public static string Row(TagInfo tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return $"{tag.Name}, {LibraryText.Photos(tag.Photos)}";
    }

    public static string RenameOf(TagInfo tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return $"Rename “{tag.Name}”";
    }

    public static string RemoveOf(TagInfo tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return $"Remove “{tag.Name}”";
    }

    public static string Renamed(string was, string now) => $"Renamed “{was}” to “{now}”.";

    /// <summary>The second step of removing a tag everywhere: what goes and what stays.</summary>
    public static string RemoveQuestion(TagInfo tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return tag.Photos switch
        {
            1 => $"Remove “{tag.Name}” from the 1 photo that has it? The photo stays in your library, and its file is not touched.",
            _ => string.Create(CultureInfo.CurrentCulture, $"Remove “{tag.Name}” from all {tag.Photos:N0} photos that have it? The photos stay in your library, and their files are not touched."),
        };
    }

    public static string Deleted(string name) => $"The tag “{name}” was removed. Its photos are still in your library.";

    /// <summary>A photo's tags as one of its facts, or null when it has none.</summary>
    public static string? Fact(AssetDetail? detail) =>
        detail?.Tags is { Count: > 0 } tags ? string.Join(", ", tags.Select(tag => tag.Name)) : null;

    /// <summary>What a phone or a browser says where tags would be changed: they are shown there, and changed on the PC.</summary>
    public const string Viewing = "Tags are added and removed in NeonSift on the PC.";
}

/// <summary>What putting a tag on photos, or taking it off, came to over all the requests it took.</summary>
/// <param name="Changed">Photos it was put on, or taken off.</param>
/// <param name="Unchanged">Photos that had it already, or did not have it.</param>
/// <param name="NotFound">Photos the library no longer holds.</param>
/// <param name="Tag">The tag as it is now, or null when it is on no photo and so is gone.</param>
public sealed record TagChange(int Changed, int Unchanged, int NotFound, TagInfo? Tag);

/// <summary>Putting a tag on photos, taking it off, and asking which tags photos have, in as many requests as it takes.</summary>
public static class TagPhotos
{
    /// <summary>Puts a tag on photos, <see cref="TagPhotosRequest.MaxPhotos"/> to a request. The tag is made if there is none of that name.</summary>
    public static async Task<TagChange> AddAsync(INeonSiftClient client, string name, IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(ids);
        var sum = new TagChange(0, 0, 0, null);
        foreach (var part in ids.Chunk(TagPhotosRequest.MaxPhotos))
        {
            var result = await client.TagAsync(name, part, cancellationToken).ConfigureAwait(true);
            sum = new TagChange(sum.Changed + result.Changed, sum.Unchanged + result.Unchanged, sum.NotFound + result.NotFound, result.Tag ?? sum.Tag);
        }

        return sum;
    }

    /// <summary>Takes a tag off photos. Null when there is no such tag (any more) before anything was taken off.</summary>
    public static async Task<TagChange?> RemoveAsync(INeonSiftClient client, long tagId, IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(ids);
        TagChange? sum = null;
        foreach (var part in ids.Chunk(TagPhotosRequest.MaxPhotos))
        {
            if (await client.UntagAsync(tagId, part, cancellationToken).ConfigureAwait(true) is not { } result)
            {
                return sum is null ? null : sum with { Tag = null };      // gone: with its last photo, or removed meanwhile
            }

            sum = new TagChange((sum?.Changed ?? 0) + result.Changed, (sum?.Unchanged ?? 0) + result.Unchanged, (sum?.NotFound ?? 0) + result.NotFound, result.Tag);
            if (result.Tag is null)
            {
                return sum;     // it was on no other photo
            }
        }

        return sum ?? new TagChange(0, 0, 0, null);
    }

    /// <summary>The tags on some photos, by name, each with how many of those photos it is on.</summary>
    public static async Task<IReadOnlyList<TagInfo>> OfAsync(INeonSiftClient client, IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(ids);
        var sum = new Dictionary<long, TagInfo>();
        foreach (var part in ids.Chunk(TagPhotosRequest.MaxPhotos))
        {
            foreach (var tag in await client.GetTagsOfAsync(part, cancellationToken).ConfigureAwait(true))
            {
                sum[tag.TagId] = sum.TryGetValue(tag.TagId, out var before) ? tag with { Photos = before.Photos + tag.Photos } : tag;
            }
        }

        return [.. sum.Values.OrderBy(tag => tag.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
}
