using System.Globalization;
using System.Net;
using Microsoft.Net.Http.Headers;
using NeonSift.Contracts;

namespace NeonSift.Web;

/// <summary>
/// Serves thumbnails and the map's pictures on the web host's own origin by fetching them from the engine. The
/// engine listens on loopback only, so a browser on another device cannot reach it, and a
/// page on this origin loading pictures from another would be cross-origin. The browser's
/// cache does the rest: the engine marks thumbnails immutable and that is passed through. A picture
/// of the map it marks as one to ask about again each time, so that the map turned off at the computer is off here too.
/// </summary>
internal static class ThumbnailForwarder
{
    /// <summary>Name of the <see cref="HttpClient"/> that points at the engine.</summary>
    public const string EngineClient = "engine-thumbnails";

    /// <summary>Name of an <see cref="HttpClient"/> that points at the engine and carries no token of this host's.</summary>
    public const string AnonymousEngineClient = "engine-anonymous";

    // Only these are copied to the browser; nothing else the engine says is forwarded.
    private static readonly string[] s_passThrough =
        [HeaderNames.CacheControl, HeaderNames.ETag, HeaderNames.LastModified, HeaderNames.RetryAfter];

    private static readonly string[] s_thumbnails = ["image/jpeg"];
    private static readonly string[] s_tiles = ["image/png", "image/jpeg"];

    public static IEndpointRouteBuilder MapThumbnails(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/thumbs/{key}", ForwardThumbnailAsync);
        routes.MapGet("/map/tiles/{zoom:int}/{x:int}/{y:int}", ForwardTileAsync);
        return routes;
    }

    private static Task ForwardThumbnailAsync(string key, HttpContext context, IHttpClientFactory clients)
    {
        // The key is the only part of the request that reaches the engine's address, and only
        // in the exact form the engine hands out.
        if (!ThumbnailKeys.IsWellFormed(key))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        return ForwardAsync($"api/v1/thumbs/{key}", s_thumbnails, context, clients);
    }

    private static Task ForwardTileAsync(int zoom, int x, int y, HttpContext context, IHttpClientFactory clients)
    {
        // Three numbers, and only those of a place on the map.
        if (!MapTileAddress.IsOnMap(zoom, x, y))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        return ForwardAsync(string.Create(CultureInfo.InvariantCulture, $"api/v1/map/tiles/{zoom}/{x}/{y}"), s_tiles, context, clients);
    }

    private static async Task ForwardAsync(string address, string[] kinds, HttpContext context, IHttpClientFactory clients)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);

        // A paired device's pictures are fetched as that device, in place of this host's own
        // token, so the engine refuses them the moment the device is removed.
        if (context.DeviceToken() is { } device)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", device);
        }
        if (context.Request.Headers.IfNoneMatch is { Count: > 0 } ifNoneMatch)
        {
            request.Headers.TryAddWithoutValidation(HeaderNames.IfNoneMatch, (IEnumerable<string?>)ifNoneMatch);
        }

        HttpResponseMessage response;
        try
        {
            response = await clients.CreateClient(EngineClient)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
        }
        catch (HttpRequestException)
        {
            // The engine is not running or is restarting.
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "5";
            return;
        }

        using (response)
        {
            // 200, 304, 404 and 503 mean the same to the browser as they do here, and so does 409,
            // the map being off. Anything else is the engine's trouble, not something to show as a picture.
            context.Response.StatusCode = response.StatusCode is
                HttpStatusCode.OK or HttpStatusCode.NotModified or HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable
                    or HttpStatusCode.Unauthorized or HttpStatusCode.Conflict
                    ? (int)response.StatusCode
                    : StatusCodes.Status502BadGateway;

            foreach (var name in s_passThrough)
            {
                if (response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values))
                {
                    context.Response.Headers[name] = values.ToArray();
                }
            }

            if (response.StatusCode == HttpStatusCode.OK)
            {
                // Said as one of the kinds there are, whatever the engine says.
                var kind = response.Content.Headers.ContentType?.MediaType;
                context.Response.ContentType = kinds.Contains(kind) ? kind : kinds[0];
                context.Response.Headers.XContentTypeOptions = "nosniff";
                context.Response.ContentLength = response.Content.Headers.ContentLength;
                await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            }
        }
    }
}
