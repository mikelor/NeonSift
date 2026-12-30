using Microsoft.Extensions.Logging;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.EngineHost;
using NeonSift.Maui.Services;
using NeonSift.WindowsApp.Services;
using NeonSift.UI.Services;

namespace NeonSift.Maui;

public static partial class MauiProgram
{
    /// <summary>How long a screen's request waits for an engine that is starting or being restarted.</summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(30);

    private static partial void AddPlatform(IServiceCollection services)
    {
        AddEngine(services);

        // The page asks for pictures at an address the web view answers itself (ThumbnailBridge).
        services.AddSingleton<INeonSiftClient>(provider =>
            new NeonSiftHttpClient(provider.GetRequiredService<EngineHttp>().Client, thumbnailBase: ThumbnailBridge.Base));
        services.AddSingleton<ThumbnailBridge>();
        services.AddSingleton<IHostShell>(provider => new WindowsShell(
            provider.GetRequiredService<ILogger<WindowsShell>>(), provider.GetService<HostSettings>(), provider.GetService<EngineSupervisor>()));
        services.AddSingleton<DriveNotifier>();
    }

    /// <summary>
    /// The engine this app talks to. Installed, it is the app's own: started here, on a port
    /// and with a token nobody else knows. Under the Aspire AppHost in development, the
    /// AppHost has started one already and hands over its address and token.
    /// </summary>
    private static void AddEngine(IServiceCollection services)
    {
        if (Environment.GetEnvironmentVariable("services__engine__http__0") is { Length: > 0 } address)
        {
            var token = Environment.GetEnvironmentVariable("Engine__Token") ?? "";
            services.AddSingleton<IEngineWatch>(new ExternalEngine(new Uri(address), token));
            services.AddSingleton(_ =>
            {
                var http = new HttpClient { BaseAddress = new Uri(address) };
                EngineToken.Apply(http, token);
                return new EngineHttp(http);
            });
            return;
        }

        services.AddSingleton(_ => new RollingLog(Path.Combine(AppPaths.DataDirectory, "logs", "engine.log")));
        services.AddSingleton(_ => new HttpClient());
        services.AddSingleton(_ => new HostSettings(AppPaths.DataDirectory));
        services.AddSingleton(provider => new EngineSupervisor(
            new EngineProcessLauncher(
                AppPaths.EnginePath, AppPaths.DataDirectory, provider.GetRequiredService<RollingLog>(), AppPaths.DevelopmentSettings, settingsNow: provider.GetRequiredService<HostSettings>().ForEngine),
            new EngineHealth(provider.GetRequiredService<HttpClient>()).IsHealthyAsync,
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<EngineSupervisor>>(),
            logPath: provider.GetRequiredService<RollingLog>().Path));
        services.AddSingleton<IEngineWatch>(provider => provider.GetRequiredService<EngineSupervisor>());
        services.AddSingleton(provider => new EngineHttp(new HttpClient(
            new EngineConnectionHandler(provider.GetRequiredService<EngineSupervisor>(), s_patience) { InnerHandler = new SocketsHttpHandler() })
        {
            BaseAddress = EngineConnectionHandler.Placeholder,

            // The event stream stays open for as long as the window does.
            Timeout = Timeout.InfiniteTimeSpan,
        }));
    }
}
