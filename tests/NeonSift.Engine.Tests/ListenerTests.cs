using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NeonSift.Engine.Api;

namespace NeonSift.Engine.Tests;

/// <summary>
/// With access from other devices off, what the engine really listens on: a real Kestrel
/// listener set up by the engine's own code, asked from this machine's other addresses.
/// The case with access on is not run here, since a listener beyond this machine makes
/// Windows ask the person at the keyboard about the firewall.
/// </summary>
public sealed class ListenerTests
{
    [Fact]
    public async Task With_access_from_other_devices_off_the_engine_answers_on_loopback_and_on_no_other_address()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration["urls"] = "http://127.0.0.1:0";
        var lan = builder.AddLanListener();
        await using var app = builder.Build();
        var marker = Guid.NewGuid().ToString("N");
        app.MapGet("/", () => marker);
        await app.StartAsync(TestContext.Current.CancellationToken);

        Assert.False(lan.Enabled);
        var listening = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Select(text => new Uri(text)).ToList();
        var only = Assert.Single(listening);
        Assert.True(only.IsLoopback);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        Assert.Equal(marker, await http.GetStringAsync(only, TestContext.Current.CancellationToken));
        foreach (var address in OtherAddressesOfThisMachine())
        {
            Assert.False(await AnswersAsync(http, address, only.Port, marker), $"The engine answered on {address}, which is not loopback.");
        }
    }

    /// <summary>The addresses other devices would use for this machine.</summary>
    internal static List<IPAddress> OtherAddressesOfThisMachine() =>
    [
        .. from nic in NetworkInterface.GetAllNetworkInterfaces()
           where nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
           from one in nic.GetIPProperties().UnicastAddresses
           where one.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(one.Address)
           select one.Address,
    ];

    /// <summary>
    /// Whether our own host answers at that address. Another program may by chance hold the
    /// same port there, so an answer only counts when it is ours.
    /// </summary>
    internal static async Task<bool> AnswersAsync(HttpClient http, IPAddress address, int port, string marker)
    {
        try
        {
            return await http.GetStringAsync(new Uri($"http://{address}:{port}/"), TestContext.Current.CancellationToken) == marker;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }
}
