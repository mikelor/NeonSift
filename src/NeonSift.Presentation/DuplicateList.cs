using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// The groups of identical files as far as they have been asked for, a page at a time. The
/// engine lists them by the space the extra copies take, so the first page is what matters most.
/// </summary>
/// <param name="client">The engine.</param>
/// <param name="pageSize">Groups to a page. Held to what the engine gives: 1 to <see cref="DuplicatePage.MaxGroups"/>.</param>
/// <param name="alsoEndedBy">Ends <see cref="Lifetime"/> too, for example the window closing.</param>
public sealed class DuplicateList(INeonSiftClient client, int pageSize = DuplicateList.DefaultPageSize, CancellationToken alsoEndedBy = default) : IDisposable
{
    public const int DefaultPageSize = 50;

    private readonly List<DuplicateGroup> _groups = [];
    private readonly (CancellationTokenSource Source, CancellationToken Token) _lifetime = Begin(alsoEndedBy);

    // The engine gives at most MaxGroups whatever is asked, and the next page is counted in what
    // was asked: asking for more than it gives would step over the groups it did not send, and
    // asking for none would never move.
    private readonly int _pageSize = Math.Clamp(pageSize, 1, DuplicatePage.MaxGroups);
    private int _asked;     // groups asked for so far, which is where the next page starts

    /// <summary>The groups fetched so far, in the engine's order.</summary>
    public IReadOnlyList<DuplicateGroup> Groups => _groups;

    /// <summary>The totals as the first page gave them, which every page added since agreed with. Null until a page has been fetched.</summary>
    public DuplicatePage? Totals { get; private set; }

    /// <summary>
    /// The groups changed in the engine after the first page was fetched, so no further page
    /// carries on from what is here: its first group could repeat the last one listed, or one
    /// could be stepped over. What is listed stays; the list has to be asked for again.
    /// </summary>
    public bool Changed { get; private set; }

    /// <summary>Whether there is another page to ask for. True before the first.</summary>
    public bool HasMore => !Changed && (Totals is null || _asked < Totals.TotalGroups);

    /// <summary>
    /// For what is fetched for the groups listed, their pictures say: it lasts as long as the
    /// list does, and is not ended by asking for the next page.
    /// </summary>
    public CancellationToken Lifetime => _lifetime.Token;

    /// <summary>
    /// Fetches the next page and returns the groups it added: none when the groups changed
    /// meanwhile (<see cref="Changed"/>).
    /// </summary>
    /// <remarks>
    /// The next page starts at what was asked for so far, not at how many groups came back.
    /// The engine takes a page of groups by offset, and a group it then leaves out for being
    /// down to a single file (<c>AssetStore.ListDuplicates</c>; an engine that reads in one
    /// snapshot leaves none out) still held a place in that page, so a page of 50 that comes
    /// back as 49 covered places 0 to 49, and the next begins at 50. Beginning at 49 would ask
    /// for the last group of the page a second time.
    /// </remarks>
    public async Task<IReadOnlyList<DuplicateGroup>> MoreAsync(CancellationToken cancellationToken = default)
    {
        if (!HasMore)
        {
            return [];
        }

        var page = await client.GetDuplicatesAsync(_asked, _pageSize, cancellationToken).ConfigureAwait(false);
        if (Totals is { } first && !string.Equals(first.Revision, page.Revision, StringComparison.Ordinal))
        {
            // Each page is read at its own moment. This one is of another list than the pages before it.
            Changed = true;
            return [];
        }

        Totals ??= page;
        _asked = page.Groups.Count == 0 ? (int)Math.Min(int.MaxValue, Math.Max(_asked, page.TotalGroups)) : _asked + _pageSize;     // an empty page is the end, whatever the total says
        _groups.AddRange(page.Groups);
        return page.Groups;
    }

    /// <summary>Ends <see cref="Lifetime"/>: the screen was closed, or the list is being asked for again.</summary>
    public void Dispose()
    {
        _lifetime.Source.Cancel();
        _lifetime.Source.Dispose();
    }

    // The token is taken while its source is whole: a source that is disposed gives none.
    private static (CancellationTokenSource, CancellationToken) Begin(CancellationToken alsoEndedBy)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(alsoEndedBy);
        return (source, source.Token);
    }
}
