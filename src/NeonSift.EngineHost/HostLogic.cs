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
