using NeonSift.Engine.Ingestion;

namespace NeonSift.Engine.Power;

/// <summary>
/// Notices when the machine goes on or off battery saver, or heats up or cools down, while
/// nothing is running. The pipeline asks the throttle before every photo, so a run in
/// progress needs no telling; what does is the resting status (which says "paused" and why)
/// and the photos left waiting, which get a run of their own once embedding is let go.
/// </summary>
/// <param name="interval">How often to look. Left out everywhere but in tests.</param>
internal sealed class PowerWatcher(EmbedThrottle throttle, IServiceProvider services, TimeProvider time, TimeSpan? interval = null) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Resolved here, not in the constructor: the ingestion service is a hosted service
        // too, and neither should decide the other's start order.
        var ingestion = services.GetRequiredService<IngestionService>();
        var last = throttle.Current;

        using var timer = new PeriodicTimer(interval ?? Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                var now = throttle.Current;
                if (now == last)
                {
                    continue;
                }

                var letGo = last.Pace == EmbedPace.Held && now.Pace != EmbedPace.Held;
                last = now;

                ingestion.RefreshRestingStatus();
                if (letGo)
                {
                    ingestion.RequestScan();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
