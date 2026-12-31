using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>One place in a list of photos. The photo in it arrives with its page.</summary>
public sealed class PhotoSlot
{
    internal PhotoSlot(PhotoPages pages, int index) => (Pages, Index) = (pages, index);

    public PhotoPages Pages { get; }

    /// <summary>Position in the catalog as it is filtered, newest first.</summary>
    public int Index { get; }

    /// <summary>Null until the page it is on has been fetched.</summary>
    public AssetInfo? Asset { get; private set; }

    /// <summary>Set on the first photo of each month, so a long scroll has landmarks.</summary>
    public string? Month { get; private set; }

    /// <summary>The photo arrived, or is another one now. Listen for as long as the place is on screen.</summary>
    public event Action? Changed;

    /// <summary>Whether something on screen shows this place.</summary>
    public bool IsAwaited => Changed is not null;

    /// <summary>What it holds may be another photo by now: it is empty again until its page is fetched anew.</summary>
    internal void Forget() => (Asset, Month) = (null, null);

    internal void Fill(AssetInfo asset, string? month)
    {
        // AssetInfo is a record: this compares what the photo is, not which object says so.
        if (asset != Asset || month != Month)
        {
            (Asset, Month) = (asset, month);
            Changed?.Invoke();
        }
    }
}

/// <summary>
/// The catalog, or what a filter lets through, as a list that can be indexed, of which only the
/// pages that are looked at are fetched. A grid asks for a count and for the places it is
/// about to show, never for all of them.
/// <para>
/// A page that fails is tried again for as long as one of its places is on screen
/// (<see cref="Retries"/>). Use it from one thread, the window's: what it raises is raised there.
/// </para>
/// </summary>
public sealed class PhotoPages
{
    public const int PageSize = 100;

    private readonly INeonSiftClient? _client;      // null for a list that is whole from the start
    private readonly TimeProvider _time;
    private readonly CancellationToken _closing;
    private readonly Action<string, Exception>? _report;
    private readonly Func<int, TimeSpan> _pause;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, PhotoSlot> _slots = [];
    private readonly Dictionary<int, Task> _pages = [];
    private int _age;

    private PhotoPages(INeonSiftClient? client, PhotoFilter filter, TimeProvider time, CancellationToken closing, Action<string, Exception>? report, Func<int, TimeSpan>? pause)
    {
        (_client, Filter, _time, _closing, _report) = (client, filter, time, closing, report);
        _pause = pause ?? Retries.PauseAfter;
    }

    public PhotoFilter Filter { get; }

    /// <summary>How many photos there are, as of the latest answer. Read and written on the one thread this is used from.</summary>
    public int Count { get; private set; }

    /// <summary>There are more photos, or fewer: every place may hold another photo now.</summary>
    public event Action? CountChanged;

    /// <summary>Fetches the first page. A failure here is the caller's to show, with a way to try again.</summary>
    /// <param name="closing">Canceled when the window closes: nothing is fetched, or tried again, after that.</param>
    /// <param name="report">Told of each failed try, for the log.</param>
    /// <param name="cancellationToken">For the first page only.</param>
    public static async Task<PhotoPages> OpenAsync(
        INeonSiftClient client,
        PhotoFilter filter,
        TimeProvider time,
        CancellationToken closing,
        Action<string, Exception>? report = null,
        Func<int, TimeSpan>? pause = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var pages = new PhotoPages(client, filter, time, closing, report, pause);
        var first = await client.GetAssetsAsync(0, PageSize, filter, cancellationToken).ConfigureAwait(true);
        pages.Count = Counted(first.Total);
        lock (pages._gate)
        {
            pages._pages[0] = Task.CompletedTask;
        }

        pages.Fill(first, lead: 0);
        return pages;
    }

    /// <summary>
    /// What a search found, as a list like any other, in the order found. It is whole from the
    /// start: nothing is fetched, nothing changes when the library does, and no month is
    /// marked, since the photos are in order of likeness and not of time.
    /// </summary>
    // shortcut: a photo that leaves the catalog while its search is on screen stays in the list
    // until the search is run again (Enter). A search is asked for whole and is not paged, so
    // there is no page to ask for anew when the library changes.
    public static PhotoPages Found(IReadOnlyList<AssetInfo> photos, PhotoFilter? within = null)
    {
        ArgumentNullException.ThrowIfNull(photos);
        var pages = new PhotoPages(null, within ?? PhotoFilter.None, TimeProvider.System, CancellationToken.None, null, null) { Count = photos.Count };
        for (var index = 0; index < photos.Count; index++)
        {
            pages.At(index).Fill(photos[index], null);
        }

        return pages;
    }

    /// <summary>Whether this is what a search found (<see cref="Found"/>) and not the catalog in order of time.</summary>
    public bool IsFound => _client is null;

    public PhotoSlot At(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        lock (_gate)
        {
            if (!_slots.TryGetValue(index, out var slot))
            {
                // shortcut: a place once asked for is kept until the list is let go of, so a
                // scroll through all of 100,000 photos keeps 100,000 small objects. A refresh
                // empties the ones nobody looks at (Forget), which is what holds the photos.
                _slots[index] = slot = new PhotoSlot(this, index);
            }

            return slot;
        }
    }

    /// <summary>
    /// Which photos lie from one photo to another, both included, as the list has them now:
    /// what a selection made across them holds. Where the two are is looked up at the asking,
    /// not remembered from when they were clicked: either may have moved since. From what is
    /// fetched when the whole stretch is; otherwise from the engine, the identifiers alone,
    /// however many pages they span.
    /// </summary>
    /// <exception cref="ListChangedException">
    /// The stretch is longer than one answer holds, and the list changed between the answers
    /// each time it was tried.
    /// </exception>
    public async Task<PhotoStretch> BetweenAsync(long from, long to, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            int? first = null, last = null;
            foreach (var slot in _slots.Values)
            {
                if (slot.Asset?.AssetId is { } id && (id == from || id == to))
                {
                    (first, last) = (Math.Min(first ?? slot.Index, slot.Index), Math.Max(last ?? slot.Index, slot.Index));
                }
            }

            // Both are here (one place for both when they are the same photo): the stretch is known when every place between is.
            if (first is not null && (from == to || first != last))
            {
                var known = new List<long>(last!.Value - first.Value + 1);
                for (var index = first.Value; index <= last.Value && _slots.TryGetValue(index, out var slot) && slot.Asset is { } asset; index++)
                {
                    known.Add(asset.AssetId);
                }

                if (known.Count == last.Value - first.Value + 1)
                {
                    return new PhotoStretch(known, []);
                }
            }

            if (_client is null)
            {
                // A list that is whole from the start: a photo not found in it is not in it.
                var here = _slots.Values.Select(slot => slot.Asset?.AssetId).ToHashSet();
                return new PhotoStretch([], [.. new[] { from, to }.Distinct().Where(id => !here.Contains(id))]);
            }
        }

        // Each answer reads the list anew. One answer is of one reading; a stretch that takes
        // several is whole only if they all read the same list, which their revisions say.
        for (var tries = 0; tries < StretchTries; tries++)
        {
            var ids = new List<long>();
            string? revision = null;
            while (true)
            {
                var got = await _client.GetAssetIdsBetweenAsync(from, to, ids.Count, AssetIdPage.MaxIds, Filter, cancellationToken).ConfigureAwait(true);
                if (got.NotListed is { Count: > 0 } gone)
                {
                    return new PhotoStretch([], gone);
                }

                if (revision is not null && got.Revision != revision)
                {
                    break;      // another list than the answers before were of: from the start again
                }

                revision = got.Revision;
                ids.AddRange(got.Ids);
                if (ids.Count >= got.Total || got.Ids.Count == 0)
                {
                    return new PhotoStretch(ids, []);
                }
            }
        }

        throw new ListChangedException();
    }

    /// <summary>How many times a stretch of several answers is asked for from the start before it is given up.</summary>
    public const int StretchTries = 3;

    /// <summary>Fetches the page a place is on, once. Never fails: a page is tried again until it is there or nobody looks.</summary>
    public Task NeedAsync(int index)
    {
        if (_client is null)
        {
            return Task.CompletedTask;
        }

        var page = index / PageSize;
        lock (_gate)
        {
            if (!_pages.TryGetValue(page, out var loading))
            {
                _pages[page] = loading = LoadAsync(page, _age);
            }

            return loading;
        }
    }

    /// <summary>
    /// Asks again for what is on screen, after the library changed: photos were added, previews
    /// became ready, a drive came or went. Places on screen keep what they show until the new
    /// answer is in. Places nobody looks at are emptied, since a photo added before them moves
    /// every one: whoever comes back to them asks for their page, and gets the photos of now.
    /// </summary>
    public Task RefreshAsync()
    {
        if (_client is null)
        {
            return Task.CompletedTask;
        }

        List<Task> asked;
        lock (_gate)
        {
            _age++;
            var shown = _slots.Values.Where(slot => slot.IsAwaited).Select(slot => slot.Index / PageSize).Append(0).Distinct().ToList();
            _pages.Clear();
            foreach (var slot in _slots.Values.Where(slot => !slot.IsAwaited && !shown.Contains(slot.Index / PageSize)))
            {
                slot.Forget();
            }

            asked = [.. shown.Select(page => _pages[page] = LoadAsync(page, _age))];
        }

        return Task.WhenAll(asked);
    }

    private async Task LoadAsync(int page, int age)
    {
        // Not on the caller's own turn, so that the caller has the task before it can end.
        await Task.Yield();
        for (var failures = 1; ; failures++)
        {
            try
            {
                // One photo more than the page, to know whether its first one begins a month.
                var lead = page > 0 ? 1 : 0;
                var got = await _client!.GetAssetsAsync((page * PageSize) - lead, PageSize + lead, Filter, _closing).ConfigureAwait(true);
                if (IsOld(age))
                {
                    return;     // asked before a refresh; the answer after it is the one to show
                }

                var count = Counted(got.Total);
                if (count != Count)
                {
                    Count = count;
                    lock (_gate)
                    {
                        foreach (var gone in _slots.Keys.Where(index => index >= count).ToList())
                        {
                            _slots.Remove(gone);
                        }
                    }

                    CountChanged?.Invoke();
                }

                Fill(got, lead);
                return;
            }
            catch (Exception ex) when (Retries.IsPassing(ex, _closing) || ex is HttpRequestException)
            {
                // A page the engine refuses is asked for again like one it did not answer: whoever
                // waits for the page waits here, and giving up would have them ask at once, over and over.
                _report?.Invoke($"Page {page} of the photos could not be fetched (try {failures})", ex);
            }
            catch (OperationCanceledException)
            {
                return;     // the window is closing
            }

            try
            {
                await Task.Delay(_pause(failures), _time, _closing).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            lock (_gate)
            {
                if (age != _age)
                {
                    return;
                }

                if (!IsAwaited(page))
                {
                    _pages.Remove(page);        // nobody is looking; asked for again when somebody is
                    return;
                }
            }
        }
    }

    private bool IsOld(int age)
    {
        lock (_gate)
        {
            return age != _age;
        }
    }

    private bool IsAwaited(int page)
    {
        for (var index = page * PageSize; index < Math.Min(Count, (page + 1) * PageSize); index++)
        {
            if (_slots.TryGetValue(index, out var slot) && slot.IsAwaited)
            {
                return true;
            }
        }

        return false;
    }

    private void Fill(AssetPage got, int lead)
    {
        var previous = lead == 1 && got.Items.Count > 0 ? MonthOf(got.Items[0]) : null;
        for (var i = lead; i < got.Items.Count && got.Skip + i < Count; i++)
        {
            var month = MonthOf(got.Items[i]);
            At(got.Skip + i).Fill(got.Items[i], month == previous ? null : month);
            previous = month;
        }
    }

    private static string MonthOf(AssetInfo asset) => PhotoText.Month(asset) ?? "No date";

    private static int Counted(long total) => (int)Math.Clamp(total, 0, int.MaxValue);
}
