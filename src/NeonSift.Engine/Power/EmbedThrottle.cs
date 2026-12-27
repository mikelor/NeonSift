namespace NeonSift.Engine.Power;

/// <summary>What the machine runs on.</summary>
internal enum PowerSource
{
    /// <summary>Plugged in, or a desktop with no battery.</summary>
    Mains,

    Battery,

    /// <summary>On battery with Windows' battery saver switched on: the user, or Windows, has asked for less.</summary>
    BatterySaver,
}

/// <param name="Source">Mains, battery or battery saver.</param>
/// <param name="PassiveLimitPercent">
/// How much of the processor Windows allows for thermal reasons: 100 when it is not holding
/// anything back, less while it cools the machine by slowing it. Null where Windows reports
/// no thermal zone.
/// </param>
internal readonly record struct PowerReading(PowerSource Source, int? PassiveLimitPercent);

/// <summary>Reads the machine's power and thermal state. Cheap enough to call every few seconds.</summary>
internal interface IPowerProbe
{
    PowerReading Read();
}

internal enum EmbedPace
{
    /// <summary>As fast as the backend goes.</summary>
    Full,

    /// <summary>Working, with a rest after each photo as long as the photo took.</summary>
    Gentle,

    /// <summary>Not embedding. Photos wait at "browsable"; nothing else is affected.</summary>
    Held,
}

/// <param name="Reason">Why embedding is slowed or held, as a few words for the status line; null at full pace.</param>
internal readonly record struct EmbedAllowance(EmbedPace Pace, string? Reason)
{
    public static EmbedAllowance Full { get; } = new(EmbedPace.Full, null);
}

/// <summary>
/// Decides how hard embedding may work. Embedding a library is minutes to hours of
/// processor or NPU at full power, which is the one thing the engine does that can empty a
/// battery or heat a laptop on someone's knees; scanning, thumbnails and search are not held
/// back by this.
/// <list type="bullet">
/// <item>Battery saver on: held.</item>
/// <item>Windows is thermally limiting the processor to half or less: held.</item>
/// <item>Windows is thermally limiting it at all, or the machine is on battery: gentle.</item>
/// <item>Otherwise, and always with <c>Engine:Throttle = off</c>: full.</item>
/// </list>
/// </summary>
internal sealed partial class EmbedThrottle(IPowerProbe probe, IConfiguration configuration, TimeProvider time, ILogger<EmbedThrottle> logger)
{
    public const string ThrottleKey = "Engine:Throttle";
    public const string BatterySaver = "battery saver";
    public const string Heat = "heat";
    public const string OnBattery = "on battery";

    /// <summary>At or below this share of the processor, embedding stops instead of slowing.</summary>
    public const int HeldAtPassiveLimit = 50;

    // A reading is good for this long. The pipeline asks before every photo.
    private static readonly TimeSpan s_fresh = TimeSpan.FromSeconds(2);

    // The longest rest after one photo, however long it took: a stuck inference must not double its own cost.
    private static readonly TimeSpan s_longestRest = TimeSpan.FromSeconds(1);

    private readonly bool _off = string.Equals(configuration[ThrottleKey]?.Trim(), "off", StringComparison.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private EmbedAllowance _current = EmbedAllowance.Full;
    private long _readAt;
    private bool _read;
    private bool _probeFailed;

    /// <summary>What is allowed now. Reads the machine's state at most every two seconds.</summary>
    public EmbedAllowance Current
    {
        get
        {
            if (_off)
            {
                return EmbedAllowance.Full;
            }

            lock (_gate)
            {
                if (!_read || time.GetElapsedTime(_readAt) >= s_fresh)
                {
                    var before = _current;
                    _current = Decide(Read());
                    _readAt = time.GetTimestamp();
                    _read = true;
                    if (before != _current)
                    {
                        LogPace(_current.Pace, _current.Reason ?? "nothing holds it back");
                    }
                }

                return _current;
            }
        }
    }

    public static EmbedAllowance Decide(PowerReading reading) => reading switch
    {
        { Source: PowerSource.BatterySaver } => new(EmbedPace.Held, BatterySaver),
        { PassiveLimitPercent: <= HeldAtPassiveLimit } => new(EmbedPace.Held, Heat),
        { PassiveLimitPercent: < 100 } => new(EmbedPace.Gentle, Heat),
        { Source: PowerSource.Battery } => new(EmbedPace.Gentle, OnBattery),
        _ => EmbedAllowance.Full,
    };

    /// <summary>
    /// Called after a photo has been embedded, with how long the inference took. At gentle
    /// pace it waits that long again, which halves the load whatever backend is in use.
    /// </summary>
    public ValueTask RestAsync(TimeSpan worked, CancellationToken cancellationToken)
    {
        if (Current.Pace != EmbedPace.Gentle || worked <= TimeSpan.Zero)
        {
            return ValueTask.CompletedTask;
        }

        return new ValueTask(Task.Delay(worked < s_longestRest ? worked : s_longestRest, time, cancellationToken));
    }

    private PowerReading Read()
    {
        try
        {
            return probe.Read();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or EntryPointNotFoundException or DllNotFoundException)
        {
            // Not knowing is not a reason to stop: carry on as on mains, and say so once.
            if (!_probeFailed)
            {
                _probeFailed = true;
                LogProbeFailed(ex);
            }

            return new PowerReading(PowerSource.Mains, null);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Embedding pace is now {Pace} ({Reason})")]
    private partial void LogPace(EmbedPace pace, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The power and thermal state could not be read; embedding runs as if on mains")]
    private partial void LogProbeFailed(Exception exception);
}
