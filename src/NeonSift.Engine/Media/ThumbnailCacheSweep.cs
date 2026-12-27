namespace NeonSift.Engine.Media;

/// <summary>
/// Once at start-up, off the start-up path, clears temporary thumbnail files that an earlier
/// run was interrupted while writing. Failure here never matters to anything else.
/// </summary>
internal sealed partial class ThumbnailCacheSweep(ThumbnailCache cache, TimeProvider time, ILogger<ThumbnailCacheSweep> logger)
    : BackgroundService
{
    private static readonly TimeSpan s_abandonedAfter = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            var removed = cache.SweepAbandoned(s_abandonedAfter, time.GetUtcNow().UtcDateTime, stoppingToken);
            if (removed > 0)
            {
                LogSwept(removed);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogSweepFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} abandoned temporary thumbnail file(s)")]
    private partial void LogSwept(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not look for abandoned temporary thumbnail files")]
    private partial void LogSweepFailed(Exception exception);
}
