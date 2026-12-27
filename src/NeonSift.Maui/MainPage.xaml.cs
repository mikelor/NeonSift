using Microsoft.AspNetCore.Components.WebView;
using NeonSift.Maui.Services;

namespace NeonSift.Maui;

public partial class MainPage : ContentPage
{
    public MainPage()
    {
        InitializeComponent();
    }

    private void OnWebViewInitialized(object? sender, BlazorWebViewInitializedEventArgs e)
    {
        var services = Handler?.MauiContext?.Services ?? throw new InvalidOperationException("The page has no services yet.");
        services.GetRequiredService<ThumbnailBridge>().Attach(e.WebView.CoreWebView2);
    }
}
