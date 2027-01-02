namespace NeonSift.UI.Services;

/// <summary>What the person at the computer said to the question about the map's pictures, for as long as this window is open.</summary>
public sealed class MapAnswer
{
    /// <summary>"Not now": the question is not asked again by itself. A line over the map leads to it.</summary>
    public bool NotNow { get; set; }
}
