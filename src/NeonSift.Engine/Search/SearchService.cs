using System.Diagnostics;
using NeonSift.Contracts;
using NeonSift.Engine.Api;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Search;

/// <summary>What a search came to: hits, or a reason it could not be run and the HTTP status that says so.</summary>
internal readonly record struct SearchOutcome(SearchResponse? Response, ApiError? Error, int Status)
{
    public static SearchOutcome Refused(int status, string code, string message) => new(null, new ApiError(code, message), status);
}

/// <summary>
/// Runs a search: turns the request into a query vector (from text through the text encoder,
/// or the stored vector of a photo), scans the index, and reads the photos it found from the
/// catalog. Every hit is read from the catalog at the end, so a photo deleted since the index
/// last looked never comes back.
/// <para>
/// Words are also looked for in names (F2.1): of files, folders, cameras and lenses, and of
/// tags and albums, through the index of names (<see cref="NameStore"/>). What the two ways
/// find is one list (<see cref="ByName"/>). Names need no model, so they answer when the
/// pictures cannot be searched at all, and the answer then says so.
/// </para>
/// </summary>
internal sealed partial class SearchService(
    SearchIndex index, Embedder embedder, CatalogDatabase database, FilteredLists filtered, PhotoPlaces places, VolumeCatalog volumes, ILogger<SearchService> logger)
{
    public const int MaxTopK = 500;
    public const int MaxTextLength = 500;
    private const int CachedQueries = 64;

    // The vectors of recent text queries, newest last. Typing, deleting and retyping the
    // same words, or paging back to a search, then costs no inference.
    private readonly Lock _cacheGate = new();
    private readonly LinkedList<(string Text, long ModelId, float[] Vector)> _cache = [];

    public async Task<SearchOutcome> SearchAsync(SearchRequest request, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var described = await DescribedAsync(request, started, cancellationToken).ConfigureAwait(false);

        // What was asked wrongly is refused whatever a name would find, and a photo's look-alikes have no name.
        var text = TagEndpoints.Clean(request.Text);
        if (string.IsNullOrEmpty(text) || request.SimilarToAssetId.HasValue
            || (described.Response is null && described.Status != StatusCodes.Status503ServiceUnavailable))
        {
            return described;
        }

        var top = Math.Clamp(request.TopK, 1, MaxTopK);
        var photos = PhotoFilterRules.Normalize(
            request.Filter ?? new PhotoFilter(request.VolumeId is { } volume ? [volume] : null, CapturedFrom: request.CapturedFrom, CapturedTo: request.CapturedTo));
        var pictures = described.Response?.Hits ?? [];
        Named names;
        try
        {
            names = database.Read(connection => ByName(connection, filtered, text, photos, top, [.. pictures.Select(hit => hit.Asset.AssetId)]));
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            // The pictures were searched, or could not be; a fault in the index of names takes nothing from that answer.
            LogNamesFailed(ex);
            return described;
        }

        if (names.Order.Count == 0)
        {
            return described;       // nothing is called that, or none of it is within the filters
        }

        var mounts = await volumes.GetMountsAsync(cancellationToken).ConfigureAwait(false);
        var scores = pictures.ToDictionary(hit => hit.Asset.AssetId, hit => hit.Score);
        var hits = new List<SearchHit>(names.Order.Count);
        foreach (var id in names.Order)
        {
            if (names.Listings.TryGetValue(id, out var listing))
            {
                // A photo found by name alone has no score: nothing was compared with it.
                hits.Add(new SearchHit(AssetEndpoints.ToInfo(listing, mounts.ContainsKey(listing.VolumeId), names.Behind.GetValueOrDefault(id)), scores.GetValueOrDefault(id), names.Found.Contains(id)));
            }
        }

        return new(
            new SearchResponse(
                hits, described.Response?.Searched ?? 0, Stopwatch.GetElapsedTime(started).TotalMilliseconds, described.Response?.Model ?? "",
                names.Exact.Count == 0 ? null : names.Exact, hits.Count(hit => hit.ByName), described.Response is null ? described.Error!.Message : null,
                IsBehind: described.Response is { IsBehind: true }),
            null, StatusCodes.Status200OK);
    }

    /// <summary>What names found, put together with what the pictures showed.</summary>
    /// <param name="Order">Every photo of the answer, best first: found by name, by the picture, or both.</param>
    /// <param name="Found">Those of them a name found.</param>
    /// <param name="Exact">The tags and albums whose whole name is what was typed.</param>
    internal readonly record struct Named(
        List<long> Order, HashSet<long> Found, List<SearchName> Exact, Dictionary<long, AssetListing> Listings, Dictionary<long, List<BehindFile>> Behind);

    /// <summary>How far down a list a photo may be and still count: the constant of reciprocal rank fusion, as it is usually set.</summary>
    private const int RankDamping = 60;

    /// <summary>
    /// The most photos looked at for a name when nothing narrows the library: the ones added
    /// last. A word in the name of a folder of thousands finds them all, and nobody reads
    /// that far down. Within filters every match is looked at, or the few the filters let
    /// through could all be among those left out.
    /// </summary>
    internal const int MostByName = 2000;

    /// <summary>
    /// The photos whose names hold what was typed, merged with those the pictures gave.
    /// First, what is called exactly that: the photos of a tag or an album of that name, and
    /// a file of that name, newest first. Then the rest, by reciprocal rank: the two kinds of
    /// score do not compare, so a photo's place in each list is what counts, and one that is
    /// in both rises. In the list of names, photos under a tag or in an album whose name holds
    /// the words come before those whose path, camera or lens does: a tag was put there by hand.
    /// Within each, the newest first, as the library has them.
    /// </summary>
    internal static Named ByName(Microsoft.Data.Sqlite.SqliteConnection connection, FilteredLists filtered, string text, PhotoFilter photos, int top, long[] pictures)
    {
        var exactLabels = new List<SearchName>();
        var first = new HashSet<long>();
        if (TagStore.Named(connection, text) is { } tagId && TagStore.Get(connection, tagId) is { } tag)
        {
            exactLabels.Add(new(SearchName.Tag, tag.Name, tagId));
            first.UnionWith(TagStore.AssetIds(connection, [tagId]));
        }

        if (AlbumStore.Named(connection, null, text) is { } albumId && AlbumStore.Get(connection, albumId) is { } album)
        {
            exactLabels.Add(new(SearchName.Album, album.Name, albumId));
            first.UnionWith(AlbumStore.AssetIds(connection, albumId));
        }

        var (tags, albums) = NameStore.Labels(connection, text);
        var labeled = TagStore.AssetIds(connection, tags);
        foreach (var other in albums)
        {
            labeled.UnionWith(AlbumStore.AssetIds(connection, other));
        }

        var called = NameStore.Photos(connection, text, MostByName);
        var holding = called.Count == MostByName && photos != PhotoFilter.None
            ? NameStore.Every(connection, text)
            : [.. called.Select(photo => photo.AssetId)];

        // A file of exactly that name is among the first, with or without its extension,
        // however many newer photos hold the word.
        first.UnionWith(NameStore.Exactly(connection, text, MostByName));
        if (first.Count == 0 && labeled.Count == 0 && called.Count == 0)
        {
            return new([], [], exactLabels, [], []);
        }

        // A name that found the RAW of a pair found the photo: the file shown for it. Read only when a name found something.
        var shownFor = PairStore.ShownFor(connection);
        if (shownFor.Count > 0)
        {
            first = [.. first.Select(id => shownFor.GetValueOrDefault(id, id))];
            labeled = [.. labeled.Select(id => shownFor.GetValueOrDefault(id, id))];
            holding = [.. holding.Select(id => shownFor.GetValueOrDefault(id, id)).Distinct()];
        }

        // Where each photo a name or a picture found is in the library's own order, newest
        // first; one the filters keep out has no place. The library is walked once and only
        // what was found is kept, not a place for every photo there is.
        var wanted = new HashSet<long>(first);
        wanted.UnionWith(labeled);
        wanted.UnionWith(holding);
        wanted.UnionWith(pictures);
        var library = filtered.All(connection, photos);
        var place = new Dictionary<long, int>(wanted.Count);
        for (var i = 0; i < library.Length; i++)
        {
            if (wanted.Contains(library[i]))
            {
                place[library[i]] = i;
            }
        }

        var order = first.Where(place.ContainsKey).OrderBy(id => place[id]).Take(top).ToList();
        var found = order.ToHashSet();

        var byName = labeled.Where(id => place.ContainsKey(id) && !first.Contains(id)).OrderBy(id => place[id])
            .Concat(holding.Where(id => place.ContainsKey(id) && !first.Contains(id) && !labeled.Contains(id)).OrderBy(id => place[id]))
            .Take(top).ToList();
        var merged = new Dictionary<long, double>();
        void Count(IReadOnlyList<long> list)
        {
            for (var rank = 0; rank < list.Count; rank++)
            {
                merged[list[rank]] = merged.GetValueOrDefault(list[rank]) + (1.0 / (RankDamping + rank + 1));
            }
        }

        Count(byName);
        Count([.. pictures.Where(id => !first.Contains(id))]);
        found.UnionWith(byName);
        order.AddRange(merged.OrderByDescending(pair => pair.Value).ThenBy(pair => place.GetValueOrDefault(pair.Key, int.MaxValue)).Select(pair => pair.Key).Take(top - order.Count));

        return new(order, found, exactLabels, AssetStore.GetListings(connection, [.. order]), PairStore.FilesBehind(connection, order));
    }

    /// <summary>The search of what is in the pictures: by words through the model, or by a photo's own vector.</summary>
    private async Task<SearchOutcome> DescribedAsync(SearchRequest request, long started, CancellationToken cancellationToken)
    {

        var text = request.Text?.Trim();
        var hasText = !string.IsNullOrEmpty(text);
        if (hasText == request.SimilarToAssetId.HasValue)
        {
            return SearchOutcome.Refused(StatusCodes.Status400BadRequest, "invalid_query",
                "A search needs either words or a photo to compare with, and not both.");
        }

        if (hasText && text!.Length > MaxTextLength)
        {
            return SearchOutcome.Refused(StatusCodes.Status400BadRequest, "invalid_query",
                $"The search text is longer than {MaxTextLength} characters.");
        }

        var photos = PhotoFilterRules.Normalize(
            request.Filter ?? new PhotoFilter(request.VolumeId is { } volume ? [volume] : null, CapturedFrom: request.CapturedFrom, CapturedTo: request.CapturedTo));
        if (PhotoFilterRules.Problem(photos) is { } wrong)
        {
            return SearchOutcome.Refused(StatusCodes.Status400BadRequest, "invalid_query", wrong);
        }

        if (request.MinScore is { } asked && !float.IsFinite(asked))
        {
            return SearchOutcome.Refused(StatusCodes.Status400BadRequest, "invalid_query", "The lowest score must be a number.");
        }

        // Which model is in use, and which photos are searchable with it, is settled first. The NPU can
        // still be starting; a search then waits and does not go to the CPU instead.
        await embedder.Settled.WaitAsync(cancellationToken).ConfigureAwait(false);

        IndexSnapshot snapshot;
        try
        {
            snapshot = await index.GetAsync(cancellationToken, request.UpToDate).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Whatever stopped the index being read (a damaged catalog, a disk error), the
            // caller gets a reason it can show, and the log gets the detail.
            LogIndexFailed(ex);
            return SearchOutcome.Refused(StatusCodes.Status503ServiceUnavailable, "search_unavailable",
                "The photos that can be searched could not be read from the catalog. The engine's log says why.");
        }

        ReadOnlyMemory<float> query;
        float minScore;
        long except = 0;
        if (hasText)
        {
            if (embedder.Problem is { } problem)
            {
                return SearchOutcome.Refused(StatusCodes.Status503ServiceUnavailable, "search_unavailable", problem);
            }

            if (embedder.TextProblem is { } textProblem)
            {
                return SearchOutcome.Refused(StatusCodes.Status503ServiceUnavailable, "search_unavailable", textProblem);
            }

            if (snapshot.Rows.Count == 0)
            {
                // Nothing to compare with; do not load a gigabyte of text encoder to find that out.
                return Found([], snapshot, started);
            }

            if (embedder.Dimensions != snapshot.Dimensions)
            {
                return SearchOutcome.Refused(StatusCodes.Status503ServiceUnavailable, "search_unavailable",
                    "The photos were embedded with a different model than the one installed. They are embedded again at the next start.");
            }

            try
            {
                query = await TextVectorAsync(text!, snapshot.ModelId, cancellationToken).ConfigureAwait(false);
            }
            catch (InferenceException ex)
            {
                LogTextFailed(ex);
                return SearchOutcome.Refused(StatusCodes.Status503ServiceUnavailable, "search_unavailable", ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The tokenizer is a library with exceptions of its own. Its message is not
                // written for the person searching, so it goes to the log and not to them.
                LogTextFailed(ex);
                return SearchOutcome.Refused(StatusCodes.Status503ServiceUnavailable, "search_unavailable",
                    "These words could not be turned into a search. The engine's log says why.");
            }

            minScore = request.MinScore ?? embedder.Model!.DefaultSimilarityThreshold;
        }
        else
        {
            // Asked of a RAW that is behind its JPEG: the photo is the JPEG, and it is the one compared with.
            var like = request.SimilarToAssetId!.Value;
            var assetId = database.Read(connection => PairStore.ShownOf(connection, like)) ?? like;
            var stored = snapshot.VectorOf(assetId);
            if (stored.IsEmpty)
            {
                return database.Read(connection => AssetStore.GetListing(connection, assetId)) is null
                    ? SearchOutcome.Refused(StatusCodes.Status404NotFound, "asset_not_found", "There is no such photo.")
                    : SearchOutcome.Refused(StatusCodes.Status409Conflict, "not_searchable",
                        "This photo is not ready to search yet, so there is nothing to compare others with.");
            }

            query = stored.ToArray();
            minScore = request.MinScore ?? float.NegativeInfinity;
            except = assetId;
        }

        // A pair is found by the kind of either file; the index holds the one shown, so the others are read now.
        var alsoOfType = photos.FileTypes.Count > 0 ? database.Read(connection => PairStore.ShownWithKind(connection, photos.FileTypes)) : null;
        if (snapshot.Translate(photos, alsoOfType) is not { } filter)
        {
            return Found([], snapshot, started);       // no searchable photo is on those volumes, or from those cameras
        }

        if (photos.Album is { } album)
        {
            // Read now and not kept: an album changes when a person says so, and the next search is of what it holds then.
            var inAlbum = database.Read(connection => AlbumStore.AssetIds(connection, album));
            if (inAlbum.Count == 0)
            {
                return Found([], snapshot, started);
            }

            filter = filter with { Only = inAlbum };
        }

        if (photos.Tags.Count > 0)
        {
            // Read now and not kept, as for an album.
            var tagged = database.Read(connection => TagStore.AssetIds(connection, photos.Tags));
            filter.Only?.IntersectWith(tagged);
            if ((filter.Only ?? tagged).Count == 0)
            {
                return Found([], snapshot, started);
            }

            filter = filter with { Only = filter.Only ?? tagged };
        }

        if (photos.IsByPlace)
        {
            var there = database.Read(connection => places.Get(connection).Within(photos));
            filter.Only?.IntersectWith(there);
            if ((filter.Only ?? there).Count == 0)
            {
                return Found([], snapshot, started);
            }

            filter = filter with { Only = filter.Only ?? there };
        }

        filter = filter with { ExceptAssetId = except, MinScore = minScore };
        var scored = snapshot.Scan(query, Math.Clamp(request.TopK, 1, MaxTopK), filter);
        if (scored.Length == 0)
        {
            return Found([], snapshot, started);
        }

        var mounts = await volumes.GetMountsAsync(cancellationToken).ConfigureAwait(false);
        var (listings, behind) = database.Read(connection =>
        {
            long[] ids = [.. scored.Select(hit => hit.AssetId)];
            return (AssetStore.GetListings(connection, ids), PairStore.FilesBehind(connection, ids));
        });

        var hits = new List<SearchHit>(scored.Length);
        foreach (var hit in scored)
        {
            if (listings.TryGetValue(hit.AssetId, out var listing))
            {
                hits.Add(new SearchHit(AssetEndpoints.ToInfo(listing, mounts.ContainsKey(listing.VolumeId), behind.GetValueOrDefault(hit.AssetId)), hit.Score));
            }
        }

        return Found(hits, snapshot, started);
    }

    private SearchOutcome Found(IReadOnlyList<SearchHit> hits, IndexSnapshot snapshot, long started) =>
        new(new SearchResponse(hits, snapshot.Rows.Count, Stopwatch.GetElapsedTime(started).TotalMilliseconds, snapshot.Model, IsBehind: index.IsBehind(snapshot)), null, StatusCodes.Status200OK);

    private async ValueTask<float[]> TextVectorAsync(string text, long modelId, CancellationToken cancellationToken)
    {
        lock (_cacheGate)
        {
            for (var node = _cache.Last; node is not null; node = node.Previous)
            {
                if (node.Value.ModelId == modelId && string.Equals(node.Value.Text, text, StringComparison.Ordinal))
                {
                    _cache.Remove(node);
                    _cache.AddLast(node);
                    return node.Value.Vector;
                }
            }
        }

        var vector = await embedder.EmbedTextAsync(text, cancellationToken).ConfigureAwait(false);

        lock (_cacheGate)
        {
            _cache.AddLast((text, modelId, vector));
            if (_cache.Count > CachedQueries)
            {
                _cache.RemoveFirst();
            }
        }

        return vector;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The search text could not be embedded")]
    private partial void LogTextFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The index of names could not be asked; the search went on without it")]
    private partial void LogNamesFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The search index could not be read from the catalog")]
    private partial void LogIndexFailed(Exception exception);
}
