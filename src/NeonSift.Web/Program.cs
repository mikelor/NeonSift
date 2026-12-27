using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.UI;
using NeonSift.UI.Services;
using NeonSift.Web;
using NeonSift.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// "engine" is resolved by Aspire service discovery during development.
var engine = new Uri("https+http://engine");

// This launch's secret, from whoever started the engine and this host. It stays on this
// side: pages are rendered here and thumbnails are fetched here, so no browser is sent it.
var token = builder.Configuration[EngineToken.ConfigurationKey];

// The browser cannot reach the engine, so thumbnails are addressed on this host ("thumbs/",
// relative to the page's base) and forwarded.
builder.Services.AddHttpClient<INeonSiftClient, NeonSiftHttpClient>(
    (http, _) =>
    {
        http.BaseAddress = engine;
        EngineToken.Apply(http, token);
        return new NeonSiftHttpClient(http, thumbnailBase: "thumbs/");
    });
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
    .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

builder.Services.AddNeonSiftUi();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseAntiforgery();

app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(UiAssembly.Assembly);

app.MapThumbnails();

app.MapDefaultEndpoints();

app.Run();

/// <summary>Entry point; public so tests can host the web app in-process.</summary>
public partial class Program;
