using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>What the "Access from other devices" part of a Devices screen shows.</summary>
/// <param name="On">Whether other devices can reach the library, said in <paramref name="State"/> too and not by color alone.</param>
/// <param name="Switch">The label of the button that turns it on or off; null where this app does not decide it.</param>
/// <param name="Note">What turning it on or off does, or who does decide it.</param>
/// <param name="Problem">Why no device can reach this computer although access is on.</param>
/// <param name="Reach">Where this computer answers a paired phone.</param>
/// <param name="Fingerprint">The certificate's fingerprint, to compare on the other device.</param>
public sealed record AccessView(bool On, string State, string? Switch, string Note, string? Problem = null, string? Reach = null, string? Fingerprint = null);

/// <summary>What a second passing means for a pairing code that is on the screen.</summary>
public enum CodeStep
{
    /// <summary>It has run out, or there is none: it is taken off the screen.</summary>
    TakeDown,

    /// <summary>It is still good: the time left is counted down.</summary>
    Count,

    /// <summary>Counted down, and the engine is asked whether a device has used it.</summary>
    CountAndLook,
}

/// <summary>
/// What the Devices part of Settings says in the Windows app, which answers the NeonSift app
/// on a paired phone and starts no web host for browsers.
/// </summary>
public static class DevicesText
{
    /// <summary>Under the heading: what a paired device can do, and what it cannot.</summary>
    public const string About =
        "Look through this library from a phone or a tablet on the same network. A paired device can browse and search. " +
        "It cannot add or remove folders, and the photos stay on this computer.";

    /// <summary>Beside the button that shows a code.</summary>
    public const string BeforeACode = "A code works once, for five minutes. Anyone who can see it in that time can pair, so show it only to the person holding the device.";

    /// <summary>Said before the second step that removes a device.</summary>
    public const string BeforeRemoving = "It loses access at once, and would have to be paired again to get it back.";

    /// <summary>Access from other devices: whether it is on, the switch, and how this computer is reached.</summary>
    /// <param name="canSwitch">Whether this app started the engine, and so decides this. Never a call to the engine: nothing on a page can open the computer to the network.</param>
    /// <param name="switching">Whether the switch was just pressed and the engine is starting again.</param>
    public static AccessView Access(LanStatus lan, bool canSwitch, bool switching)
    {
        ArgumentNullException.ThrowIfNull(lan);
        if (!lan.Enabled)
        {
            return new(
                On: false,
                "Off. Nothing outside this computer can reach the library.",
                !canSwitch ? null : switching ? "Turning on…" : "Turn on access from other devices",
                canSwitch
                    ? "NeonSift then listens on your network for devices you have paired, and only for those. Windows may ask whether to allow it; " +
                      "allow it on private networks only. NeonSift's engine starts again, which takes a moment."
                    : "It is turned on by the program that started NeonSift here, not from this screen.");
        }

        return new(
            On: true,
            "On, for devices that have been paired.",
            !canSwitch ? null : switching ? "Turning off…" : "Turn off",
            canSwitch
                ? "Turning it off leaves paired devices paired. They cannot reach the library until it is on again."
                : "It is turned off by the program that started NeonSift here, not from this screen.",
            Problem: lan.Addresses.Count == 0 ? "This computer has no network address at the moment. Connect it to a network, then open this screen again." : null,
            Reach: lan.Addresses.Count == 0
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"This computer answers the NeonSift app on a paired phone at {string.Join(", ", lan.Addresses)}, port {lan.Port}."),
            Fingerprint: lan.CertificateFingerprint);
    }

    /// <summary>How long the code on screen is still good for.</summary>
    public static string CodeLife(TimeSpan left) => $"Good for {PairingText.TimeLeft(left)}, for one device.";

    /// <summary>
    /// What happens to the code on the screen as a second passes. A code is a secret for as
    /// long as it lasts, so it is not shown a moment longer than it works; the engine is asked
    /// every other second whether it was used, which is often enough to notice and half the calls.
    /// </summary>
    /// <param name="shown">Whether a code is on the screen.</param>
    /// <param name="left">How long it is still good for.</param>
    /// <param name="second">How many seconds it has been shown, counting this one.</param>
    public static CodeStep Step(bool shown, TimeSpan left, int second) =>
        !shown || left <= TimeSpan.Zero ? CodeStep.TakeDown
        : second % 2 == 0 ? CodeStep.CountAndLook
        : CodeStep.Count;

    /// <summary>What to do with the code, with the square to scan or without it.</summary>
    public static string CodeHelp(bool withSquare) => withSquare
        ? "With the NeonSift app installed on the phone, point the phone's camera at the square and open the link it offers. Or type this computer's address and the code into the app."
        : "Enter it in the NeonSift app on the other device.";

    /// <summary>The device that used the code: the one in the list now that was not there before.</summary>
    public static DeviceInfo? Arrived(IReadOnlyList<DeviceInfo> before, IReadOnlyList<DeviceInfo> now)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        return now.FirstOrDefault(device => before.All(known => known.DeviceId != device.DeviceId));
    }

    /// <summary>When a device was paired and when it was last heard from.</summary>
    public static string Describe(DeviceInfo device, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(device);
        return string.Create(CultureInfo.CurrentCulture, $"Paired {device.PairedUtc.ToLocalTime():d MMM yyyy}, {PairingText.LastSeen(device.LastSeenUtc, now)}");
    }
}
