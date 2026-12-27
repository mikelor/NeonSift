using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NeonSift.Client;

namespace SpikeApp;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
			});

		builder.Services.AddMauiBlazorWebView();

		// Aspire: service discovery, resilience and OpenTelemetry for the MAUI app.
		builder.AddServiceDefaults();

		// "engine" is the resource name in the AppHost; the address arrives through configuration.
		builder.Services.AddHttpClient<INeonSiftClient, NeonSiftHttpClient>(client =>
			client.BaseAddress = new Uri("https+http://engine"));

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
