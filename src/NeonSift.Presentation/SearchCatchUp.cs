using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>
/// When to offer a search again because photos became searchable after it was made (#281). A search
/// looks through what is ready at that moment and its results stay as they are: one that changed by itself would move
/// photos from under the pointer. So the screen says that there is more, and the person searches again when they like.
/// <para>
/// While a library is being read there is always a little more. It is offered once that is worth looking at: a
/// tenth of what was searched, and at least <see cref="Fewest"/>. When the reading is over, anything is.
/// </para>
/// <para>
/// An answer can lack photos that were ready: a large library is searched as it was last read, a moment ago. The engine
/// says so (<see cref="SearchResponse.IsBehind"/>), and it is then offered with the answer, since an engine at
/// rest may say nothing more. Searching again asks for all there is (<see cref="SearchRequest.UpToDate"/>).
/// </para>
/// Use it from one thread, the screen's. One for each screen that shows a search.
/// </summary>
public sealed class SearchCatchUp
{
    /// <summary>The fewest new photos it is offered for while more are on their way.</summary>
    public const int Fewest = 50;

    private long? _searched;        // null while there is nothing to offer a second look at
    private long? _searchable;      // as the engine last said at rest
    private int? _embedded;         // in the run last heard of
    private long _more;

    /// <summary>Whether to offer it. Stays so until another search is answered.</summary>
    public bool IsOffered { get; private set; }

    /// <summary>A search was answered, or what was found is no longer on screen (null).</summary>
    /// <param name="status">What the engine was last heard to be doing.</param>
    /// <returns>True when it is offered at once.</returns>
    public bool Answered(SearchResponse? found, IngestionStatus? status)
    {
        // One that only names could answer is not helped by more of the pictures being ready.
        _searched = found is { NotDescribed: null } ? found.Searched : null;
        (_searchable, _embedded) = status switch
        {
            // What the next run does is all new. An answer that is not behind lacks only photos that cannot be searched,
            // and one that found more than was last said was asked after that.
            Idle idle => ((long?)(found is { IsBehind: true } ? found.Searched : Math.Max(idle.Searchable, found?.Searched ?? 0)), (int?)0),
            Processing run => (null, run.Embedded),
            _ => (null, null),
        };
        _more = 0;
        IsOffered = _searched is not null && status is Idle now && now.Searchable > _searchable;
        return IsOffered;
    }

    /// <summary>The engine said how far it is.</summary>
    /// <returns>True when it is offered from now on, and was not.</returns>
    public bool Take(IngestionStatus? status)
    {
        if (IsOffered || _searched is not { } searched)
        {
            return false;
        }

        if (status is Processing run)
        {
            // Fewer than before is another run, which counts from nothing.
            _more += _embedded is not { } before ? 0 : run.Embedded >= before ? run.Embedded - before : run.Embedded;
            _embedded = run.Embedded;
            IsOffered = _more >= Math.Max(Fewest, searched / 10);
        }
        else if (status is Idle idle)
        {
            // The last of a run is often not heard of: the total says it.
            IsOffered = _more > 0 || idle.Searchable > (_searchable ?? searched);
            (_searchable, _embedded) = (idle.Searchable, 0);
        }
        else if (status is Paused or Faulted)
        {
            IsOffered = _more > 0;      // no more for now
        }

        return IsOffered;
    }
}
