using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>What a search says about itself, and every way it can come to nothing, in one place for every screen.</summary>
public static class SearchText
{
    public static string Searching(SearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return $"Searching for {query.Describe()}…";
    }

    /// <summary>
    /// "12 photos found among 30,000, closest first, in 45 ms", and after it how many of them
    /// a name found. When only names could be searched, that is what it says.
    /// </summary>
    public static string Summary(SearchResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var culture = CultureInfo.CurrentCulture;
        if (response.NotDescribed is not null)
        {
            return (response.Hits.Count == 1
                ? $"1 photo found by name, in {Elapsed(response)}."
                : string.Create(culture, $"{response.Hits.Count:N0} photos found by name, in {Elapsed(response)}."))
                + Exact(response) + " What is in the pictures was not searched: Settings, Engine shows what that needs.";
        }

        return Described(response) + ByName(response);
    }

    /// <summary>Beside what was found, once <see cref="SearchCatchUp"/> offers to look again.</summary>
    public const string MoreReady = "More photos can be searched now.";

    public const string SearchAgain = "Search again";

    /// <summary>The photo a name found, as the grid marks it.</summary>
    public static PhotoMark FoundByName { get; } = new(
        "named", "By name", "Found by a name: the file's or its folder's, the camera's or the lens's, a tag on it or an album it is in.");

    // How many of the photos a name found, and what that name is a name of when it is all of one.
    private static string ByName(SearchResponse response) => response.Named switch
    {
        0 => "",
        _ when response.Named == response.Hits.Count => (response.Named == 1 ? ". It was found by name." : ". All were found by name.") + Exact(response),
        1 => ". 1 was found by name." + Exact(response),
        _ => string.Create(CultureInfo.CurrentCulture, $". {response.Named:N0} were found by name.") + Exact(response),
    };

    private static string Exact(SearchResponse response)
    {
        var kinds = (response.Names ?? []).Select(name => name.Kind == SearchName.Album ? "an album" : "a tag").Distinct().ToArray();
        return kinds.Length == 0 ? "" : $" “{response.Names![0].Name}” is {string.Join(" and ", kinds)}; its photos come first.";
    }

    private static string Described(SearchResponse response)
    {
        var culture = CultureInfo.CurrentCulture;
        return response.Hits.Count == 1
            ? string.Create(culture, $"1 photo found among {response.Searched:N0}, in {Elapsed(response)}")
            : response.Hits.Count >= SearchQuery.TopK
                ? string.Create(culture, $"The {response.Hits.Count:N0} closest of {response.Searched:N0} photos, closest first, in {Elapsed(response)}")
                : string.Create(culture, $"{response.Hits.Count:N0} photos found among {response.Searched:N0}, closest first, in {Elapsed(response)}");
    }

    public static string Elapsed(SearchResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var culture = CultureInfo.CurrentCulture;
        return response.ElapsedMs < 1000
            ? string.Create(culture, $"{Math.Max(1, response.ElapsedMs):N0} ms")
            : string.Create(culture, $"{response.ElapsedMs / 1000:N1} s");
    }

    public static string NothingFound(SearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return $"Nothing found for {query.Describe()}";
    }

    /// <summary>What to do about a search that found nothing.</summary>
    public static string NothingFoundAdvice(SearchQuery query, SearchResponse response)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(response);
        var culture = CultureInfo.CurrentCulture;
        return response.Searched == 0
            ? "No photos are ready to search yet. They become searchable a little after they appear in the grid; the strip at the bottom shows how far that has got."
            : query.HasFilters
                ? string.Create(culture, $"None of the {response.Searched:N0} searchable photos matches within the filters above.")
                : string.Create(culture, $"None of the {response.Searched:N0} searchable photos is close enough. Try describing what is in the picture: things, places, colors, weather.");
    }

    /// <summary>Whether taking the filters off could find something.</summary>
    public static bool OffersClearingFilters(SearchQuery query, SearchResponse response)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(response);
        return query.HasFilters && response.Searched > 0;
    }

    /// <summary>The heading over the engine's own words for why it would not search.</summary>
    public static string RefusalHeading(ApiError refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal.Code switch
        {
            "search_unavailable" => "Search is not ready",
            "not_searchable" => "This photo cannot be compared yet",
            "asset_not_found" => "That photo is no longer in the catalog",
            _ => "This search could not be run",
        };
    }

    /// <summary>What the engine said, with what still works when it is the search model that is missing.</summary>
    public static string RefusalText(ApiError refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal.Code == "search_unavailable"
            ? $"{refusal.Message} Filters and folders work without it. Settings, Engine shows what search needs."
            : refusal.Message;
    }

    /// <summary>Where a refusal can be mended: the Engine part, when search has no model to work with.</summary>
    public static GridLead? RefusalLead(ApiError refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal.Code == "search_unavailable" ? new GridLead("See what the engine needs", SettingsPart.Engine) : null;
    }

    /// <summary>What a list narrowed by filters says when nothing gets through them.</summary>
    public static string NoneMatch(PhotoFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return "Nothing in your library gets through all of the filters above."
            + (filter.CapturedFrom is null && filter.CapturedTo is null ? null : " Photos with no date recorded are left out while dates are chosen.");
    }
}
