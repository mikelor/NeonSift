namespace NeonSift.Engine.Search;

/// <summary>
/// Reads the index into memory as the engine starts, in the background, so the first search
/// does not pay for it. Start-up does not wait: a search that arrives first waits instead.
/// </summary>
internal sealed partial class SearchIndexWarmup(SearchIndex index, ILogger<SearchIndexWarmup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await index.GetAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never fatal, whatever it was: an exception out of here would stop the whole
            // engine, and browsing does not need search. A failed load keeps nothing, so the
            // first search does it again from the start and reports what is wrong to its caller.
            LogNotLoaded(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The search index could not be read at start-up; the first search will try again")]
    private partial void LogNotLoaded(Exception exception);
}
