using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>What the lamp beside the status says at a glance. The words always say it too.</summary>
public enum StatusTone
{
    /// <summary>Not known yet.</summary>
    Unknown,
    Ready,
    Busy,
    Attention,
}

/// <summary>What the strip along the bottom says about the library, in one place for every client.</summary>
/// <param name="Headline">The state, in a few words.</param>
/// <param name="Detail">More about it; empty when there is nothing to add.</param>
/// <param name="CanStop">A scan is running that the person can stop.</param>
public sealed record StatusText(string Headline, string Detail, StatusTone Tone, bool CanStop = false)
{
    /// <param name="status">The engine's latest; null before the first.</param>
    /// <param name="isConnected">False while the engine cannot be reached.</param>
    public static StatusText For(IngestionStatus? status, bool isConnected)
    {
        if (!isConnected)
        {
            return new("Engine not reachable. Trying again…", string.Empty, StatusTone.Attention);
        }

        // No discard arm: IngestionStatus is a closed hierarchy, so a new case fails the build here.
        return status switch
        {
            null => new("Connecting to the engine…", string.Empty, StatusTone.Unknown),
            Idle { Assets: 0 } => new("No photos yet", string.Empty, StatusTone.Ready),
            Idle idle => new($"{idle.Assets:N0} photos", Ready(idle), StatusTone.Ready),
            Scanning scanning => new(
                $"Scanning {(scanning.VolumeLabel.Length == 0 ? "a volume" : scanning.VolumeLabel)}",
                $"{scanning.FilesDiscovered:N0} files found", StatusTone.Busy, CanStop: true),
            Processing processing => new($"Processing, {processing.Remaining:N0} to go", Progress(processing), StatusTone.Busy, CanStop: true),
            Paused paused => new(
                paused.Reason switch
                {
                    "battery saver" => "Paused while battery saver is on",
                    "heat" => "Paused while the PC cools down",
                    _ => $"Paused ({paused.Reason})",
                },
                "Photos still to be made searchable will carry on by themselves. Browsing and search work as usual.",
                StatusTone.Attention),
            Faulted faulted => new($"Scan stopped in {faulted.Stage}: {faulted.Reason}", "Scan again from Folders once the cause is fixed.", StatusTone.Attention),
        };
    }

    private static string Ready(Idle idle) => idle.Searchable == idle.Assets
        ? "all ready to search"
        : $"{Of(idle.Browsable, idle.Assets)} with previews, {Of(idle.Searchable, idle.Assets)} ready to search";

    private static string Of(long part, long whole) => part == whole ? "all" : part == 0 ? "none" : part.ToString("N0");

    private static string Progress(Processing now) => now.Backend == "none"
        ? $"{now.Thumbnailed:N0} previews made, {now.AssetsPerSecond:N1} photos a second"
        : $"{now.Thumbnailed:N0} previews made, {now.Embedded:N0} made searchable on {now.Backend}{HeldBack(now.EmbeddingHeldBack)}, {now.AssetsPerSecond:N1} photos a second";

    // Why photos are becoming searchable slowly, or not at all for now. The engine sends a few words.
    private static string HeldBack(string? reason) => reason switch
    {
        null => string.Empty,
        "battery saver" => " (waiting: battery saver is on)",
        "heat" => " (slowed: the PC is warm)",
        "on battery" => " (slowed: on battery)",
        _ => $" (slowed: {reason})",
    };
}
