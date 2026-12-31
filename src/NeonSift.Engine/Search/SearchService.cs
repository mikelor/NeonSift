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
/// </summary>
internal sealed partial class SearchService(
    SearchIndex index, Embedder embedder, CatalogDatabase database, VolumeCatalog volumes, ILogger<SearchService> logger)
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

        IndexSnapshot snapshot;
        try
        {
            snapshot = await index.GetAsync(cancellationToken).ConfigureAwait(false);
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
            var assetId = request.SimilarToAssetId!.Value;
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

        if (snapshot.Translate(photos) is not { } filter)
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

        filter = filter with { ExceptAssetId = except, MinScore = minScore };
        var scored = snapshot.Scan(query, Math.Clamp(request.TopK, 1, MaxTopK), filter);
        if (scored.Length == 0)
        {
            return Found([], snapshot, started);
        }

        var mounts = await volumes.GetMountsAsync(cancellationToken).ConfigureAwait(false);
        var listings = database.Read(connection => AssetStore.GetListings(connection, [.. scored.Select(hit => hit.AssetId)]));

        var hits = new List<SearchHit>(scored.Length);
        foreach (var hit in scored)
        {
            if (listings.TryGetValue(hit.AssetId, out var listing))
            {
                hits.Add(new SearchHit(AssetEndpoints.ToInfo(listing, mounts.ContainsKey(listing.VolumeId)), hit.Score));
            }
        }

        return Found(hits, snapshot, started);
    }

    private static SearchOutcome Found(IReadOnlyList<SearchHit> hits, IndexSnapshot snapshot, long started) =>
        new(new SearchResponse(hits, snapshot.Rows.Count, Stopwatch.GetElapsedTime(started).TotalMilliseconds, snapshot.Model), null, StatusCodes.Status200OK);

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

    [LoggerMessage(Level = LogLevel.Error, Message = "The search index could not be read from the catalog")]
    private partial void LogIndexFailed(Exception exception);
}
