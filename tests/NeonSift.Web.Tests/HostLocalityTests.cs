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
    [InlineData("127.0.0.1", true)]
    [InlineData("192.168.1.20", false)]
    [InlineData(null, false)]
    public async Task The_add_folder_form_is_only_sent_to_a_browser_on_this_machine(string? remote, bool expected)
    {
        using var engine = new EmptyEngine();
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("services:engine:http:0", "http://engine.test:5310");
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient("INeonSiftClient").ConfigurePrimaryHttpMessageHandler(() => engine);
                services.AddSingleton<IStartupFilter>(new RemoteAddress(remote is null ? null : IPAddress.Parse(remote)));
            });
        });
        using var browser = factory.CreateClient();

        var html = await browser.GetStringAsync("/folders", TestContext.Current.CancellationToken);

        Assert.Contains("Add a folder", html, StringComparison.Ordinal);
        Assert.Equal(expected, html.Contains("id=\"ns-path\"", StringComparison.Ordinal));
        Assert.Equal(!expected, html.Contains("Open NeonSift there to add one", StringComparison.Ordinal));
    }

    /// <summary>Plays the address the browser's connection comes from.</summary>
    private sealed class RemoteAddress(IPAddress? address) : IStartupFilter
    {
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

    /// <summary>An engine with nothing in it.</summary>
    private sealed class EmptyEngine : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json"),
            });
    }
}
