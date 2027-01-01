namespace NeonSift.Presentation;

/// <summary>What choosing a group on the map comes to.</summary>
public enum MapChosen
{
    Open,

    Close,

    /// <summary>It was the second click of a double click: it would close what the first opened.</summary>
    Nothing,
}

/// <summary>What a click, a tap or Enter on a group does, and on a photo in the strip.</summary>
public sealed class MapChoice(TimeProvider time)
{
    /// <summary>Two within this are one: as long as Windows gives a double click, unless the person changed that.</summary>
    public static readonly TimeSpan Twice = TimeSpan.FromMilliseconds(500);

    private (string Id, long At)? _last;

    /// <param name="group">The one chosen (<see cref="Contracts.MapGroup.Id"/>).</param>
    /// <param name="open">The one that is open now, as a web or in the strip; null for none.</param>
    public MapChosen Choose(string group, string? open)
    {
        var twice = _last is var (id, at) && id == group && time.GetElapsedTime(at) < Twice;
        _last = (group, time.GetTimestamp());
        return twice ? MapChosen.Nothing : group == open ? MapChosen.Close : MapChosen.Open;
    }

    /// <summary>In the strip the first choice of a photo points out its place on the map, and the next one opens it.</summary>
    /// <param name="photo">Its place in the strip.</param>
    /// <param name="pointedOut">The place of the one pointed out now; null for none.</param>
    public static bool Opens(int photo, int? pointedOut) => photo == pointedOut;
}
