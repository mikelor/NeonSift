using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// Putting photos in an album and taking them out: which photos a command means, and the
/// requests it takes. Also what makes a list the list of one album.
/// </summary>
public static class AlbumPhotos
{
    /// <summary>
    /// The search as the engine is asked it while an album is open: within that album,
    /// whatever else is chosen. The album is not one of the filters the person sees and
    /// clears, so "Clear the filters" and Back never leave the album.
    /// </summary>
    public static SearchQuery In(SearchQuery query, long? albumId)
    {
        ArgumentNullException.ThrowIfNull(query);
        return albumId is { } album ? query with { Filter = query.Filter with { Album = album } } : query;
    }

    /// <summary>
    /// Which photos a command is for, by identifier and all of them, however many: the one it
    /// was asked on, the ones selected, or, when everything is selected, every photo of the
    /// list from its first to its last less the ones taken out.
    /// </summary>
    /// <exception cref="ListChangedException">Everything was selected and the list kept changing while it was read.</exception>
    public static async Task<IReadOnlyList<long>> IdsAsync(PhotoPages? pages, PhotoSelection selection, PhotoTargets targets, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(targets);
        if (!targets.FromTheStart)
        {
            return [.. targets.Photos.Select(photo => photo.Id)];
        }

        if (pages is null || pages.Count == 0)
        {
            return [];
        }

        // The first and the last photo as the list has them now say where it begins and ends.
        var last = pages.Count - 1;
        await pages.NeedAsync(0).ConfigureAwait(true);
        await pages.NeedAsync(last).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        if (pages.At(0).Asset is not { } from || last >= pages.Count || pages.At(last).Asset is not { } to)
        {
            throw new ListChangedException();
        }

        var stretch = await pages.BetweenAsync(from.AssetId, to.AssetId, cancellationToken).ConfigureAwait(true);
        if (stretch.NotListed.Count > 0)
        {
            throw new ListChangedException();
        }

        var except = selection.Except.ToHashSet();
        return [.. stretch.Ids.Where(id => !except.Contains(id))];
    }

    /// <summary>Puts photos in an album, <see cref="AlbumPhotosRequest.MaxPhotos"/> to a request.</summary>
    public static Task<AlbumChange> AddAsync(INeonSiftClient client, long albumId, IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return ChangeAsync(ids, part => client.AddToAlbumAsync(albumId, part, cancellationToken));
    }

    /// <summary>Takes photos out of an album. The photos stay in the library.</summary>
    public static Task<AlbumChange> RemoveAsync(INeonSiftClient client, long albumId, IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return ChangeAsync(ids, part => client.RemoveFromAlbumAsync(albumId, part, cancellationToken));
    }

    // One request after another. A request that fails leaves the ones before it done, which
    // is harmless: asking again says "already in it" for those.
    private static async Task<AlbumChange> ChangeAsync(IReadOnlyList<long> ids, Func<long[], Task<AlbumPhotosResult?>> ask)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var sum = new AlbumChange(0, 0, 0, null);
        foreach (var part in ids.Chunk(AlbumPhotosRequest.MaxPhotos))
        {
            if (await ask(part).ConfigureAwait(true) is not { } result)
            {
                return sum with { Album = null };       // deleted meanwhile
            }

            sum = new AlbumChange(sum.Changed + result.Changed, sum.Unchanged + result.Unchanged, sum.NotFound + result.NotFound, result.Album);
        }

        return sum;
    }
}
