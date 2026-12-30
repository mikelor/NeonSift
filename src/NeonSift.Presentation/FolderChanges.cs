namespace NeonSift.Presentation;

/// <summary>
/// What to change in a list of folders that is on screen so that it becomes the list as it is
/// now, touching nothing that stays: a folder that stays keeps what is open and selected inside it.
/// </summary>
public static class FolderChanges
{
    /// <param name="shown">The names on screen, in order.</param>
    /// <param name="now">The names as they are now, in order.</param>
    /// <returns>
    /// The names to take away, and the names to put in with where each goes. Take away first,
    /// then put in, in the order given: each place counts what was put in before it.
    /// </returns>
    public static (IReadOnlyList<string> Gone, IReadOnlyList<(int At, string Name)> Added) Between(IReadOnlyList<string> shown, IReadOnlyList<string> now)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(now);
        var stays = new HashSet<string>(now, StringComparer.Ordinal);
        var had = new HashSet<string>(shown, StringComparer.Ordinal);
        var added = new List<(int, string)>();
        for (var at = 0; at < now.Count; at++)
        {
            if (!had.Contains(now[at]))
            {
                added.Add((at, now[at]));
            }
        }

        return ([.. shown.Where(name => !stays.Contains(name))], added);
    }
}
