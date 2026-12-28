using Microsoft.AspNetCore.Components.WebView;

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
        Attach(services, e);
    }

    /// <summary>Each platform hooks its own web view up to the thumbnail bridge.</summary>
    partial void Attach(IServiceProvider services, BlazorWebViewInitializedEventArgs e);
}
