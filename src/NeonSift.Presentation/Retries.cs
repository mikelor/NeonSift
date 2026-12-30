namespace NeonSift.Presentation;

/// <summary>Trying again what the engine did not answer.</summary>
public static class Retries
{
    /// <summary>
    /// What a request that may well work the next time ends in: the engine starting or being
    /// started again, an answer cut off, or a wait that ran out without anyone here giving up.
    /// </summary>
    /// <param name="asked">The token the request was made with.</param>
    public static bool IsPassing(Exception ex, CancellationToken asked = default) =>
        ex is HttpRequestException or IOException or System.Text.Json.JsonException
        || (ex is OperationCanceledException && !asked.IsCancellationRequested);

    /// <summary>How long to wait before the next try: a second, then twice as long each time, up to 15.</summary>
    public static TimeSpan PauseAfter(int failures) => TimeSpan.FromSeconds(Math.Min(15, Math.Pow(2, Math.Clamp(failures, 1, 5) - 1)));
}
