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

/// <summary>What the Devices screen says about Windows Firewall while access from other devices is on.</summary>
/// <param name="Problem">That the firewall is in the way, and where; null when it is not.</param>
/// <param name="Button">The label of the button that lets NeonSift through; null when there is nothing to fix, or nothing this app can fix.</param>
/// <param name="Note">What the button does, where the setting is when the app cannot change it, or what else to look at when the firewall is not in the way.</param>
public sealed record FirewallView(string? Problem, string? Button, string Note);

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

    /// <summary>The button that lets NeonSift through Windows Firewall.</summary>
    public const string AllowButton = "Allow through Windows Firewall";

    /// <summary>On that button while Windows asks and the rule is added.</summary>
    public const string Allowing = "Waiting for Windows…";

    /// <summary>Said when the person answered No to Windows' question.</summary>
    public const string NotAllowed = "Nothing was changed.";

    /// <summary>Said when Windows would not say how its firewall is set.</summary>
    public const string FirewallUnread = "NeonSift could not check Windows Firewall. If a phone gets no answer, look in Windows Security, under Firewall & network protection.";

    /// <summary>Said when the firewall is not as it was when the button was shown: nothing is run on what is no longer so.</summary>
    public const string FirewallMoved = "Windows Firewall or the network changed a moment ago, so nothing was done. This screen now shows how it is.";

    private const string PublicAdvice =
        "Windows treats a Public network as one not to trust, such as a café's, and NeonSift does not open those. If this network is your own, " +
        "set it to Private in Windows Settings, under Network & internet, then open this screen again.";

    /// <summary>
    /// What to say about Windows Firewall: nothing a phone shows tells a person that the
    /// firewall is why "the computer did not answer", so this screen does.
    /// </summary>
    /// <param name="canFix">Whether the app has a command that opens what it may open.</param>
    public static FirewallView Firewall(FirewallCheck check, bool canFix)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (!check.Blocked)
        {
            // Not "lets them through": another firewall may be doing the stopping, with this one off.
            return new(null, null,
                "Windows Firewall is not stopping paired devices. If a phone still gets no answer, check that it is on the same network as this computer, " +
                "and that a VPN or another security program on this computer is not in the way.");
        }

        var shut = Networks(check.Shut);
        var problem = check.Open == FirewallNets.None
            ? $"Windows Firewall is stopping other devices from reaching NeonSift. This computer is on {shut} now, where NeonSift is not let through, so a phone gets no answer."
            : $"Windows Firewall lets other devices reach NeonSift on {Networks(check.Open)} but not on {shut}, and this computer is on both now. A phone on {shut} gets no answer.";
        var left = check.Shut & ~check.Fixable;
        if (check.Fixable != FirewallNets.None && canFix)
        {
            return new(problem, AllowButton,
                $"Windows asks for an administrator's permission. NeonSift then adds one rule: its engine may answer devices on the same local network, on {Networks(check.Fixable)}. " +
                "No other program is let through, and no rule is removed or changed." +
                (left == FirewallNets.None ? "" : $" It leaves {Networks(left)} as it is. {Why(check, left)}"));
        }

        return new(problem, null, check.Fixable != FirewallNets.None
            ? "NeonSift cannot add the rule from here. NeonSift's engine can be allowed in Windows Security, under Firewall & network protection."
            : Why(check, left));
    }

    /// <summary>Why this app does not open a kind of network, and where the person can.</summary>
    private static string Why(FirewallCheck check, FirewallNets left) =>
        check.LocalRulesIgnored
            ? "This computer is set, by whoever looks after it, to ignore firewall rules made on it, so NeonSift cannot add one. They can allow NeonSift's engine."
        : (left & check.BlocksAll) != FirewallNets.None
            ? "Windows is set to block all incoming connections there. That is changed in Windows Security, under Firewall & network protection."
        : (left & check.ShutByRule) != FirewallNets.None
            ? "A firewall rule blocks it" + (check.Blocking.Count == 0 ? "" : " (" + string.Join(", ", check.Blocking.Select(name => $"\"{name}\"")) + ")") +
              ", and NeonSift removes no rules. Windows adds such a rule when its question about a program is closed or answered No. It is removed in " +
              "Windows Defender Firewall with Advanced Security, under Inbound Rules, or by whoever looks after this computer."
        : PublicAdvice;

    /// <summary>
    /// Said once Windows was asked to change the firewall, from what was read afterwards:
    /// what is so now, not what was hoped.
    /// </summary>
    /// <param name="now">The firewall as read after the change; null when it could not be read.</param>
    /// <param name="failed">Whether the command said it failed.</param>
    /// <param name="was">The networks the button was to open.</param>
    /// <param name="log">Where what went wrong is written.</param>
    public static string Allowed(FirewallCheck? now, bool failed, FirewallNets was, string log)
    {
        return now is null ? (failed ? $"Windows Firewall could not be changed. {log}" : "Windows Firewall was changed, but NeonSift could not read it again.")
            : (now.Shut & was) != FirewallNets.None ? (failed ? $"Windows Firewall could not be changed. {log}" : "Windows Firewall was changed, but it still stops other devices on " + Networks(now.Shut & was) + ".")
            : now.Blocked ? "Windows Firewall now lets paired devices reach NeonSift on " + Networks(was) + "."
            : "Windows Firewall now lets paired devices reach NeonSift.";
    }

    /// <summary>"a Private network", "Private and Public networks": the kinds as Windows names them.</summary>
    private static string Networks(FirewallNets nets)
    {
        var names = Presentation.Firewall.Each(nets).Select(net => net.ToString()).ToList();
        return names.Count == 1 ? $"a {names[0]} network" : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1] + " networks";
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
