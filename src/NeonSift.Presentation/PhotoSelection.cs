using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// Which photos are selected: the photos themselves, by their identifiers, and not the places
/// they are shown in. A place holds another photo as soon as the library changes (a photo is
/// found, or its date is read and it moves), so a selection of places would come to mean
/// photos nobody chose. This one is the same photos however the list is arranged, and what
/// is done with it (an album, a tag, a copy) is done to them.
/// <para>
/// "All" is kept as a word and not as a list: every photo of the list, less the ones taken
/// out since. So all of 100,000 are selected and counted at once, and a photo that arrives
/// afterwards is selected too.
/// </para>
/// <para>
/// A click or Space on one photo while Ctrl is held is <see cref="Toggle"/>; with Shift it is
/// <see cref="Begin"/> and then <see cref="Extend"/>, from the photo last toggled
/// (<see cref="PhotoStretcher"/> does both).
/// </para>
/// </summary>
public sealed class PhotoSelection
{
    // The selected photos; or, when everything is selected, the ones taken out of that. What
    // is known of each photo is kept beside it, for a command that needs more than which it is.
    private readonly Dictionary<long, AssetInfo?> _named = [];
    private int _total;

    /// <summary>Every photo of the list is selected, less <see cref="Except"/>.</summary>
    public bool IsAll { get; private set; }

    /// <summary>How many photos are selected.</summary>
    public int Count => IsAll ? Math.Max(0, _total - _named.Count) : _named.Count;

    /// <summary>
    /// The photo a stretch made with Shift begins at: the one last selected or unselected by
    /// itself. The photo and not its place, so the stretch begins at it wherever it is by then.
    /// </summary>
    public long? Anchor { get; private set; }

    /// <summary>
    /// Goes up with every command given: a photo ticked, a stretch selected, all, none. An
    /// answer that was waited for is for the selection only if this is what it was at the asking.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>The selected photos, in no order. Empty when <see cref="IsAll"/>: then it is every photo but <see cref="Except"/>.</summary>
    public IReadOnlyCollection<long> Ids => IsAll ? [] : _named.Keys;

    /// <summary>When <see cref="IsAll"/>, the photos taken out of it.</summary>
    public IReadOnlyCollection<long> Except => IsAll ? _named.Keys : [];

    /// <summary>The selection is another one now.</summary>
    public event Action? Changed;

    public bool IsSelected(long assetId) => IsAll != _named.ContainsKey(assetId);

    /// <summary>
    /// Whether the photo in a place is selected. A place whose photo has not arrived is
    /// selected only when everything is: which photo it holds is not known yet.
    /// </summary>
    public bool IsSelected(AssetInfo? photo) => photo is null ? IsAll : IsSelected(photo.AssetId);

    /// <summary>
    /// What a click on a photo does, or Enter on it: it opens the photo; with Ctrl it selects
    /// or unselects it; with Shift it selects from the photo last ticked to it, and with both,
    /// keeps what was selected before.
    /// </summary>
    public static PhotoClick Click(bool ctrl, bool shift) =>
        shift ? ctrl ? PhotoClick.ExtendKeeping : PhotoClick.Extend : ctrl ? PhotoClick.Toggle : PhotoClick.Open;

    /// <summary>Selects a photo that is not selected and unselects one that is.</summary>
    /// <param name="photo">The photo, from which a stretch made next begins.</param>
    public void Toggle(AssetInfo photo)
    {
        ArgumentNullException.ThrowIfNull(photo);
        Anchor = photo.AssetId;
        Version++;
        if (!_named.Remove(photo.AssetId))
        {
            _named[photo.AssetId] = photo;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// The photo a stretch begins at: the anchor, or <paramref name="from"/> when nothing was
    /// selected by itself yet, which then becomes the anchor. Which photos lie from it to
    /// another is the list's to say (<see cref="PhotoPages.BetweenAsync"/>); give them to
    /// <see cref="Extend"/>.
    /// </summary>
    public long Begin(long from) => Anchor ??= from;

    /// <summary>A stretch made next begins at this photo: the one it began at is no longer in the list.</summary>
    public void Reanchor(long photo) => Anchor = photo;

    /// <summary>Selects the photos of a stretch.</summary>
    /// <param name="photos">The photos from the one <see cref="Begin"/> gave to another.</param>
    /// <param name="keep">Whether what is selected elsewhere stays so (Ctrl held with Shift).</param>
    // shortcut: a stretch is kept as every one of its identifiers, 100,000 of them for a
    // stretch that long (some megabytes), and not as "from this photo to that one". Kept so,
    // it would have to be asked of the engine again at every look.
    public void Extend(IEnumerable<long> photos, bool keep = false)
    {
        ArgumentNullException.ThrowIfNull(photos);
        Version++;
        if (!keep)
        {
            _named.Clear();
            IsAll = false;
        }

        foreach (var id in photos)
        {
            if (IsAll)
            {
                _named.Remove(id);      // no longer taken out
            }
            else
            {
                _named.TryAdd(id, null);
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Selects every photo of a list of <paramref name="total"/>, and those that join it later.</summary>
    public void All(int total)
    {
        _named.Clear();
        Version++;
        (IsAll, _total) = (total > 0, Math.Max(0, total));
        Changed?.Invoke();
    }

    /// <summary>
    /// The list has so many photos now. It matters only while everything is selected, which
    /// is then that many. Photos chosen one by one stay chosen whatever the list does.
    /// </summary>
    // shortcut: a photo taken out of "all" that then leaves the library is still counted as
    // taken out, so the count is one short until the selection is made again. Likewise a
    // photo chosen by itself that leaves the library stays counted. Knowing would take asking
    // the engine about every selected photo at each change.
    public void Resize(int total)
    {
        if (IsAll && total != _total)
        {
            _total = Math.Max(0, total);
            if (_total == 0)
            {
                IsAll = false;
                _named.Clear();
            }

            Changed?.Invoke();
        }
    }

    public void Clear()
    {
        Anchor = null;
        Version++;
        if (Count > 0 || IsAll || _named.Count > 0)
        {
            _named.Clear();
            IsAll = false;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// The photos a command is for: the one it was asked on when that one is not selected (a
    /// right-click beside the selection means that photo), and otherwise the selection, as
    /// many as <paramref name="most"/> of it.
    /// </summary>
    /// <param name="on">The photo the command was asked on, or null when it was asked for the selection.</param>
    /// <param name="most">The most photos the command takes.</param>
    public PhotoTargets Targets(AssetInfo? on, int most)
    {
        if (on is not null && !IsSelected(on.AssetId))
        {
            return new PhotoTargets([(on.AssetId, on)], FromTheStart: false, Asked: 1);
        }

        return IsAll
            ? new PhotoTargets([], FromTheStart: true, Count, Except: [.. _named.Keys])
            : new PhotoTargets([.. _named.Take(Math.Max(0, most)).Select(photo => (photo.Key, photo.Value))], FromTheStart: false, Count);
    }
}

/// <summary>The photos a command is for (<see cref="PhotoSelection.Targets"/>).</summary>
/// <param name="Photos">The photos, each with what is known of it; null where only which photo it is is known.</param>
/// <param name="FromTheStart">
/// Everything is selected: the photos are the list's own, from its first place on, leaving
/// out <see cref="PhotoSelection.Except"/>. <paramref name="Photos"/> is then empty.
/// </param>
/// <param name="Asked">How many photos the command was asked for, which may be more than it takes.</param>
/// <param name="Except">
/// When <paramref name="FromTheStart"/>, the photos that were taken out of "all" when the
/// command was given: a copy, so that the command means the same photos however the
/// selection changes while it is carried out.
/// </param>
public sealed record PhotoTargets(IReadOnlyList<(long Id, AssetInfo? Photo)> Photos, bool FromTheStart, int Asked, IReadOnlyCollection<long>? Except = null);

/// <summary>What a click on a photo does (<see cref="PhotoSelection.Click"/>).</summary>
public enum PhotoClick
{
    /// <summary>Opens the photo large.</summary>
    Open,

    /// <summary>Selects it, or unselects it.</summary>
    Toggle,

    /// <summary>Selects from the photo last ticked to this one, in place of what was selected.</summary>
    Extend,

    /// <summary>The same, keeping what was selected.</summary>
    ExtendKeeping,
}
