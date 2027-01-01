namespace NeonSift.Contracts;

/// <summary>
/// The map's pictures: whether they may be fetched, from where, and whose they are. They come from
/// OpenStreetMap's server, or one the person chose, by way of the engine, and only after the person at the computer has
/// said yes. Every screen that shows the map shows <see cref="Credit"/> on it, as a link to
/// <see cref="CreditUrl"/> where there is one.
/// </summary>
/// <param name="IsOn">Whether the person at the computer has turned the map on. Off, the engine asks nobody for a picture and hands out none.</param>
/// <param name="Server">The name of the server the pictures come from, such as <c>tile.openstreetmap.org</c>.</param>
/// <param name="IsOwnServer">Whether the person chose that server in place of OpenStreetMap's.</param>
/// <param name="Credit">Whose map it is, in the words its license asks for.</param>
/// <param name="CreditUrl">Where the credit leads; null for a credit the person wrote for a server of their choice.</param>
/// <param name="MaxZoom">The closest zoom there are pictures for; 0 is the whole world in one.</param>
/// <param name="Problem">Why pictures are missing now, one of <see cref="MapProblem"/>; null when nothing is known to be wrong.</param>
/// <param name="Address">The whole address of a server the person chose. Only for the owner at the computer: it may hold a key that is theirs.</param>
public sealed record MapSetup(
    bool IsOn,
    string Server,
    bool IsOwnServer,
    string Credit,
    string? CreditUrl,
    int MaxZoom,
    string? Problem = null,
    string? Address = null);

/// <summary>A map server to use in place of OpenStreetMap's.</summary>
/// <param name="Address">
/// Where a picture is, with <c>{z}</c>, <c>{x}</c> and <c>{y}</c> for its zoom and place:
/// <c>https://tiles.example.com/{z}/{x}/{y}.png</c>. HTTPS, or HTTP for a server on the engine's own computer.
/// </param>
/// <param name="Credit">What that server asks to have shown on the map; OpenStreetMap's credit when there is none.</param>
public sealed record MapServerChoice(string Address, string? Credit = null);

/// <summary>The values of <see cref="MapSetup.Problem"/>.</summary>
public static class MapProblem
{
    /// <summary>The map's server could not be reached: no internet access, or the server is down.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>The map's server answered, and not with a picture: it is busy, or it turned NeonSift away.</summary>
    public const string Refused = "refused";
}
