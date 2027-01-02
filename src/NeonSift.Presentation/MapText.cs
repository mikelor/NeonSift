using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// What the apps say about turning the map on. It is said before the yes, and what the yes was
/// given to is noted by the engine (<c>MapConsent.TermsShown</c>): change what is sent or to
/// whom, here, and that changes too.
/// </summary>
public static class MapText
{
    public const string Question = "Show your photos on a map?";

    /// <summary>What is sent, and to whom. Names the server, so that a yes is to that one.</summary>
    public static string WhatIsSent(MapSetup map) =>
        $"The map's pictures come from {Whose(map)}, fetched as you look around. It sees your computer's internet address, " +
        "the name NeonSift with a link to its project page, and which parts of the map are asked for, so roughly where you " +
        "look, and close up which street. Going to where a photo was taken asks for the map around that place. Your photos, their " +
        "exact positions and their number are never sent.";

    /// <summary>Said where another server is chosen.</summary>
    public const string AnotherServer =
        "For when OpenStreetMap's server turns NeonSift away, or you run one of your own. The address holds {z}, {x} and {y}, " +
        "as in https://tiles.example.com/{z}/{x}/{y}.png. If that server asks for a credit of its own, give it too; without one the " +
        "map shows OpenStreetMap's. Paired devices are told the server's name, and not the rest of its address. NeonSift never changes it by itself. The map is turned off and its " +
        "kept pictures are deleted, and you are asked again about the new server.";

    /// <summary>The phone and browsers ask the computer, so a look from there is a request from here.</summary>
    public const string Devices = "Paired devices get the map from this computer, so what they look at is asked for from here too.";

    public const string TurnOff = "You can turn the map off again at any time. The pictures kept on this computer are then deleted.";

    public const string Yes = "Turn on the map";

    public const string No = "Not now";

    /// <summary>Said where the map is looked at and cannot be turned on: a phone, or a browser on another device. It goes by itself once they are on.</summary>
    public const string OffElsewhere =
        "The map's pictures are off. To turn them on, open NeonSift on the computer and choose Map. Your photos are in their places.";

    /// <summary>When whether the map is on cannot be had, and the photos can: a map without pictures or a question needs a reason.</summary>
    public const string SetupUnknown =
        "NeonSift could not find out whether the map's pictures are on. It keeps trying. Your photos are in their places.";

    public const string NoAnswerHeading = "The engine is not answering";

    /// <summary>When the groups cannot be had: what is on the map is from before.</summary>
    public const string NoAnswerText = "The photos on the map may be out of date. NeonSift keeps trying.";

    /// <summary>Why pictures are missing, for a line over the map; null when there is nothing to say.</summary>
    /// <param name="missing">
    /// Whether any in view are. The engine names a trouble until the map's server answers again, and it is not
    /// asked while every picture looked at is one that was kept.
    /// </param>
    public static string? Trouble(MapSetup map, bool missing)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map switch
        {
            { IsOn: false } or { Problem: null } => null,
            _ when !missing => null,
            { Problem: MapProblem.Refused } => $"Right now there are no pictures of the map from {Whose(map)}. It is not giving them out. Your photos are still in their places.",
            _ => $"There is no answer from {Whose(map)}, so parts of the map may be missing. Your photos are still in their places.",
        };
    }

    /// <summary>The line over a map without pictures, once the question was answered with "Not now".</summary>
    public const string Off = "The map's pictures are off. Your photos are in their places.";

    /// <summary>The map itself, to a screen reader.</summary>
    public const string Aloud = "Map of your photos. The arrow keys move it, plus and minus zoom, and Tab goes to the photos on it.";

    /// <summary>The menu of what can be done with the map.</summary>
    public const string Options = "Map options";

    public const string TurnOnCommand = "Turn on the map's pictures…";

    public const string GroupGone = "Those photos are no longer there. The map is being brought up to date.";

    public const string GroupNotOpened = "Those photos could not be opened. Try again.";

    /// <summary>Beside the count over the strip: that a photo there is chosen twice is not seen from looking at it.</summary>
    public const string StripHint = "Choose a photo to see where it was taken. Choose it again to open it.";

    public const string StripName = "Photos of this group";

    public const string StripCloser = "Zoom in on these";

    public const string StripClose = "Close";

    public const string StripCloseAloud = "Close the photos of this group";

    /// <summary>Over the strip: how many photos are in it.</summary>
    public static string Here(int count) => $"{LibraryText.Photos(count)} here";

    /// <summary>Over the strip while it follows the map.</summary>
    public static string InView(int count) => count == 0 ? "No photos in view" : $"{LibraryText.Photos(count)} in view";

    /// <summary>The switch that keeps the strip filled with the photos in view.</summary>
    public const string Follow = "Photos in view";

    public const string FollowHint = "Keep the photos in view in a strip under the map, as you move it";

    public const string FollowName = "Photos in view";

    public const string FollowCloseAloud = "Close the photos in view";

    public const string InViewNotListed = "The photos in view could not be listed.";

    /// <summary>
    /// Opens the photos of a group, or those in view, as the grid. Not "Open in Photos": on Windows that is an
    /// app of Microsoft's.
    /// </summary>
    public const string ShowInGrid = "Show in a grid";

    public const string BackToMap = "Back to the map";

    /// <summary>Over the grid of a group's photos.</summary>
    public static string GridHeading(MapGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return $"Photos near {Where(group.Latitude, group.Longitude)}";
    }

    /// <summary>Over the grid of the photos that were in view.</summary>
    public const string GridOfView = "Photos in view on the map";

    public const string GridEmptyHeading = "These photos are no longer here";

    public const string GridEmptyText = "They left the library, or no longer match the map's filters. The map shows the ones there are.";

    /// <summary>From an open photo to the map around it.</summary>
    public const string Near = "Photos near here";

    public const string NearHint = "See on the map where this photo was taken, with your other photos around it";

    /// <summary>Over the map that was come to that way.</summary>
    public static string TakenHere(AssetInfo photo)
    {
        ArgumentNullException.ThrowIfNull(photo);
        return $"The ring is where {photo.FileName} was taken.";
    }

    public const string TurnOffCommand = "Turn off the map's pictures";

    public const string ServerCommand = "Choose another map server…";

    public const string ServerHeading = "Choose another map server";

    public const string ServerAddress = "Address";

    public const string ServerCredit = "Credit it asks for, if any";

    public const string ServerUse = "Use this server";

    public const string ServerBack = "Use OpenStreetMap's";

    public const string NoAddress = "Type the server's address first.";

    public const string NotAnswering = "The engine is not answering, so nothing was changed. Try again in a moment.";

    /// <summary>How a marker is named, for a screen reader and the mouse resting on it.</summary>
    public static string Marker(MapGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return $"{LibraryText.Photos(group.Count)} near {Where(group.Latitude, group.Longitude)}";
    }

    private static string Where(double latitude, double longitude) => string.Create(
        CultureInfo.CurrentCulture, $"{Math.Abs(latitude):F2}° {(latitude < 0 ? "south" : "north")}, {Math.Abs(longitude):F2}° {(longitude < 0 ? "west" : "east")}");

    /// <summary>On the stack in a web, which stands for the photos there is no place for.</summary>
    public static string More(int more) => $"+{Short(more)}";

    /// <summary>The same for a screen reader and the mouse resting on it: how many it stands for, and what choosing it opens.</summary>
    public static string MoreAloud(int more, int all) =>
        string.Create(CultureInfo.CurrentCulture, $"{more:N0} more photos. Open all {all:N0} photos.");

    /// <summary>A count in the room a marker has: 950, 1.2K, 36K, 1.5M. Rounded down, so that it never says more than there are.</summary>
    public static string Short(int count)
    {
        var culture = CultureInfo.CurrentCulture;
        return count switch
        {
            < 1000 => count.ToString(culture),
            < 10_000 => (count / 100 / 10.0).ToString("0.#", culture) + "K",
            < 1_000_000 => (count / 1000).ToString(culture) + "K",
            _ => (count / 100_000 / 10.0).ToString("0.#", culture) + "M",
        };
    }

    /// <summary>
    /// What is said over the map: how many photos are on it, how many have no position and so are on
    /// none, and that a search shows no more than its closest. In place of markers when there are none, why.
    /// </summary>
    public static GridNote Note(SearchQuery query, MapGroups groups, SearchResponse? found)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(groups);
        var culture = CultureInfo.CurrentCulture;
        var all = groups.Placed + groups.Unplaced;
        if (all == 0)
        {
            return LibraryText.Note(query, 0, found);
        }

        // A search that could only go by names says so, here as in the grid.
        var byName = found?.NotDescribed is null ? "" : " What is in the pictures was not searched: Settings, Engine shows what that needs.";
        var most = found?.Hits.Count >= SearchQuery.TopK ? string.Create(culture, $" A search shows at most {SearchQuery.TopK:N0}.") : "";
        if (groups.Placed == 0)
        {
            return new GridNote(
                (all == 1 ? "1 photo, with no position." : string.Create(culture, $"{all:N0} photos, none with a position.")) + most + byName,
                all == 1 ? "This photo is not on the map" : "None of these photos is on the map",
                "A photo is on the map when the camera or phone recorded where it was taken.",
                OffersClearing: query.HasFilters);
        }

        var count = found is null ? $"{LibraryText.Photos(groups.Placed)} on the map." : $"{LibraryText.Photos(groups.Placed)} found, on the map.";
        var without = groups.Unplaced switch
        {
            0 => "",
            1 => " 1 more has no position.",
            var none => string.Create(culture, $" {none:N0} more have no position."),
        };
        return new GridNote(count + without + most + byName);
    }

    private static string Whose(MapSetup map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map.IsOwnServer ? $"the server you chose, {map.Server}" : "OpenStreetMap's server";
    }
}
