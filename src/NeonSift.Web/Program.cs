using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI;
using NeonSift.UI.Services;
using NeonSift.Web;
using NeonSift.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Other devices: off unless whoever starts NeonSift turns it on (design 6.3).
var lan = WebLan.AddTo(builder);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// "engine" is resolved by Aspire service discovery during development.
var engine = new Uri("https+http://engine");

// This launch's secret, from whoever started the engine and this host. It stays on this
// side: pages are rendered here and thumbnails are fetched here, so no browser is sent it.
var token = builder.Configuration[EngineToken.ConfigurationKey];

// Each screen session reaches the engine as who it is: the owner, for a browser on this
// machine, or one paired device (EngineIdentity). The session's token is put on each call
// by a handler of its own, over the shared connection handling of the named client.
//
// The browser cannot reach the engine, so thumbnails and the map's pictures are addressed on
// this host ("thumbs/" and "map/tiles/", relative to the page's base) and forwarded.
builder.Services.AddHttpClient(nameof(INeonSiftClient), http => http.BaseAddress = engine);
builder.Services.AddScoped<EngineIdentity>();
builder.Services.AddScoped<INeonSiftClient>(services =>
{
    var shared = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(nameof(INeonSiftClient));
    var http = new HttpClient(new IdentityHandler(services.GetRequiredService<EngineIdentity>()) { InnerHandler = shared }, disposeHandler: false)
    {
        BaseAddress = engine,
    };
    return new NeonSiftHttpClient(http, thumbnailBase: "thumbs/", mapTileBase: "map/tiles/");
});
builder.Services.AddSingleton(new LaunchToken(token));
// No retries on this one. The engine answers "not made yet, come back in five seconds" for a
// thumbnail it is rebuilding, and the default handler would sit on the browser's request
// through three such waits. The browser is the one that should come back.
// EXTEXP0001: RemoveAllResilienceHandlers is still marked experimental. It is the only way to
// opt one client out of the handler the service defaults add to all of them; if it changes,
// this line stops compiling and is revisited, which is the outcome wanted.
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient(ThumbnailForwarder.EngineClient, http =>
    {
        http.BaseAddress = engine;
        EngineToken.Apply(http, token);
    })
    .RemoveAllResilienceHandlers()
    // It would write each address, and that of a picture of the map is where somebody looks.
    .RemoveAllLoggers();
#pragma warning restore EXTEXP0001

// For the pairing claim, which is made on behalf of a browser that is nobody yet: it must
// not go out under this launch's token.
builder.Services.AddHttpClient(ThumbnailForwarder.AnonymousEngineClient, http => http.BaseAddress = engine);

builder.Services.AddNeonSiftUi();

var app = builder.Build();

// With access from other devices on, the one HTTPS port is theirs and its certificate was
// made here. Plain HTTP is then only ever this machine talking to itself (WebLan refuses to
// start otherwise), and sending that browser to the other port would put a certificate
// warning in front of the person who owns the library.
if (!lan.Enabled)
{
    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    app.UseHttpsRedirection();
}

// Before anything is served: a browser on another device gets the pairing page until it has paired.
app.UseDeviceGate();
app.UseAntiforgery();

app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(UiAssembly.Assembly);

app.MapThumbnails();
app.MapPairing();

app.MapDefaultEndpoints();

app.Run();

/// <summary>This launch's token for the engine; null when the engine was started without one.</summary>
public sealed record LaunchToken(string? Value)
{
    public override string ToString() => "LaunchToken";
}

/// <summary>Entry point; public so tests can host the web app in-process.</summary>
public partial class Program;
