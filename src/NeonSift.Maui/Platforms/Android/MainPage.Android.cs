using Microsoft.AspNetCore.Components.WebView;
using NeonSift.Client;
using NeonSift.Maui.Services;

namespace NeonSift.Maui;

public partial class MainPage
{
    // The same two grounds as neonsift.css: --ns-night and --ns-ground.
    private static readonly Color s_night = Color.FromArgb("#0B1220");
    private static readonly Color s_ground = Color.FromArgb("#1a1a1b");

    partial void Attach(IServiceProvider services, BlazorWebViewInitializedEventArgs e)
    {
        services.GetRequiredService<ThumbnailBridge>().Attach(blazorWebView);

        // What this page paints is what shows behind the phone's bars at the top and bottom.
        // It follows the screen in the web view: Night under the pairing and waiting
        // screens, the app's gray under the photographs. The page lives as long as the app
        // does, as the connection does, so nothing is unhooked.
        var connection = services.GetRequiredService<RemoteConnection>();
        connection.Changed += () => Dispatcher.Dispatch(() => PaintBars(connection));
        PaintBars(connection);
    }

    private void PaintBars(RemoteConnection connection) =>
        BackgroundColor = connection.ShowsLibrary ? s_ground : s_night;
}
