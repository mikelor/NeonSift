namespace NeonSift.Presentation;

/// <summary>
/// The searches a person went through, for Back and Forward, where no browser keeps them. As
/// in a browser, the searches of one stretch of typing are one step: Back goes to what was
/// there before the typing began, not letter by letter.
/// </summary>
public sealed class SearchHistory
{
    /// <summary>The most steps kept. The oldest go first.</summary>
    public const int Most = 100;

    private readonly List<SearchQuery> _steps = [SearchQuery.None];
    private int _at;
    private bool _typing;

    public SearchQuery Current => _steps[_at];

    /// <summary>How many searches were made here. Back and Forward make none.</summary>
    public int Made { get; private set; }

    public bool CanGoBack => _at > 0;

    public bool CanGoForward => _at < _steps.Count - 1;

    /// <summary>Takes a change from the search bar. False when it is what is shown already.</summary>
    public bool Show(SearchChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var sameStep = change.Typing && _typing;
        _typing = change.Typing;
        if (change.Query.IsSameAs(Current))
        {
            _steps[_at] = change.Query;     // it may know the name of its photo now
            return false;
        }

        Made++;
        if (sameStep)
        {
            _steps[_at] = change.Query;
        }
        else
        {
            _steps.RemoveRange(_at + 1, _steps.Count - _at - 1);
            _steps.Add(change.Query);
            if (_steps.Count > Most)
            {
                _steps.RemoveAt(0);
            }

            _at = _steps.Count - 1;
        }

        // Typing back to what the step before shows is not a step of its own.
        if (_at > 0 && _steps[_at - 1].IsSameAs(_steps[_at]))
        {
            _steps.RemoveAt(_at);
            _at--;
            _typing = false;        // the step that was being typed is gone: what is typed next is a new one
        }

        return true;
    }

    /// <summary>The search before, or null when there is none.</summary>
    public SearchQuery? Back() => Go(-1);

    /// <summary>The search that Back came from, or null.</summary>
    public SearchQuery? Forward() => Go(1);

    private SearchQuery? Go(int by)
    {
        if (_at + by < 0 || _at + by >= _steps.Count)
        {
            return null;
        }

        _typing = false;
        _at += by;
        return Current;
    }
}
