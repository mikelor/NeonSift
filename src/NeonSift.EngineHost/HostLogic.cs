using System.Security.Cryptography;
using System.Text;
using NeonSift.Contracts;

namespace NeonSift.EngineHost;

// The app's decisions that need no window, no dialog and no Windows call, kept here so that
// they are tested (the app project itself has no test project; only its OS calls are exempt).

/// <summary>What the app's window shows for an engine state.</summary>
public enum EngineView
{
    /// <summary>Nothing of the library yet: the engine has not answered once.</summary>
    Starting,

    /// <summary>The screens.</summary>
    Screens,

    /// <summary>The screens, under a strip saying the engine is being started again.</summary>
    ScreensWhileRestarting,

    /// <summary>The reason, <em>Try again</em> and where the log is. No screens: there is no engine behind them.</summary>
    GaveUp,
}

public static class EngineViews
{
    /// <param name="state">The engine's state now.</param>
    /// <param name="everRan">Whether an engine has answered since the app started.</param>
    public static EngineView For(EngineState state, bool everRan) => state switch
    {
        // Whether or not it ever ran: the way out is the button, so the button must be there.
        EngineState.Failed => EngineView.GaveUp,
        EngineState.Running => EngineView.Screens,
        _ => everRan ? EngineView.ScreensWhileRestarting : EngineView.Starting,
    };
}

/// <summary>What the window has seen of its engine, from which everything it shows follows.</summary>
/// <param name="EverRan">Whether an engine has answered since the app started.</param>
/// <param name="Generation">How many engines there have been. A new one means every screen asks again.</param>
public sealed record EngineSession(EngineState State, bool EverRan = false, int Generation = 0)
{
    public static EngineSession Fresh { get; } = new(new EngineState.Stopped());

    public EngineView View => EngineViews.For(State, EverRan);

    /// <summary>After the engine's state is now <paramref name="next"/>. States in between may have been missed.</summary>
    public EngineSession On(EngineState next) =>
        next is EngineState.Running running && !(State is EngineState.Running before && before.Connection == running.Connection)
            ? new EngineSession(next, EverRan: true, Generation + 1)
            : this with { State = next };
}

/// <summary>What the window says in place of the screens.</summary>
/// <param name="IsWaiting">Nothing to do but wait: the mark pulses.</param>
/// <param name="CanRetry">The person can start over, with <em>Try again</em>.</param>
public sealed record EngineNotice(string Heading, string Detail, bool IsWaiting, bool CanRetry)
{
    /// <summary>On the strip over the screens while the engine is being started again.</summary>
    public const string Restarting = "The engine stopped and is being started again. Your catalog is safe; this takes a moment.";

    public static EngineNotice For(EngineSession session) => session.State switch
    {
        EngineState.Failed failed => new(session.EverRan ? "NeonSift's engine has stopped" : "NeonSift could not start", failed.Reason, IsWaiting: false, CanRetry: true),
        EngineState.Waiting waiting => new("Starting again…", waiting.Reason, IsWaiting: true, CanRetry: false),
        _ => new("Starting NeonSift…", "Opening your catalog.", IsWaiting: true, CanRetry: false),
    };

    /// <summary>Where to look when the engine will not start; null when this app keeps no log of it.</summary>
    public static string? LogLine(string? logPath) => logPath is null ? null : $"The engine's log is in {logPath}";
}

public static class ClosingSteps
{
    /// <summary>
    /// Does everything there is to do before the app ends, in order. A step that fails or
    /// takes longer than <paramref name="limit"/> is reported and the next one follows: the
    /// window is already gone from the screen, so nothing here may keep the app from ending.
    /// That goes for the reporting too, which writes to a disk that may be what is stuck: it
    /// has the same limit, and once it has used it up nothing more is reported.
    /// </summary>
    public static async Task RunAsync(TimeSpan limit, Action<string, Exception> report, params (string Name, Func<Task> Do)[] steps)
    {
        var canReport = true;
        foreach (var (name, step) in steps)
        {
            try
            {
                await Task.Run(step).WaitAsync(limit).ConfigureAwait(false);
            }
            catch (Exception ex) when (canReport)
            {
                try
                {
                    await Task.Run(() => report(name, ex)).WaitAsync(limit).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    canReport = false;
                }
            }
            catch (Exception)
            {
                // There is nobody left to tell.
            }
        }
    }
}

public static class WindowSizes
{
    /// <summary>The window's size as it opens, in real pixels: 1320 by 880 at 100 percent, or what the screen has room for.</summary>
    /// <param name="dpi">The screen's; 96 is 100 percent.</param>
    /// <param name="roomWidth">The screen without the task bar, in real pixels.</param>
    public static (int Width, int Height) Opening(uint dpi, int roomWidth, int roomHeight) =>
        (Math.Min(Scaled(1320, dpi), roomWidth), Math.Min(Scaled(880, dpi), roomHeight));

    /// <summary>The smallest it can be made, in real pixels; never more than the screen has room for.</summary>
    public static (int Width, int Height) Smallest(uint dpi, int roomWidth, int roomHeight) =>
        (Math.Min(Scaled(640, dpi), roomWidth), Math.Min(Scaled(480, dpi), roomHeight));

    private static int Scaled(int at100Percent, uint dpi) => (int)Math.Round(at100Percent * (dpi == 0 ? 96 : dpi) / 96.0);
}

public static class DriveArrivals
{
    /// <summary>
    /// The volumes that have just come online, given what was known before and the latest
    /// list. The first list only sets the baseline, and a volume never seen before is not an
    /// arrival: it has just been added, by the person, who knows.
    /// </summary>
    public static List<VolumeInfo> Arrived(IReadOnlyDictionary<Guid, bool>? before, IReadOnlyList<VolumeInfo> now) =>
        before is null ? [] : [.. now.Where(volume => volume.IsOnline && before.TryGetValue(volume.VolumeId, out var was) && !was)];
}

public static class InstanceNames
{
    /// <summary>
    /// The name two copies of the app on one data folder agree on, however the folder was
    /// written (case, a trailing separator, a relative path): one app per catalog.
    /// </summary>
    public static string For(string dataDirectory)
    {
        var folder = Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        return "NeonSift-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)).AsSpan(0, 12));
    }
}

public static class RevealPaths
{
    /// <summary>
    /// The path as it may be put on Explorer's command line, or null when it may not: a
    /// full local or share path, with no quote that could end the argument, in Windows'
    /// own form (the catalog's separators are not relied on).
    /// </summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('"', StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        // Device paths (\\?\, \\.\) are not something a catalog row should lead to.
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
