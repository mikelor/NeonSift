using System.Net;

namespace NeonSift.Web;

/// <summary>Decides whether a browser is on the machine the engine runs on.</summary>
public static class HostLocality
{
    /// <summary>
    /// True only for a connection known to come from this machine. The web host runs beside
    /// the engine and calls it over loopback, so the engine cannot tell a browser on the LAN
    /// from one on this machine: this is the check that keeps a remote browser from naming a
    /// folder path. An unknown address is therefore refused, not trusted.
    /// <para>
    /// It looks at the connection itself and no forwarded header, so the web host must not
    /// sit behind a reverse proxy or a port forward on the same machine: every browser would
    /// then arrive from loopback and be taken for local.
    /// </para>
    /// </summary>
    public static bool IsOnEngineMachine(IPAddress? remote) => remote is not null && IPAddress.IsLoopback(remote);

    /// <summary>
    /// Whether the name a browser asked for is one that can only mean this machine:
    /// <c>localhost</c>, a name under it, or a loopback address.
    /// <para>
    /// A connection from loopback is not enough by itself. A page on any web site can have
    /// its own name answer with 127.0.0.1 (DNS rebinding); the person's browser then reaches
    /// this host over loopback, and that page's scripts could read the library and name
    /// folders. Such a request still carries the site's name, and is refused for it.
    /// </para>
    /// </summary>
    public static bool IsThisMachinesName(string? host) =>
        host is { Length: > 0 }
        && (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address)));
}
