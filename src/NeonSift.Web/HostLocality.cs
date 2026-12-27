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
}
