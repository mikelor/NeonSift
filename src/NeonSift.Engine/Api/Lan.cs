using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Api;

/// <summary>
/// Whether the engine listens for other devices. Off unless whoever starts the engine turns
/// it on (<c>Engine:Lan:Enabled</c>); it is a launch setting and not something the API can
/// change, so no program on this machine can open the library to the network by asking.
/// </summary>
internal sealed class LanOptions
{
    public const string EnabledKey = "Engine:Lan:Enabled";
    public const string PortKey = "Engine:Lan:Port";
    public const int DefaultPort = 7311;

    public bool Enabled { get; init; }

    public int Port { get; init; } = DefaultPort;

    /// <summary>The certificate the LAN listener presents; null when LAN access is off.</summary>
    public X509Certificate2? Certificate { get; set; }

    /// <summary>Why the certificate kept from before was not used at this start; null when it was, or there was none.</summary>
    public string? CertificateReplaced { get; set; }

    public static LanOptions FromConfiguration(IConfiguration configuration)
    {
        var port = configuration.GetValue(PortKey, DefaultPort);
        if (port is < 1 or > 65535)
        {
            throw new InvalidOperationException($"{PortKey} is {port}; a LAN port is a number from 1 to 65535.");
        }

        return new LanOptions { Enabled = configuration.GetValue(EnabledKey, false), Port = port };
    }

    /// <summary>
    /// Whether a request arrived on the LAN listener. Told by the port it arrived on: the
    /// loopback listener cannot be given this port while the LAN listener holds it.
    /// </summary>
    public bool IsLan(HttpContext context) => Enabled && context.Connection.LocalPort == Port;

    /// <summary>
    /// This machine's IPv4 addresses on networks that are up, loopback and link-local left out.
    /// Those on a network with a way out (a gateway) come first: that is the home or office
    /// network a phone is on, where a virtual machine's private switch has none.
    /// </summary>
    public static IReadOnlyList<string> LocalAddresses()
    {
        try
        {
            return InOrder(
                from nic in NetworkInterface.GetAllNetworkInterfaces()
                where nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                let properties = nic.GetIPProperties()
                let hasGateway = properties.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any))
                from unicast in properties.UnicastAddresses
                select (unicast.Address, hasGateway));
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    /// <summary>The addresses worth showing a person, the likeliest first.</summary>
    internal static IReadOnlyList<string> InOrder(IEnumerable<(IPAddress Address, bool HasGateway)> found) =>
    [
        .. found
            .Where(one => one.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(one.Address) && !one.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
            .GroupBy(one => one.Address.ToString(), StringComparer.Ordinal)
            .OrderByDescending(group => group.Any(one => one.HasGateway))
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => group.Key),
    ];
}

internal static class LanListener
{
    /// <summary>
    /// Adds the LAN listener when LAN access is on, and does nothing at all when it is off:
    /// the engine then listens where it was told to, which is loopback.
    /// </summary>
    public static LanOptions AddLanListener(this WebApplicationBuilder builder)
    {
        var lan = LanOptions.FromConfiguration(builder.Configuration);
        builder.Services.AddSingleton(lan);
        if (!lan.Enabled)
        {
            return lan;
        }

        // Naming a listener in code replaces the addresses given in configuration, so the
        // loopback ones are restated here. Anything not loopback among them is refused.
        var loopback = LanCertificate.LoopbackUrls(builder.Configuration["urls"], "http://127.0.0.1:5310");
        lan.Certificate = LanCertificate.GetOrCreate(CatalogOptions.FromConfiguration(builder.Configuration).DataDirectory, out var replaced);
        lan.CertificateReplaced = replaced;

        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            foreach (var url in loopback)
            {
                if (string.Equals(url.Host, "localhost", StringComparison.OrdinalIgnoreCase))
                {
                    kestrel.ListenLocalhost(url.Port);
                }
                else
                {
                    kestrel.Listen(IPAddress.Parse(url.Host.Trim('[', ']')), url.Port);
                }
            }

            kestrel.ListenAnyIP(lan.Port, listener =>
            {
                listener.Protocols = HttpProtocols.Http1AndHttp2;
                listener.UseHttps(lan.Certificate);
            });
        });

        return lan;
    }
}
