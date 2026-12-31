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
public sealed record FirewallRule(bool Allows, FirewallNets Nets, string? Program, IReadOnlyList<(int First, int Last)> Ports, bool FromPolicy = false)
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
        var (active, inbound, named, elsewhere) = (false, false, false, false);
        var nets = FirewallNets.None;
        string? program = null;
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
            ? new(allow, nets == FirewallNets.None ? FirewallNets.All : nets, program, ports, fromPolicy)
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
/// <param name="ShutByRule">Those of <paramref name="Shut"/> where a rule blocks it, which no rule allowing it can undo.</param>
/// <param name="Fixable">Whether a rule this app adds would open what is shut: not where everything is blocked, or policy blocks it.</param>
/// <param name="Allowed">Every kind of network a rule of the program's own allows it on, here now or not: kept when its rules are replaced.</param>
public sealed record FirewallCheck(FirewallNets Open, FirewallNets Shut, FirewallNets ShutByRule, bool Fixable, FirewallNets Allowed)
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
    /// rule speaks of is blocked unless the firewall was told otherwise.
    /// </summary>
    public static FirewallCheck Look(IEnumerable<FirewallNet> current, IEnumerable<FirewallRule> rules, string program, int port)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(program);
        var about = rules.Where(rule => rule.Covers(program, port)).ToList();
        var (open, shut, byRule, fixable) = (FirewallNets.None, FirewallNets.None, FirewallNets.None, true);

        foreach (var net in current)
        {
            var here = about.Where(rule => rule.Nets.HasFlag(net.Net)).ToList();
            var blocks = here.Where(rule => !rule.Allows).ToList();
            if (!net.On || (!net.BlocksAll && blocks.Count == 0 && (net.LetsInUnlessBlocked || here.Count > 0)))
            {
                open |= net.Net;
                continue;
            }

            shut |= net.Net;
            if (net.BlocksAll)
            {
                fixable = false;
            }
            else if (blocks.Count > 0)
            {
                byRule |= net.Net;
                // Only a block that names this program, and that policy did not set, is ours to take away.
                fixable &= blocks.All(rule => rule.Names(program) && !rule.FromPolicy);
            }
        }

        var own = about.Where(rule => rule.Names(program)).ToList();
        var allowed = own.Where(rule => rule.Allows).Aggregate(FirewallNets.None, (nets, rule) => nets | rule.Nets)
            & ~own.Where(rule => !rule.Allows).Aggregate(FirewallNets.None, (nets, rule) => nets | rule.Nets);
        return new(open, shut, byRule, shut != FirewallNets.None && fixable, allowed);
    }

    /// <summary>
    /// The command that lets the program answer where it is stopped now: one rule, for that
    /// program, for TCP, on those kinds of network. Where a rule of the program's own blocks
    /// it, its rules are replaced by that one, which keeps the networks it was allowed on.
    /// Null when there is nothing this app can do, or the program's path could not be
    /// given to the command safely.
    /// </summary>
    /// <param name="systemFolder">Windows' System32 folder: the tools are run from there by their full path, never found by name.</param>
    public static FirewallCommand? Fix(FirewallCheck check, string program, string systemFolder)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(systemFolder);
        if (!check.Fixable || program.Contains('"', StringComparison.Ordinal))
        {
            return null;
        }

        var netsh = Path.Combine(systemFolder, "netsh.exe");
        var replace = check.ShutByRule != FirewallNets.None;
        var add = $"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{program}\" protocol=TCP profile={Profiles(replace ? check.Shut | check.Allowed : check.Shut)}";
        if (!replace)
        {
            return new(netsh, add);
        }

        // Two steps under one permission need the command prompt, which reads %NAME% even
        // between quotes: a path with a percent sign is not given to it.
        return program.Contains('%', StringComparison.Ordinal) || systemFolder.Contains('%', StringComparison.Ordinal)
            ? null
            : new(Path.Combine(systemFolder, "cmd.exe"), $"/d /s /c \"\"{netsh}\" advfirewall firewall delete rule name=all dir=in program=\"{program}\" & \"{netsh}\" {add}\"");
    }

    /// <summary>The kinds of network as the firewall's own tool takes them.</summary>
    private static string Profiles(FirewallNets nets) => string.Join(',', Each(nets).Select(net => net.ToString().ToLowerInvariant()));

    /// <summary>Each single kind of network in a set, in Windows' order.</summary>
    public static IEnumerable<FirewallNets> Each(FirewallNets nets) =>
        new[] { FirewallNets.Domain, FirewallNets.Private, FirewallNets.Public }.Where(net => nets.HasFlag(net));
}
