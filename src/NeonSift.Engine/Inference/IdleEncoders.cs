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

    /// <summary>The longest that can be asked for short of 0; more than this counts as this.</summary>
    internal static readonly TimeSpan LongestLimit = TimeSpan.FromDays(1);
    private static readonly TimeSpan s_longestBetweenLooks = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var set = Limit(configuration[MinutesKey], out var asSet);
        if (!asSet)
        {
            LogSetOtherwise(MinutesKey, (set ?? TimeSpan.Zero).TotalMinutes);
        }

        if (set is not { } limit)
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

    /// <summary>How long an encoder is kept; null for as long as the engine runs.</summary>
    /// <param name="asSet">False when that is not what the setting says.</param>
    internal static TimeSpan? Limit(string? configured, out bool asSet)
    {
        asSet = true;
        if (string.IsNullOrWhiteSpace(configured))
        {
            return DefaultLimit;
        }

        if (!double.TryParse(configured, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes) || !double.IsFinite(minutes) || minutes < 0)
        {
            asSet = false;
            return DefaultLimit;
        }

        if (minutes > LongestLimit.TotalMinutes)
        {
            asSet = false;
            return LongestLimit;
        }

        return minutes == 0 ? null : TimeSpan.FromMinutes(Math.Max(minutes, 0.01));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Key} is not a number of minutes from 0 to 1440; using {Minutes}")]
    private partial void LogSetOtherwise(string key, double minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An encoder that is not in use could not be let go of")]
    private partial void LogNotLetGo(Exception exception);
}
