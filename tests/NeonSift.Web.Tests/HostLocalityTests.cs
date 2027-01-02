using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace NeonSift.Web.Tests;

/// <summary>
/// Who may name a folder path. The engine sees every call from the web host as local, so
/// this decision in the web host is the only one there is.
/// </summary>
public sealed class HostLocalityTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("192.168.1.20", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("fe80::1", false)]
    [InlineData("::ffff:192.168.1.20", false)]
    [InlineData("0.0.0.0", false)]
    public void Only_a_connection_from_this_machine_is_local(string address, bool expected) =>
        Assert.Equal(expected, HostLocality.IsOnEngineMachine(IPAddress.Parse(address)));

    [Fact]
    public void An_unknown_caller_is_refused() => Assert.False(HostLocality.IsOnEngineMachine(null));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public async Task The_add_folder_form_is_sent_to_a_browser_on_this_machine(string remote)
    {
        using var engine = new EmptyEngine();
        using var factory = Host(engine, remote);
        using var browser = factory.CreateClient();

        var html = await browser.GetStringAsync("/folders", TestContext.Current.CancellationToken);

        Assert.Contains("Add a folder", html, StringComparison.Ordinal);
        Assert.Contains("id=\"ns-path\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Open NeonSift there to add one", html, StringComparison.Ordinal);
    }

    // What a paired browser on another device is sent instead is in DeviceGateTests.
    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData(null)]
    public async Task With_lan_access_off_no_page_at_all_is_sent_anywhere_else(string? remote)
    {
        using var engine = new EmptyEngine();
        using var factory = Host(engine, remote);
        using var browser = factory.CreateClient();

        using var response = await browser.GetAsync("/folders", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    private static WebApplicationFactory<Program> Host(EmptyEngine engine, string? remote) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseSetting("services:engine:http:0", "http://engine.test:5310");
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient("INeonSiftClient").ConfigurePrimaryHttpMessageHandler(() => engine);
            services.AddSingleton<IStartupFilter>(ComesFrom.Address(remote));
        });
    });

    /// <summary>An engine with nothing in it.</summary>
    private sealed class EmptyEngine : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    request.RequestUri!.AbsolutePath == "/api/v1/roots/watching" ? """{"isOn":true,"isOffBySetting":false}""" : "[]",
                    System.Text.Encoding.UTF8, "application/json"),
            });
    }
}
