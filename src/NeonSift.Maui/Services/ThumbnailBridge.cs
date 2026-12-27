using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using NeonSift.Contracts;
using Windows.Storage.Streams;

namespace NeonSift.Maui.Services;

/// <summary>
/// Gets thumbnails and previews into the web view without the page ever holding the
/// engine's address or token. The page asks for pictures at an address that does not exist
/// (<see cref="Base"/>); the web view hands those requests to this class before they reach
/// the network, and it fetches the picture from the engine with the app's own client. It is
/// what <c>ThumbnailForwarder</c> is for browsers.
/// </summary>
internal sealed partial class ThumbnailBridge(EngineHttp engine, ILogger<ThumbnailBridge> logger)
{
    /// <summary>
    /// Where the page loads pictures from. Reserved never to resolve (RFC 6761), and never
    /// asked of the network: every request under it is answered here.
    /// </summary>
    public const string Base = "https://thumbs.neonsift.invalid/";

    // Only these are passed on to the page; nothing else the engine says is.
    private static readonly string[] s_passThrough = ["Cache-Control", "ETag", "Last-Modified", "Retry-After"];

    public void Attach(CoreWebView2 webView)
    {
        webView.AddWebResourceRequestedFilter(Base + "*", CoreWebView2WebResourceContext.All);
        webView.WebResourceRequested += OnRequested;
    }

    // An event handler: nothing awaits it, so nothing may escape it. Every path ends in a response.
    private async void OnRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            args.Response = await AnswerAsync(sender.Environment, args.Request).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            LogFailed(ex);
            args.Response = sender.Environment.CreateWebResourceResponse(null, 500, "Internal Error", "");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task<CoreWebView2WebResourceResponse> AnswerAsync(CoreWebView2Environment environment, CoreWebView2WebResourceRequest request)
    {
        // The key is the only part of the page's request that reaches the engine, and only
        // in the exact form the engine hands out.
        var key = request.Uri.StartsWith(Base, StringComparison.Ordinal) ? request.Uri[Base.Length..] : "";
        if (!string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase) || !ThumbnailKeys.IsWellFormed(key))
        {
            return environment.CreateWebResourceResponse(null, 404, "Not Found", "");
        }

        // The web view gives no sign when the page stops wanting a picture, so there is no
        // token to pass. The wait is bounded all the same: the engine's handler gives a
        // starting engine 30 s and then fails the call, which is answered 503 below.
        HttpResponseMessage response;
        try
        {
            response = await engine.Client.GetAsync(new Uri($"api/v1/thumbs/{key}", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(true);
        }
        catch (HttpRequestException)
        {
            // The engine is starting or restarting.
            return environment.CreateWebResourceResponse(null, 503, "Service Unavailable", "Retry-After: 5");
        }

        using (response)
        {
            var status = response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable
                ? (int)response.StatusCode
                : 502;

            var headers = new StringBuilder();
            foreach (var name in s_passThrough)
            {
                if (response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values))
                {
                    headers.Append(CultureInfo.InvariantCulture, $"{name}: {string.Join(", ", values)}\r\n");
                }
            }

            if (status != 200)
            {
                return environment.CreateWebResourceResponse(null, status, "Unavailable", headers.ToString());
            }

            headers.Append("Content-Type: image/jpeg\r\nX-Content-Type-Options: nosniff");
            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(true);
            var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            return environment.CreateWebResourceResponse(stream, 200, "OK", headers.ToString());
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A picture could not be handed to the page")]
    private partial void LogFailed(Exception exception);
}
