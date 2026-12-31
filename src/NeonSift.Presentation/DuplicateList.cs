using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// The groups of identical files as far as they have been asked for, a page at a time. The
/// engine lists them by the space the extra copies take, so the first page is what matters most.
/// </summary>
public sealed class DuplicateList(INeonSiftClient client, int pageSize = DuplicateList.DefaultPageSize)
{
    public const int DefaultPageSize = 50;

    private readonly List<DuplicateGroup> _groups = [];
    private int _asked;     // groups asked for so far, which is where the next page starts

    /// <summary>The groups fetched so far, in the engine's order.</summary>
    public IReadOnlyList<DuplicateGroup> Groups => _groups;

    /// <summary>The totals as the last page gave them. Null until a page has been fetched.</summary>
    public DuplicatePage? Totals { get; private set; }

    /// <summary>Whether there is another page to ask for. True before the first.</summary>
    public bool HasMore => Totals is null || _asked < Totals.TotalGroups;

    /// <summary>
    /// Fetches the next page and returns the groups it added.
    /// </summary>
    /// <remarks>
    /// The next page starts at what was asked for so far, not at how many groups came back.
    /// The engine takes a page of <c>pageSize</c> groups by offset, and a group it then leaves
    /// out for being down to a single file (<c>AssetStore.ListDuplicates</c>; an engine that
    /// reads in one snapshot leaves none out) still held a place in that page,
    /// so a page of 50 that comes back as 49 covered places 0 to 49, and the next begins at 50.
    /// Beginning at 49 would ask for the last group of the page a second time.
    /// </remarks>
    public async Task<IReadOnlyList<DuplicateGroup>> MoreAsync(CancellationToken cancellationToken = default)
    {
        if (!HasMore)
        {
            return [];
        }

        var page = await client.GetDuplicatesAsync(_asked, pageSize, cancellationToken).ConfigureAwait(false);
        Totals = page;
        _asked = page.Groups.Count == 0 ? (int)Math.Min(int.MaxValue, Math.Max(_asked, page.TotalGroups)) : _asked + pageSize;     // an empty page is the end, whatever the total says
        _groups.AddRange(page.Groups);
        return page.Groups;
    }
}
