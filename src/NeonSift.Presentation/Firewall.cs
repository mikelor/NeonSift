using System.Globalization;

namespace NeonSift.Presentation;

/// <summary>The kinds of network Windows Firewall keeps separate rules for. The numbers are Windows' own.</summary>
[Flags]
public enum FirewallNets
{
    /// <summary>None of them.</summary>
    None = 0,

    /// <summary>A network of an organization's domain.</summary>
    Domain = 1,

    /// <summary>A network the person told Windows to trust, such as the one at home.</summary>
    Private = 2,

    /// <summary>A network Windows was not told to trust, such as a café's.</summary>
    Public = 4,

    /// <summary>All three.</summary>
    All = Domain | Private | Public,
}

/// <summary>One rule of Windows Firewall that can bear on a program answering on a TCP port.</summary>
/// <param name="Allows">True for a rule that lets connections in, false for one that blocks them.</param>
/// <param name="Nets">The kinds of network it holds on.</param>
/// <param name="Program">The program it is about; null for a rule about any program.</param>
/// <param name="Ports">The ports it is about, as first and last of each range; empty for any port.</param>
/// <param name="FromPolicy">Whether the computer's administrator set it through policy, where this app cannot change it.</param>
/// <param name="Name">What Windows lists it as.</param>
/// <param name="Narrowed">Whether it holds only for some addresses, other than "the local network": such an allowance may not reach a phone.</param>
public sealed record FirewallRule(
    bool Allows, FirewallNets Nets, string? Program, IReadOnlyList<(int First, int Last)> Ports, bool FromPolicy = false, string? Name = null, bool Narrowed = false)
{
    /// <summary>
    /// Reads a rule as Windows keeps it: a version, then <c>Name=Value</c> parts between
    /// bars. Null for a rule that says nothing about a desktop program answering on TCP: one
    /// that is switched off, is about outgoing connections or another protocol, or belongs to
    /// a Windows service or a Store app.
    /// </summary>
    public static FirewallRule? Parse(string text, bool fromPolicy = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        bool? allows = null;
        var (active, inbound, named, elsewhere, narrowed) = (false, false, false, false, false);
        var nets = FirewallNets.None;
        string? program = null, name = null;
        var ports = new List<(int, int)>();

        foreach (var part in text.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = part.IndexOf('=', StringComparison.Ordinal);
            if (at <= 0)
            {
                continue;       // the version
            }

            var value = part[(at + 1)..];
            switch (part[..at])
            {
                case "Action":
                    allows = value.Equals("Allow", StringComparison.OrdinalIgnoreCase) ? true
                        : value.Equals("Block", StringComparison.OrdinalIgnoreCase) ? false
                        : null;
                    break;
                case "Active":
                    active = value.Equals("TRUE", StringComparison.OrdinalIgnoreCase);
                    break;
                case "Dir":
                    inbound = value.Equals("In", StringComparison.OrdinalIgnoreCase);
                    break;
                case "Protocol" when value != "6":
                    return null;
                case "Profile":
                    nets |= Enum.TryParse<FirewallNets>(value, ignoreCase: true, out var net) ? net : FirewallNets.None;
                    break;
                case "App":
                    program = value;
                    break;
                case "Name":
                    name = value;
                    break;
                case "RA4" or "RA6" or "RA42" or "RA62":
                    narrowed |= !value.Equals("LocalSubnet", StringComparison.OrdinalIgnoreCase);
                    break;
                case "Svc" or "AppPkgId" or "LUOwn":
                    return null;
                case "LPort" or "LPort2_10":
                    named = true;
                    if (Range(value) is { } range)
                    {
                        ports.Add(range);
                    }
                    else
                    {
                        elsewhere = true;       // a port by a name of Windows' own, such as RPC: never ours
                    }

                    break;
            }
        }

        return allows is { } allow && active && inbound && !(named && elsewhere && ports.Count == 0)
            ? new(allow, nets == FirewallNets.None ? FirewallNets.All : nets, program, ports, fromPolicy, name, narrowed)
            : null;
    }

    /// <summary>Whether the rule is about this program answering on this port.</summary>
    public bool Covers(string program, int port) =>
        (Program is null || Names(program)) && (Ports.Count == 0 || Ports.Any(range => port >= range.First && port <= range.Last));

    /// <summary>Whether the rule names this very program. Windows does not tell capitals apart in a path.</summary>
    public bool Names(string program) => string.Equals(Program, program, StringComparison.OrdinalIgnoreCase);

    private static (int, int)? Range(string value)
    {
        var dash = value.IndexOf('-', StringComparison.Ordinal);
        var (first, last) = dash < 0 ? (value, value) : (value[..dash], value[(dash + 1)..]);
        return int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var from)
            && int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var to)
            ? (from, to)
            : null;
    }
}

/// <summary>How Windows Firewall is set for one kind of network this computer is on now.</summary>
/// <param name="Net">The kind of network.</param>
/// <param name="On">Whether the firewall is on for it.</param>
/// <param name="BlocksAll">Whether it is set to block every incoming connection, allowed programs too.</param>
/// <param name="LetsInUnlessBlocked">Whether a connection no rule speaks of is let in. Windows blocks those unless told otherwise.</param>
public sealed record FirewallNet(FirewallNets Net, bool On, bool BlocksAll = false, bool LetsInUnlessBlocked = false);

/// <summary>Whether Windows Firewall lets other devices reach a program, on the networks this computer is on now.</summary>
/// <param name="Open">The kinds of network it is let through on.</param>
/// <param name="Shut">The kinds of network it is stopped on.</param>
/// <param name="Fixable">Those of <paramref name="Shut"/> that one added rule would open, and that this app will open: never a Public network.</param>
/// <param name="BlocksAll">Those of <paramref name="Shut"/> where the firewall blocks every incoming connection.</param>
/// <param name="ShutByRule">Those of <paramref name="Shut"/> where a rule blocks it, which no rule allowing it can undo.</param>
/// <param name="Blocking">The names of the rules that block it, as Windows lists them.</param>
/// <param name="LocalRulesIgnored">Whether policy has Windows ignore rules made on this computer, so adding one would do nothing.</param>
public sealed record FirewallCheck(
    FirewallNets Open, FirewallNets Shut, FirewallNets Fixable, FirewallNets BlocksAll, FirewallNets ShutByRule, IReadOnlyList<string> Blocking, bool LocalRulesIgnored)
{
    /// <summary>Whether a device on some network this computer is on cannot get through.</summary>
    public bool Blocked => Shut != FirewallNets.None;
}

/// <summary>A command that changes Windows Firewall, to be run with an administrator's permission.</summary>
/// <param name="File">The program to run.</param>
/// <param name="Arguments">What it is given.</param>
public sealed record FirewallCommand(string File, string Arguments);

/// <summary>
/// Whether Windows Firewall is why a paired phone gets no answer, and the command that lets
/// it through. Windows asks about a program once, the first time it listens; an answer
/// given then for one kind of network (or closing the question) is easy to forget, and what
/// a phone sees afterwards is only that the computer does not answer.
/// </summary>
public static class Firewall
{
    /// <summary>The name of the rule this app adds, as Windows lists it.</summary>
    public const string RuleName = "NeonSift (access from other devices)";

    /// <summary>
    /// What the rules mean for a program answering on a port, on each kind of network this
    /// computer is on. As Windows decides it: a firewall that is off lets everything in, one
    /// that blocks all lets nothing in, a rule that blocks beats one that allows, and what no
    /// rule speaks of is blocked unless the firewall was told otherwise. An allowance for
    /// some addresses only is not counted, since the phone may not be among them.
    /// </summary>
    /// <param name="localRulesIgnored">
    /// Whether policy has Windows ignore the rules made on this computer: then only the
    /// rules policy set count, and a rule this app adds would open nothing.
    /// </param>
    public static FirewallCheck Look(IEnumerable<FirewallNet> current, IEnumerable<FirewallRule> rules, string program, int port, bool localRulesIgnored = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(program);
        var about = rules.Where(rule => (rule.FromPolicy || !localRulesIgnored) && rule.Covers(program, port)).ToList();
        var (open, shut, fixable, blocksAll, byRule) = (FirewallNets.None, FirewallNets.None, FirewallNets.None, FirewallNets.None, FirewallNets.None);
        var blocking = new List<string>();

        foreach (var net in current)
        {
            var here = about.Where(rule => rule.Nets.HasFlag(net.Net)).ToList();
            var blocks = here.Where(rule => !rule.Allows).ToList();
            if (!net.On || (!net.BlocksAll && blocks.Count == 0 && (net.LetsInUnlessBlocked || here.Any(rule => !rule.Narrowed))))
            {
                open |= net.Net;
                continue;
            }

            shut |= net.Net;
            if (net.BlocksAll)
            {
                blocksAll |= net.Net;
            }
            else if (blocks.Count > 0)
            {
                byRule |= net.Net;
                blocking.AddRange(blocks.Select(rule => rule.Name).OfType<string>());
            }
            else if (!localRulesIgnored && net.Net != FirewallNets.Public)
            {
                // A Public network is one Windows was told not to trust. Opening it is the
                // person's own doing, in Windows, and never a side effect of one button here.
                fixable |= net.Net;
            }
        }

        return new(open, shut, fixable, blocksAll, byRule, blocking.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), localRulesIgnored);
    }

    /// <summary>
    /// The command that lets the program answer where it is stopped and this app may open
    /// it: one rule, for that program, on that TCP port, from the local network only, on
    /// those kinds of network. It removes and changes no rule. Null when there is nothing
    /// this app will do, or the program's path could not be given to the command safely.
    /// </summary>
    /// <param name="systemFolder">Windows' System32 folder: the tool is run from there by its full path, never found by name.</param>
    public static FirewallCommand? Fix(FirewallCheck check, string program, int port, string systemFolder)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(systemFolder);
        return check.Fixable == FirewallNets.None || program.Any(letter => letter == '"' || char.IsControl(letter))
            ? null
            : new(
                Path.Combine(systemFolder, "netsh.exe"),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{program}\" protocol=TCP localport={port} remoteip=LocalSubnet profile={Profiles(check.Fixable)}"));
    }

    /// <summary>The kinds of network as the firewall's own tool takes them.</summary>
    private static string Profiles(FirewallNets nets) => string.Join(',', Each(nets).Select(net => net.ToString().ToLowerInvariant()));

    /// <summary>Each single kind of network in a set, in Windows' order.</summary>
    public static IEnumerable<FirewallNets> Each(FirewallNets nets) =>
        new[] { FirewallNets.Domain, FirewallNets.Private, FirewallNets.Public }.Where(net => nets.HasFlag(net));
}
