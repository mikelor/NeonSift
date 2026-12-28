using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace NeonSift.Web.Tests;

/// <summary>
/// Plays the address a browser's connection comes from. The test server gives none, and a
/// connection from nowhere known is treated as another device.
/// </summary>
internal sealed class ComesFrom(IPAddress? address) : IStartupFilter
{
    public static ComesFrom ThisMachine => new(IPAddress.Loopback);

    public static ComesFrom Address(string? address) => new(address is null ? null : IPAddress.Parse(address));

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, following) =>
        {
            context.Connection.RemoteIpAddress = address;
            return following(context);
        });
        next(app);
    };
}
