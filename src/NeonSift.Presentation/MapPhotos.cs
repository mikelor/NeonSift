using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// The photos a map shows: those of a search or of the filters, in groups for the part of the
/// world looked at. It asks the engine for a stretch larger than the view, and again when the
/// view leaves that, comes to another zoom, or the library changes; one request at a time, and
/// until there is an answer. What was shown stays until what comes next is here.
/// <para>Use it from one thread, the window's: what it raises is raised there.</para>
/// </summary>
/// <param name="closing">Canceled when the screen goes away: nothing is asked after that.</param>
/// <param name="report">Told of each failed try, for the log.</param>
public sealed class MapPhotos(
    INeonSiftClient client, TimeProvider time, CancellationToken closing, Action<string, Exception>? report = null, Func<int, TimeSpan>? pause = null)
{
    private const int TriesBeforeSaying = 3;

    private readonly Func<int, TimeSpan> _pause = pause ?? Retries.PauseAfter;
    private (SearchQuery Query, SearchResponse? Found, long[]? Ids) _next = (SearchQuery.None, null, null);
    private int _number;            // of _next
    private MapViewport? _view;
    private MapStretch? _asked;
    private bool _stale;
    private Task? _asking;
    private CancellationTokenSource? _waiting;      // ends the wait after a failed try

    /// <summary>What the groups are of.</summary>
    public SearchQuery Query { get; private set; } = SearchQuery.None;

    /// <summary>What the search came back with, when they are of one.</summary>
    public SearchResponse? Found { get; private set; }

    /// <summary>Null until there was an answer.</summary>
    public MapGroups? Groups { get; private set; }

    /// <summary>Why the engine would not say; null when it did.</summary>
    public ApiError? Refusal { get; private set; }

    /// <summary>
    /// The engine has not answered for a few tries, so what is shown may be out of date. It is still being
    /// asked, and this is over with its next answer. Not after the first: most of those nobody would notice.
    /// </summary>
    public bool IsUnanswered { get; private set; }

    /// <summary>There are other groups, or none because of a <see cref="Refusal"/>, or the engine stopped answering.</summary>
    public event Action? Changed;

    /// <summary>
    /// Shows the photos of another search, or within other filters. Ends when they are here, or at once
    /// while there is no view to ask for. A search the engine refuses, or that it does not
    /// answer, is the caller's to show.
    /// </summary>
    /// <param name="cancellationToken">For the search: canceled when another is made.</param>
    public async Task ShowAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        SearchResponse? found = null;
        if (query.IsActive)
        {
            found = await client.SearchAsync(query.ToRequest(), cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
        }

        _next = (query, found, found?.Hits.Select(hit => hit.Asset.AssetId).ToArray());
        _number++;
        await AskAnewAsync().ConfigureAwait(true);
    }

    /// <summary>The map shows this now.</summary>
    public Task LookAsync(MapViewport view)
    {
        _view = view;
        return AskAsync();
    }

    /// <summary>The library changed: the groups are asked for again. What a search found stays, as it does in the grid.</summary>
    public Task RenewAsync() => AskAnewAsync();

    /// <summary>
    /// The photos of a group, as a list to open: exactly those it counted. Of a search they are the hits it
    /// holds; of the library the engine is asked, within the filters the map has.
    /// </summary>
    public async Task<PhotoPages> OpenAsync(MapGroup group, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (Found is { } found)
        {
            var inIt = (group.Photos ?? []).ToHashSet();
            return PhotoPages.Found([.. found.Hits.Select(hit => hit.Asset).Where(asset => inIt.Contains(asset.AssetId))], Query.Narrowed);
        }

        return await PhotoPages.OpenAsync(client, Query.Narrowed with { Group = group.Id }, time, closing, report, cancellationToken: cancellationToken).ConfigureAwait(true);
    }

    /// <summary>
    /// The photos that were taken in the part of the world in view, as a list to open. Of a search they are the
    /// hits that were, best first; of the library the engine is asked, within the filters the map has.
    /// </summary>
    public async Task<PhotoPages> InViewAsync(MapViewport view, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (Found is { } found)
        {
            return PhotoPages.Found(
                [.. found.Hits.Select(hit => hit.Asset).Where(asset => asset is { Latitude: { } north, Longitude: { } east } && view.Turns(MapPoint.From(north, east), room: 0).Any())],
                Query.Narrowed);
        }

        return await PhotoPages.OpenAsync(client, Query.Narrowed with { Area = view.Area }, time, closing, report, cancellationToken: cancellationToken).ConfigureAwait(true);
    }

    private Task AskAnewAsync()
    {
        _stale = true;
        _waiting?.Cancel();
        return AskAsync();
    }

    private Task AskAsync()
    {
        if (_asking is { IsCompleted: false } asking)
        {
            return asking;      // it looks at the view again when its answer is in
        }

        return Wanted() is null ? Task.CompletedTask : _asking = LoopAsync();
    }

    private MapStretch? Wanted() =>
        _view is { IsEmpty: false } view && !closing.IsCancellationRequested && (_stale || _asked is not { } asked || !asked.Holds(view)) ? view.Stretch() : null;

    private async Task LoopAsync()
    {
        await Task.Yield();     // so that _asking is set before anything is raised
        var failures = 0;
        while (Wanted() is { } stretch)
        {
            var (next, number) = (_next, _number);
            _stale = false;
            try
            {
                var groups = next.Ids is { Length: 0 }
                    ? new MapGroups([], 0, 0)
                    : await client.GetMapGroupsAsync(
                        new MapView(stretch.Area, stretch.Zoom, next.Ids is null ? next.Query.Narrowed : null, next.Ids, MapViewport.PerTile), closing).ConfigureAwait(true);
                failures = 0;
                IsUnanswered = false;
                if (number == _number)
                {
                    (Query, Found, Groups, Refusal, _asked) = (next.Query, next.Found, groups, null, stretch);
                    Changed?.Invoke();
                }
            }
            catch (NeonSiftApiException ex)
            {
                IsUnanswered = false;
                if (number == _number)
                {
                    // Not asked again for the same view: the answer would be the same.
                    (Query, Found, Groups, Refusal, _asked) = (next.Query, next.Found, null, ex.Error, stretch);
                    Changed?.Invoke();
                }
            }
            catch (Exception ex) when (Retries.IsPassing(ex, closing))
            {
                _stale = true;
                failures = number == _number ? failures + 1 : 1;
                report?.Invoke($"The photos on the map could not be asked for (try {failures})", ex);
                if (failures >= TriesBeforeSaying && !IsUnanswered)
                {
                    IsUnanswered = true;
                    Changed?.Invoke();
                }

                await WaitAsync(_pause(failures)).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (closing.IsCancellationRequested)
            {
                return;
            }
        }
    }

    // Until the time is up, or there is something else to ask.
    private async Task WaitAsync(TimeSpan howLong)
    {
        using var waiting = _waiting = CancellationTokenSource.CreateLinkedTokenSource(closing);
        try
        {
            await Task.Delay(howLong, time, waiting.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Asked anew, or the screen went away: the loop looks.
        }
        finally
        {
            _waiting = null;
        }
    }
}
