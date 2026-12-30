using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>A folder the filter can be moved to.</summary>
/// <param name="Folder">Relative to the volume; null for the whole of it.</param>
/// <param name="Label">What the list shows, indented by how deep it is.</param>
public sealed record FolderStep(Guid VolumeId, string? Folder, string Label)
{
    /// <summary>Names the step in the list; no volume id holds the separator.</summary>
    public string Key => $"{VolumeId:D}|{Folder}";
}

/// <summary>
/// The folders offered from where the filter stands: the watched folders to begin with, then
/// the way back up from the chosen folder and what is directly inside it. A library can have
/// thousands of folders, so they are walked and never listed whole.
/// </summary>
public static class FolderSteps
{
    /// <param name="inside">The folders directly inside the chosen one, by name.</param>
    public static IReadOnlyList<FolderStep> From(
        PhotoFilter filter, IReadOnlyList<RootInfo> roots, IReadOnlyList<string> inside)
    {
        if (filter.Volumes is not [var volume])
        {
            return [.. roots.Where(root => filter.Volumes.Count == 0 || filter.Volumes.Contains(root.VolumeId)).Select(root => Watched(root, everyVolume: true))];
        }

        var onVolume = roots.Where(root => root.VolumeId == volume).ToList();
        var steps = new List<FolderStep>();
        if (filter.Folder is { } folder)
        {
            // From the outermost watched folder that holds it, down to it. A bookmark can name
            // one that is no longer watched; it is then shown by itself.
            var top = onVolume.Where(root => Holds(root.RelativePath, folder)).MinBy(root => root.RelativePath.Length)?.RelativePath ?? folder;
            for (var end = top.Length == 0 ? NextEnd(folder, 0) : top.Length; end > 0; end = NextEnd(folder, end + 1))
            {
                steps.Add(new FolderStep(volume, folder[..end], Indent(steps.Count) + FilterText.Leaf(folder[..end])));
            }
        }
        else if (!onVolume.Exists(root => root.RelativePath.Length == 0))
        {
            return [.. onVolume.Select(root => Watched(root, everyVolume: false))];
        }

        var depth = steps.Count;
        steps.AddRange(inside.Select(name => new FolderStep(
            volume, filter.Folder is null ? name : $"{filter.Folder}\\{name}", Indent(depth) + name)));
        return steps;
    }

    /// <summary>Whether the folders inside the chosen place are needed to draw the list.</summary>
    public static bool NeedsInside(PhotoFilter filter, IReadOnlyList<RootInfo> roots) =>
        filter.Volumes is [var volume] && (filter.Folder is not null || roots.Any(root => root.VolumeId == volume && root.RelativePath.Length == 0));

    private static FolderStep Watched(RootInfo root, bool everyVolume)
    {
        var volume = root.VolumeLabel.Length == 0 ? "Unnamed volume" : root.VolumeLabel;
        return root.RelativePath.Length == 0
            ? new FolderStep(root.VolumeId, null, $"All of {volume}")
            : new FolderStep(root.VolumeId, root.RelativePath, everyVolume ? $"{root.RelativePath} ({volume})" : root.RelativePath);
    }

    private static bool Holds(string root, string folder) =>
        root.Length == 0 || folder == root || folder.StartsWith(root + '\\', StringComparison.Ordinal);

    /// <summary>Where the part of the path that begins at a position ends; 0 when nothing begins there.</summary>
    private static int NextEnd(string folder, int start)
    {
        if (start >= folder.Length)
        {
            return 0;
        }

        var slash = folder.IndexOf('\\', start);
        return slash < 0 ? folder.Length : slash;
    }

    // Spaces at the start of an option are dropped by the browser; these are not.
    private static string Indent(int depth) => new('\u2003', depth);
}
