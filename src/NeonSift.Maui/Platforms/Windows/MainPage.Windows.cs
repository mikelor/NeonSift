using Microsoft.AspNetCore.Components.WebView;
using NeonSift.Maui.Services;

namespace NeonSift.Maui;

public partial class MainPage
{
    partial void Attach(IServiceProvider services, BlazorWebViewInitializedEventArgs e)
    {
        // Between the web view being made and its page arriving it paints its own default
        // colour, which is white: Night instead, as the page behind it and the first screen are.
        e.WebView.DefaultBackgroundColor = global::Windows.UI.Color.FromArgb(0xFF, 0x0B, 0x12, 0x20);
        services.GetRequiredService<ThumbnailBridge>().Attach(e.WebView.CoreWebView2);
    }
}
