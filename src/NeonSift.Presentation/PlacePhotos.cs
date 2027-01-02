namespace NeonSift.Presentation;

/// <summary>Photos of the map that are shown as the grid: those of a group, or those that were in view.</summary>
/// <param name="Heading">What is over them.</param>
/// <param name="Query">The search the map had, which they are of.</param>
/// <param name="OpenAsync">Lists them: as the grid opens, and again when it is come back to.</param>
public sealed record PlacePhotos(string Heading, SearchQuery Query, Func<CancellationToken, Task<PhotoPages>> OpenAsync)
{
    /// <summary>What is said over them. With none left it is not "No photos yet": the library may be full of others.</summary>
    public static GridNote Note(long count) =>
        count > 0 ? new GridNote(LibraryText.Photos(count)) : new GridNote("", MapText.GridEmptyHeading, MapText.GridEmptyText);
}
