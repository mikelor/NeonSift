namespace NeonSift.Contracts;

/// <summary>Whether the engine keeps watch on the watched folders, so that a change in one shows by itself within seconds.</summary>
/// <param name="IsOn">Whether it does.</param>
/// <param name="IsOffBySetting">
/// Whether whoever starts the engine turned it off (<c>Engine:LiveFolders</c>). The person's own choice then
/// waits until that is gone, and the scans every few minutes are off too.
/// </param>
/// <param name="ScanEveryMinutes">Minutes between the scans of every connected folder, watched or not; 0 for none. Null from an engine that does not say.</param>
public sealed record FolderWatching(bool IsOn, bool IsOffBySetting = false, double? ScanEveryMinutes = null);
