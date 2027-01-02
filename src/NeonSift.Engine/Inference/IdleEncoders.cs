using System.Globalization;
using NeonSift.Engine.Ingestion;

namespace NeonSift.Engine.Inference;

/// <summary>
/// Gives back the memory of an encoder nobody has used for a while (design 5.2): a library is read
/// in once and searched now and then, and the engine runs for as long as NeonSift is open. The next
/// search, or the next new photo, loads it again. Never while the library is being read.
/// </summary>
internal sealed partial class IdleEncoders(
    Embedder embedder, IngestionService ingestion, TimeProvider time, IConfiguration configuration, ILogger<IdleEncoders> logger) : BackgroundService
{
    /// <summary>After how many minutes without use an encoder is let go of; 0 keeps it for as long as the engine runs.</summary>
    public const string MinutesKey = "Engine:IdleEncoderMinutes";

    internal static readonly TimeSpan DefaultLimit = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan s_longestBetweenLooks = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Limit(configuration[MinutesKey]) is not { } limit)
        {
            return;
        }

        try
        {
            using var timer = new PeriodicTimer(limit < s_longestBetweenLooks ? limit : s_longestBetweenLooks, time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await LookAsync(limit, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    /// <summary>One look: lets go of what has not been used for that long, unless a run is under way.</summary>
    internal async Task LookAsync(TimeSpan limit, CancellationToken cancellationToken)
    {
        if (ingestion.IsBusy)
        {
            return;
        }

        try
        {
            await embedder.LetGoUnusedAsync(limit, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Memory kept is no reason to stop the engine, which an exception out of here would do.
            LogNotLetGo(ex);
        }
    }

    internal static TimeSpan? Limit(string? configured) =>
        !double.TryParse(configured, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes) || !double.IsFinite(minutes) || minutes < 0 || minutes > 60 * 24
            ? DefaultLimit
            : minutes == 0 ? null : TimeSpan.FromMinutes(Math.Max(minutes, 0.01));

    [LoggerMessage(Level = LogLevel.Warning, Message = "An encoder that is not in use could not be let go of")]
    private partial void LogNotLetGo(Exception exception);
}
