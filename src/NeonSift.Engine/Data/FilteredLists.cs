using Microsoft.Data.Sqlite;
using NeonSift.Contracts;

namespace NeonSift.Engine.Data;

/// <summary>
/// Pages of a filtered library. Which photos pass a filter, and how many, takes a pass over an
/// index; scrolling then asks for page after page of the same answer. So the ids that passed
/// are kept for the last few filters, until the catalog is written to, and a page is a lookup.
/// Of the whole library only the number of photos is kept: its pages are read in order from an index.
/// </summary>
internal sealed class FilteredLists(CatalogDatabase database, PhotoPlaces? places = null)
{
    private readonly PhotoPlaces _places = places ?? new PhotoPlaces(database);

    /// <summary>One for each screen likely to be open at once. An id is 8 bytes, so 100,000 photos are 0.8 MB each.</summary>
    internal const int Kept = 4;

    /// <summary>
    /// Lists of an area or a group, beside those. Each comes with the list it was taken from, and a person opens one
    /// group after another: counted with the others, they would push out what other screens page through.
    /// </summary>
    internal const int KeptByPlace = 2;

    private readonly Lock _gate = new();
    private WholeLibrary? _whole;
    private readonly LinkedList<(PhotoFilter Filter, long Version, long[] Ids)> _lists = [];

    /// <summary>One page, and how many photos the filter lets through.</summary>
    /// <param name="filter">Already through <see cref="PhotoFilterRules.Normalize"/>.</param>
    public (List<AssetListing> Rows, long Total) Page(SqliteConnection connection, PhotoFilter filter, int skip, int take)
    {
        if (filter == PhotoFilter.None)
        {
            return WholePage(connection, skip, take);
        }

        var ids = Ids(connection, filter);
        var page = ids.AsSpan(Math.Min(skip, ids.Length), Math.Min(take, Math.Max(0, ids.Length - skip))).ToArray();
        var found = AssetStore.GetListings(connection, page);
        return ([.. page.Where(found.ContainsKey).Select(id => found[id])], ids.Length);
    }

    /// <summary>The identifiers of a stretch of what the filter lets through, in the order of its pages, and how many there are in all.</summary>
    public long[] All(SqliteConnection connection, PhotoFilter filter) => Ids(connection, filter);

    // Counting passes over every photo, and so does reaching a page far down the list. Neither is done while
    // nothing has changed: the count is kept, and with it a page past the middle is read from the other end.
    private (List<AssetListing> Rows, long Total) WholePage(SqliteConnection connection, int skip, int take)
    {
        var version = database.WriteVersion;
        if (Volatile.Read(ref _whole) is { } known && known.Version == version)
        {
            var page = AssetStore.List(connection, skip, take, known.Photos, null);
            if (database.WriteVersion == version)
            {
                return (page, known.Photos);
            }
        }

        // Written to since: the count and the page are of one moment, or a page read from the end would be another one.
        using var moment = connection.BeginTransaction(deferred: true);
        var photos = AssetStore.CountAll(connection, moment);
        Volatile.Write(ref _whole, new WholeLibrary(version, photos));
        return (AssetStore.List(connection, skip, take, photos, moment), photos);
    }

    private sealed record WholeLibrary(long Version, long Photos);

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

        // Where photos were taken is in memory and not in the index the other filters are read from. What those
        // let through is kept as a list of its own, so another area of the same photos is no pass over the index.
        var ids = filter.IsByPlace
            ? _places.Get(connection).Within(filter, Ids(connection, filter with { Area = null, Group = null }))
            : AssetStore.ListFiltered(connection, filter);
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
            if (_lists.Count(list => list.Filter.IsByPlace == filter.IsByPlace) > (filter.IsByPlace ? KeptByPlace : Kept))
            {
                _lists.Remove(_lists.Last(list => list.Filter.IsByPlace == filter.IsByPlace));
            }
        }

        return ids;
    }
}
