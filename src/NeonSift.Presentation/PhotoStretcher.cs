using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>The photos from one photo of a list to another (<see cref="PhotoPages.BetweenAsync"/>).</summary>
/// <param name="Ids">Their identifiers, in the list's order. Empty when one of the two is not in the list.</param>
/// <param name="NotListed">Those of the two the list does not hold.</param>
public sealed record PhotoStretch(IReadOnlyList<long> Ids, IReadOnlyList<long> NotListed);

/// <summary>A stretch could not be read as one list: the library kept changing while it was asked for.</summary>
public sealed class ListChangedException : Exception
{
    public ListChangedException()
        : base("The list changed while a stretch of it was read.")
    {
    }

    public ListChangedException(string message)
        : base(message)
    {
    }

    public ListChangedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>How selecting from one photo to another ended (<see cref="PhotoStretcher.ToAsync"/>).</summary>
public enum StretchOutcome
{
    /// <summary>The photos from the anchor to the one asked for are selected.</summary>
    Selected,

    /// <summary>Nothing was done: something else was asked of the selection meanwhile, or a newer stretch.</summary>
    Superseded,

    /// <summary>The photo the stretch began at is no longer in the list. The one asked for is selected, and the next stretch begins at it.</summary>
    AnchorGone,

    /// <summary>The photo asked for is no longer in the list. Nothing was done.</summary>
    Gone,
}

/// <summary>
/// Selects from the photo last ticked to another, as Shift with a click or an arrow does.
/// Which photos lie between is asked of the list, and that can take a while: by the time the
/// answer is in, the person may have pressed Escape, ticked a photo or selected everything.
/// What they did last is what holds, so an answer that comes after is dropped.
/// </summary>
public sealed class PhotoStretcher(PhotoSelection selection) : IDisposable
{
    private readonly Latest _turns = new();

    /// <summary>Ends the stretch being asked for, if any: another list is shown.</summary>
    public void End() => _turns.End();

    public void Dispose() => _turns.Dispose();

    /// <param name="pages">The list shown.</param>
    /// <param name="to">The photo clicked, or moved to.</param>
    /// <param name="from">Where the stretch begins when no photo was ticked yet: the photo the keyboard was on.</param>
    /// <param name="keep">Whether what is selected elsewhere stays so (Ctrl held too).</param>
    /// <param name="ending">Ends the asking, for example the window closing.</param>
    /// <exception cref="ListChangedException">The list kept changing while a long stretch was read.</exception>
    public async Task<StretchOutcome> ToAsync(PhotoPages pages, AssetInfo to, long? from, bool keep, CancellationToken ending = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(to);
        var anchor = selection.Begin(from ?? to.AssetId);
        var asked = selection.Version;
        var turn = _turns.Begin(ending);      // Shift with an arrow held asks again and again: the last one counts
        var stretch = await pages.BetweenAsync(anchor, to.AssetId, turn.Token).ConfigureAwait(true);
        if (!turn.IsLatest || selection.Version != asked)
        {
            return StretchOutcome.Superseded;
        }

        if (stretch.NotListed.Contains(to.AssetId))
        {
            return StretchOutcome.Gone;
        }

        if (stretch.NotListed.Count > 0)
        {
            selection.Extend([to.AssetId], keep);
            selection.Reanchor(to.AssetId);
            return StretchOutcome.AnchorGone;
        }

        selection.Extend(stretch.Ids, keep);
        return StretchOutcome.Selected;
    }
}

/// <summary>The photos a command is for, with what the command needs to know of each.</summary>
public static class SelectedPhotos
{
    /// <summary>
    /// Reads the photos of <paramref name="targets"/>, as many as <paramref name="most"/>. The
    /// ones held only by identifier (a stretch selected across pages never looked at) are asked
    /// of the engine together, <see cref="AssetBatch.MaxIds"/> to a request and not one by one.
    /// A photo the library no longer holds is left out, so fewer may come than were asked for;
    /// the caller says so. When everything is selected they are the list's own photos from its
    /// first place, less the ones taken out, as far as their pages come.
    /// </summary>
    public static async Task<List<AssetInfo>> ReadAsync(
        INeonSiftClient client, PhotoPages? pages, PhotoSelection selection, PhotoTargets targets, int most, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(targets);
        var photos = new List<AssetInfo>();
        if (!targets.FromTheStart)
        {
            var wanted = targets.Photos.Take(Math.Max(0, most)).ToList();
            var asked = new Dictionary<long, AssetInfo>();
            foreach (var ids in wanted.Where(photo => photo.Photo is null).Select(photo => photo.Id).Chunk(AssetBatch.MaxIds))
            {
                foreach (var photo in await client.GetAssetsByIdAsync(ids, cancellationToken).ConfigureAwait(true))
                {
                    asked[photo.AssetId] = photo;
                }
            }

            photos.AddRange(wanted.Select(photo => photo.Photo ?? asked.GetValueOrDefault(photo.Id)).OfType<AssetInfo>());
            return photos;
        }

        if (pages is not null)
        {
            for (var index = 0; index < pages.Count && photos.Count < most; index++)
            {
                var slot = pages.At(index);
                if (slot.Asset is null)
                {
                    await pages.NeedAsync(index).ConfigureAwait(true);
                }

                if (slot.Asset is not { } photo)
                {
                    break;      // its page did not come; the ones after it are not asked for one by one
                }

                if (selection.IsSelected(photo.AssetId))
                {
                    photos.Add(photo);
                }
            }
        }

        return photos;
    }
}
