namespace NeonSift.Presentation;

/// <summary>
/// Whether the strip under the map follows it, as the person last chose: a file in the data folder that is
/// there while it does. The app's own; the engine does not read it.
/// </summary>
public sealed class MapFollowing(string dataDirectory)
{
    public const string FileName = "map-strip-follows.txt";

    /// <summary>How long the map has to be still before the strip is filled anew.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromMilliseconds(250);

    private readonly string _path = Path.Combine(dataDirectory, FileName);

    public bool IsOn => File.Exists(_path);

    /// <exception cref="IOException">It could not be written down.</exception>
    /// <exception cref="UnauthorizedAccessException">It may not be.</exception>
    public void Set(bool on)
    {
        if (on)
        {
            Directory.CreateDirectory(dataDirectory);
            File.WriteAllText(_path, "The strip under the map follows it. Without this file it does not.");
        }
        else
        {
            if (IsOn)
            {
                File.Delete(_path);
            }
        }
    }
}
