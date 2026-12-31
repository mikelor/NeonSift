using Microsoft.Data.Sqlite;
using NeonSift.Contracts;

namespace NeonSift.Engine.Data;

/// <summary>
/// Pages of a filtered library. Which photos pass a filter, and how many, takes a pass over an
/// index; scrolling then asks for page after page of the same answer. So the ids that passed
/// are kept for the last few filters, until the catalog is written to, and a page is a lookup.
/// </summary>
internal sealed class FilteredLists(CatalogDatabase database)
{
    /// <summary>One for each screen likely to be open at once. An id is 8 bytes, so 100,000 photos are 0.8 MB each.</summary>
    internal const int Kept = 4;

    private readonly Lock _gate = new();
    private readonly LinkedList<(PhotoFilter Filter, long Version, long[] Ids)> _lists = [];

    /// <summary>One page, and how many photos the filter lets through.</summary>
    /// <param name="filter">Already through <see cref="PhotoFilterRules.Normalize"/>.</param>
    public (List<AssetListing> Rows, long Total) Page(SqliteConnection connection, PhotoFilter filter, int skip, int take)
    {
        var ids = Ids(connection, filter);
        var page = ids.AsSpan(Math.Min(skip, ids.Length), Math.Min(take, Math.Max(0, ids.Length - skip))).ToArray();
        var found = AssetStore.GetListings(connection, page);
        return ([.. page.Where(found.ContainsKey).Select(id => found[id])], ids.Length);
    }

    /// <summary>The identifiers of a stretch of what the filter lets through, in the order of its pages, and how many there are in all.</summary>
    public (long[] Ids, long Total) Stretch(SqliteConnection connection, PhotoFilter filter, int skip, int take)
    {
        var ids = Ids(connection, filter);
        return (ids.AsSpan(Math.Min(skip, ids.Length), Math.Min(take, Math.Max(0, ids.Length - skip))).ToArray(), ids.Length);
    }

    private long[] Ids(SqliteConnection connection, PhotoFilter filter)
    {
        // Read before the list: a write that lands meanwhile leaves the version behind, and the next page looks again.
        var version = database.WriteVersion;
        lock (_gate)
        {
            for (var node = _lists.First; node is not null; node = node.Next)
            {
                if (node.Value.Version == version && node.Value.Filter == filter)
                {
                    _lists.Remove(node);
                    _lists.AddFirst(node);
                    return node.Value.Ids;
                }
            }
        }

        var ids = AssetStore.ListFiltered(connection, filter);
        lock (_gate)
        {
            for (var node = _lists.First; node is not null;)
            {
                var next = node.Next;
                if (node.Value.Version != version || node.Value.Filter == filter)
                {
                    _lists.Remove(node);
                }

                node = next;
            }

            _lists.AddFirst((filter, version, ids));
            if (_lists.Count > Kept)
            {
                _lists.RemoveLast();
            }
        }

        return ids;
    }
}
