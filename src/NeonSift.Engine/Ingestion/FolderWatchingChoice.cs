using NeonSift.Engine.Data;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// Whether the person turned folder watching off (#218): a small file in the engine's data folder, there
/// only while it is off. On is how NeonSift comes.
/// </summary>
internal sealed class FolderWatchingChoice
{
    public const string FileName = "folder-watching-off.txt";

    private readonly string _path;
    private volatile bool _isOff;

    public FolderWatchingChoice(CatalogOptions catalog)
    {
        _path = Path.Combine(catalog.DataDirectory, FileName);
        _isOff = File.Exists(_path);
    }

    public bool IsOff => _isOff;

    /// <summary>Written down first: a choice that could not be kept is not made.</summary>
    /// <exception cref="IOException">It could not be written down. Or <see cref="UnauthorizedAccessException"/>.</exception>
    public void Set(bool on)
    {
        if (on)
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, "");
        }

        _isOff = !on;
    }
}
