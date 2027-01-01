namespace NeonSift.Presentation;

/// <summary>
/// What an app on a paired device says when it and the computer's NeonSift are different
/// versions (F2.20, #212, design 6.5). The two are made together and carry one version, so
/// the computer's own version is the version of the app that goes with it. The app asks
/// nobody new for this: the paired computer already tells it its version.
/// </summary>
/// <param name="Headline">Which of the two is behind.</param>
/// <param name="Detail">Both versions, and what to do.</param>
/// <param name="AppIsOlder">
/// True when the app is the older one, and so the one to replace; false when the computer is.
/// The screen never asks for both.
/// </param>
/// <param name="Said">
/// The two versions this was said of: what "Not this version" remembers. An answer holds for
/// this app against this computer, and for no other pair.
/// </param>
public sealed record PairedNotice(string Headline, string Detail, bool AppIsOlder, string Said);

/// <summary>When the app on a paired device speaks about versions, and in which words.</summary>
public static class PairedVersions
{
    /// <summary>The switch, on the app's About screen.</summary>
    public const string Switch = "Say when this app and the computer are different versions";

    /// <summary>Said under the switch: the same promise the Windows app makes, and a stronger one.</summary>
    public const string Promise =
        "This app asks nothing of the internet for this. It compares its own version with the one the paired computer gives it.";

    public const string WhileOff = "This app says nothing about versions.";

    public const string On = "On";

    public const string Off = "Off";

    /// <summary>Where the newer app is: it is built from the source, and the guide says how.</summary>
    public const string HowToGetIt = "How to get it";

    public const string NotThisVersion = UpdateText.NotThisVersion;

    public const string NotKept = UpdateText.NotKept;

    /// <summary>The guide's section on the phone app. Opened in the browser, and only when the person chooses it.</summary>
    public static readonly Uri Guide = new("https://github.com/mikelor/NeonSift/blob/main/docs/USER_GUIDE.md#the-phone-app-and-other-devices");

    /// <summary>
    /// What to say, or null for nothing: the versions are the same, one of them cannot be
    /// read, the switch is off, or the person said "not this version" of these two versions.
    /// Once either of the two changes it is a different thing to know, and is said again.
    /// </summary>
    /// <param name="app">The app's own version.</param>
    /// <param name="computer">The version the paired computer gave.</param>
    /// <param name="choices">The app's choices. Saying is on until it is turned off: nothing is asked of anybody.</param>
    public static PairedNotice? Notice(string? app, string? computer, UpdateChoices choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (choices.Enabled == false
            || ReleaseVersion.Parse(app) is not { } mine
            || ReleaseVersion.Parse(computer) is not { } theirs)
        {
            return null;
        }

        // Both, as they are written here, so that "0.3" and "v0.3.0" are the same answer.
        var said = $"{mine} {theirs}";
        if (string.Equals(choices.Skipped, said, StringComparison.Ordinal))
        {
            return null;
        }

        return mine.CompareTo(theirs) switch
        {
            < 0 => new PairedNotice(
                "A newer version of this app goes with your computer.",
                $"This app is version {mine} and NeonSift on the computer is version {theirs}. What is new there may not show here until this app is replaced.",
                AppIsOlder: true,
                said),
            > 0 => new PairedNotice(
                "NeonSift on the computer is an older version.",
                $"It is version {theirs} and this app is version {mine}. Update it there first: some things in this app need the newer one.",
                AppIsOlder: false,
                said),
            _ => null,
        };
    }

    /// <summary>Whether the app says anything: on until it is turned off.</summary>
    public static bool IsOn(UpdateChoices choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices.Enabled != false;
    }
}
