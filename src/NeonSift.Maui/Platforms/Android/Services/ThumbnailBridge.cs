using Microsoft.AspNetCore.Components.WebView.Maui;
using Microsoft.Extensions.Logging;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Maui.Services;

/// <summary>
/// Gets thumbnails and previews into the web view without the page ever holding the
/// computer's address or this phone's token. The page asks for pictures at an address that
/// does not exist (<see cref="Base"/>); the web view hands those requests to this class
/// before they reach the network, and it fetches the picture with the app's own client,
/// which is held to the paired computer's certificate. The Windows app does the same with
/// WebView2's own API.
/// </summary>
internal sealed partial class ThumbnailBridge(RemoteConnection connection, ILogger<ThumbnailBridge> logger)
{
    /// <summary>
    /// Where the page loads pictures from. Reserved never to resolve (RFC 6761), and never
    /// asked of the network: every request under it is answered here.
    /// </summary>
    public const string Base = "https://thumbs.neonsift.invalid/";

    private static readonly Dictionary<string, string> s_headers = new()
    {
        ["Content-Type"] = "image/jpeg",
        ["X-Content-Type-Options"] = "nosniff",

        // Nothing of the library is kept on the phone: a picture is fetched again when it is
        // shown again, and forgetting the computer leaves none behind. It also keeps the
        // empty answer given for a picture that could not be fetched from being reused.
        ["Cache-Control"] = "no-store",
    };

    public void Attach(BlazorWebView webView) => webView.WebResourceRequested += OnRequested;

    private void OnRequested(object? sender, WebViewWebResourceRequestedEventArgs args)
    {
        var uri = args.Uri.AbsoluteUri;
        if (!uri.StartsWith(Base, StringComparison.Ordinal))
        {
            return;
        }

        // The key is the only part of the page's request that reaches the computer, and only
        // in the exact form the engine hands out.
        args.Handled = true;
        var key = uri[Base.Length..];
        if (!string.Equals(args.Method, "GET", StringComparison.OrdinalIgnoreCase) || !ThumbnailKeys.IsWellFormed(key))
        {
            args.SetResponse(404, "Not Found");
            return;
        }

        // The answer's status has to be given now, before the picture is fetched. A picture
        // that cannot be fetched is an empty answer, which the page shows as a missing one.
        args.SetResponse(200, "OK", s_headers, FetchAsync(key));
    }

    // The web view gives no way to hear that the page stopped wanting a picture, so there is
    // nothing to cancel with. The whole picture is read before it is handed over: these are
    // thumbnails and previews, tens to hundreds of kilobytes.
    private async Task<Stream?> FetchAsync(string key)
    {
        try
        {
            using var response = await connection.Client.GetAsync(new Uri($"api/v1/thumbs/{key}", UriKind.Relative)).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? new MemoryStream(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false))
                : Stream.Null;
        }
        catch (HttpRequestException)
        {
            // The computer stopped answering; the connection has noted it and the screen says so.
            return Stream.Null;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            LogFailed(ex);
            return Stream.Null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A picture could not be handed to the page")]
    private partial void LogFailed(Exception exception);
}
