using NeonSift.Client;
using NeonSift.UI;
using NeonSift.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// "engine" is resolved by Aspire service discovery during development.
builder.Services.AddHttpClient<INeonSiftClient, NeonSiftHttpClient>(client =>
    client.BaseAddress = new Uri("https+http://engine"));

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

app.MapDefaultEndpoints();

app.Run();
