namespace NeonSift.Presentation;

/// <summary>The parts of Settings, in the order the list shows them.</summary>
public enum SettingsPart
{
    Folders,
    Devices,
    Engine,
    About,
}

/// <summary>What Settings decides apart from any one part.</summary>
public static class SettingsParts
{
    /// <summary>The part a new computer is set up from first.</summary>
    public const SettingsPart First = SettingsPart.Folders;

    /// <summary>
    /// The part Settings opens on. Made anew for an engine that started again (a switch on
    /// Devices, a model that arrived on Engine), it opens on the part that was open: the
    /// person is not sent back to the first one by their own button.
    /// </summary>
    /// <param name="open">The part that was open when there were settings before; null when there were none.</param>
    public static SettingsPart OpensOn(SettingsPart? open) => open ?? First;
}

/// <summary>
/// Keeps an offer over the photos from coming back late. Each asking of the engine takes a
/// ticket; the answer may be shown only if nothing has happened since that makes it old:
/// another asking, another engine, or the person going to Settings, where the offer may be
/// answered and from where it is asked about again on the way back.
/// </summary>
public sealed class OfferTurns
{
    private int _asked;

    /// <summary>Begins an asking. An answer to any asking before this one is old from now on.</summary>
    public int Begin() => ++_asked;

    /// <summary>Whether the answer to an asking may still be put on the screen.</summary>
    /// <param name="ticket">What <see cref="Begin"/> gave when the engine was asked.</param>
    /// <param name="engineThen">Which engine was asked.</param>
    /// <param name="engineNow">Which engine there is now.</param>
    /// <param name="inSettings">Whether Settings is what is on the screen.</param>
    /// <param name="closing">Whether the window is closing.</param>
    public bool MayShow(int ticket, int engineThen, int engineNow, bool inSettings, bool closing) =>
        !closing && !inSettings && ticket == _asked && engineThen == engineNow;
}
