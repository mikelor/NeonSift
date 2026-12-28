using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NeonSift.Web.Tests;

/// <summary>
/// With access from other devices off, what the web host really listens on: a real Kestrel
/// listener set up by the web host's own code, asked from this machine's other addresses.
/// The case with access on is not run here, since a listener beyond this machine makes
/// Windows ask the person at the keyboard about the firewall.
/// </summary>
public sealed class ListenerTests
{
    [Fact]
    public async Task With_access_from_other_devices_off_the_web_host_answers_on_this_machine_and_on_no_other_address()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration["urls"] = "http://127.0.0.1:0";
        var lan = WebLan.AddTo(builder);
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
        var others =
            from nic in NetworkInterface.GetAllNetworkInterfaces()
            where nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
            from one in nic.GetIPProperties().UnicastAddresses
            where one.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(one.Address)
            select one.Address;
        foreach (var address in others)
        {
            // Another program may by chance hold the same port there: only our own answer counts.
            string? answer = null;
            try
            {
                answer = await http.GetStringAsync(new Uri($"http://{address}:{only.Port}/"), TestContext.Current.CancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
            }

            Assert.False(answer == marker, $"The web host answered on {address}, which is not this machine alone.");
        }
    }
}
