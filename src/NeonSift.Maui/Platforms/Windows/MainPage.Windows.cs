using Microsoft.AspNetCore.Components.WebView;
using NeonSift.Maui.Services;

namespace NeonSift.Maui;

public partial class MainPage
{
    partial void Attach(IServiceProvider services, BlazorWebViewInitializedEventArgs e) =>
        services.GetRequiredService<ThumbnailBridge>().Attach(e.WebView.CoreWebView2);
}
