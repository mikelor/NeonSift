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
        "look, and close up which street. Your photos, their places and their number are never sent.";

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

    /// <summary>Said where the map is looked at and cannot be turned on: a phone, or a browser on another device.</summary>
    public const string OffElsewhere = "The map is off. It is turned on in NeonSift on the computer.";

    /// <summary>Why pictures are missing, for a line over the map; null when there is nothing to say.</summary>
    public static string? Trouble(MapSetup map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map switch
        {
            { IsOn: false } => null,
            { Problem: null } => null,
            { Problem: MapProblem.Refused } => $"The map has no pictures from {Whose(map)} right now: it is not giving them out. Your photos are still in their places.",
            _ => $"There is no answer from {Whose(map)}, so parts of the map may be missing. Your photos are still in their places.",
        };
    }

    private static string Whose(MapSetup map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map.IsOwnServer ? $"the server you chose, {map.Server}" : "OpenStreetMap's server";
    }
}
