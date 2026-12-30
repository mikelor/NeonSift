namespace NeonSift.Presentation;

/// <summary>What the strips over the photos do when they are answered.</summary>
public static class SetupOffers
{
    /// <summary>
    /// "Not now", for an offer that may have been on the screen for a while. The engine is
    /// told only if the offer still stands: to the engine "not now" and "stop" are the same
    /// request, and an offer that went stale while the person started the download from
    /// Settings must not stop it.
    /// </summary>
    /// <typeparam name="T">What the engine says about the setup.</typeparam>
    /// <param name="look">Asks the engine where the setup stands now.</param>
    /// <param name="stillOffered">Whether that is still "not answered yet".</param>
    /// <param name="decline">Tells the engine "not now".</param>
    /// <returns>True when the engine was told.</returns>
    public static async Task<bool> NotNowAsync<T>(Func<Task<T>> look, Func<T, bool> stillOffered, Func<Task> decline)
    {
        ArgumentNullException.ThrowIfNull(look);
        ArgumentNullException.ThrowIfNull(stillOffered);
        ArgumentNullException.ThrowIfNull(decline);
        if (!stillOffered(await look().ConfigureAwait(true)))
        {
            return false;
        }

        await decline().ConfigureAwait(true);
        return true;
    }
}
