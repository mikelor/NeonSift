using System.Globalization;
using Microsoft.AspNetCore.Components.WebView.Maui;
using Microsoft.Extensions.Logging;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Maui.Services;

/// <summary>
/// Gets thumbnails, previews and the map's pictures into the web view without the page ever holding the
/// computer's address or this phone's token. The page asks for pictures at an address that
/// does not exist (<see cref="Base"/>); the web view hands those requests to this class
/// before they reach the network, and it fetches the picture with the app's own client,
/// which is held to the paired computer's certificate. The Windows app does the same with
/// WebView2's own API.
/// </summary>
internal sealed partial class ThumbnailBridge(RemoteConnection connection, MapTileRequests tiles, ILogger<ThumbnailBridge> logger)
{
    /// <summary>
    /// Where the page loads pictures from. Reserved never to resolve (RFC 6761), and never
    /// asked of the network: every request under it is answered here.
    /// </summary>
    public const string Base = "https://thumbs.neonsift.invalid/";

    /// <summary>Where the page loads the map's pictures from: the same, one folder down.</summary>
    public const string MapBase = Base + "map/";

    private static readonly Dictionary<string, string> s_headers = Headers("image/jpeg");

    // Nearly all of them are. One that is a JPEG is shown all the same: a browser looks at a picture to see which kind it is.
    private static readonly Dictionary<string, string> s_mapHeaders = Headers("image/png");

    private static Dictionary<string, string> Headers(string kind) => new()
    {
        ["Content-Type"] = kind,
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

        // The key, or the three numbers of a picture of the map, is the only part of the page's request that reaches the computer, and only
        // in the exact form the engine hands out.
        args.Handled = true;
        var isMap = uri.StartsWith(MapBase, StringComparison.Ordinal);
        var number = 0L;
        if (isMap && uri.IndexOf('?', StringComparison.Ordinal) is > 0 and var mark)
        {
            // The page's own number for the request: it stays here, and is what the page gives it up by.
            uri = long.TryParse(uri.AsSpan(mark + 1), NumberStyles.None, CultureInfo.InvariantCulture, out number) ? uri[..mark] : Base;
        }

        var address = isMap
            ? uri.Length > MapBase.Length && MapTileAddress.TryRead(uri.AsSpan(MapBase.Length), out var tile) ? string.Create(CultureInfo.InvariantCulture, $"api/v1/map/tiles/{tile.Zoom}/{tile.X}/{tile.Y}") : null
            : ThumbnailKeys.IsWellFormed(uri.AsSpan(Base.Length)) ? $"api/v1/thumbs/{uri[Base.Length..]}" : null;
        if (!string.Equals(args.Method, "GET", StringComparison.OrdinalIgnoreCase) || address is null)
        {
            args.SetResponse(404, "Not Found");
            return;
        }

        // The answer's status has to be given now, before the picture is fetched. A picture
        // that cannot be fetched is an empty answer, which the page shows as a missing one.
        args.SetResponse(200, "OK", isMap ? s_mapHeaders : s_headers, isMap ? FetchTileAsync(number, address) : FetchAsync(address));
    }

    // One that the page has left is given up, here and so at the computer: no picture of the map is asked of its
    // server with nobody waiting for it.
    private async Task<Stream?> FetchTileAsync(long number, string address)
    {
        try
        {
            return await tiles.RunAsync(number, leaving => FetchAsync(address, leaving)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Stream.Null;
        }
    }

    // The web view gives no way to hear that the page stopped wanting a picture. For a thumbnail that
    // does no harm; for one of the map the page says so itself. The whole picture is read before it is handed over: these are
    // thumbnails and previews, tens to hundreds of kilobytes.
    private async Task<Stream?> FetchAsync(string address, CancellationToken leaving = default)
    {
        try
        {
            using var response = await connection.Client.GetAsync(new Uri(address, UriKind.Relative), leaving).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? new MemoryStream(await response.Content.ReadAsByteArrayAsync(leaving).ConfigureAwait(false))
                : Stream.Null;
        }
        catch (OperationCanceledException) when (leaving.IsCancellationRequested)
        {
            return Stream.Null;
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
