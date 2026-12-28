using NeonSift.UI.Services;

namespace NeonSift.Maui;

public static partial class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
#endif

        builder.Services.AddSingleton(TimeProvider.System);
        AddPlatform(builder.Services);
        builder.Services.AddNeonSiftUi();

        return builder.Build();
    }

    /// <summary>
    /// What differs by platform, which is where the library is: on Windows the app's own
    /// engine on this machine, on Android an engine on another machine that this phone is
    /// paired with. Either way the screens get an <c>INeonSiftClient</c> and nothing else.
    /// </summary>
    private static partial void AddPlatform(IServiceCollection services);
}
