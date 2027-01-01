using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using NeonSift.Contracts;

namespace NeonSift.Engine.Api;

/// <summary>Who a request comes from, once the gate has let it in.</summary>
internal enum Caller
{
    /// <summary>A host on this machine holding this launch's token: the app, the web host, the dev loop.</summary>
    Owner,

    /// <summary>A paired device, with its own token. It may look and search, and nothing else.</summary>
    Device,
}

/// <summary>
/// Decides who may call the API (design 6.3). Loopback alone keeps other machines out; it
/// does not keep out other programs on this one, so the hosts that start the engine hold a
/// token for this launch. A paired device holds a token of its own, good on either listener
/// and for looking only. The LAN listener, when it is on, takes device tokens and the
/// pairing claim and nothing else: the launch token is refused there, so nothing that can
/// change the library is reachable from the network. Health checks stay open on loopback,
/// so whoever started the engine can tell "not up yet" from "wrong token"; they say nothing
/// about the library.
/// </summary>
internal static partial class TokenGate
{
    /// <summary>
    /// What the engine prints, followed by its address, once it is listening. A supervisor
    /// that asked for a port chosen by the system (<c>http://127.0.0.1:0</c>) reads it from here.
    /// </summary>
    public const string ListeningMark = "NEONSIFT-LISTENING ";

    /// <summary>The one call a device can make before it has a token.</summary>
    public const string ClaimPath = "/api/v1/pairing/claim";

    private const string Scheme = "Bearer ";
    private static readonly object s_callerKey = new();

    /// <summary>Who the gate decided this request is from. Owner for a request the gate did not look at (a path outside the API).</summary>
    public static Caller Caller(this HttpContext context) => context.Items.TryGetValue(s_callerKey, out var caller) && caller is Caller known ? known : Api.Caller.Owner;

    /// <summary>The paired device a request is from; null for the owner.</summary>
    public static long? DeviceId(this HttpContext context) => context.Items.TryGetValue(s_deviceKey, out var id) ? id as long? : null;

    private static readonly object s_deviceKey = new();

    /// <summary>
    /// What a device may call: reading the library, searching it, its pictures and the
    /// status stream. Listed, not excluded, so an endpoint added later is the owner's until
    /// someone decides otherwise.
    /// </summary>
    /// <remarks>
    /// "Reading" is what the device asks for, not a promise that nothing is written. Asking
    /// for a thumbnail whose file has gone from the cache marks that photo to have its
    /// thumbnail made again and wakes the scan that makes it, for a device as for the owner.
    /// That is meant: it repairs what the device is looking at, is found by a key from the
    /// catalog and takes no path, and without it a paired device would see a gap that only
    /// someone at the computer could fill.
    /// Under <c>/assets/</c> are one photo's details, the cameras and file types there are, and
    /// the folders inside a folder. The last says no more than the details of the photos in
    /// them already do: it is read from the catalog, never the disk.
    /// Under <c>/map</c> are whether the map is on and its pictures. A device has no other way to
    /// them: it asks the engine so that it needs no internet access and so that there is one
    /// switch, which stays with the owner. A tile the engine has not kept makes it ask
    /// the map's server, which the owner agreed to; the device chooses only which square of the
    /// map, never an address, and is told the server's name and not the address, which may hold a key.
    /// </remarks>
    public static bool DeviceMay(string method, PathString path)
    {
        var value = path.Value ?? "";
        if (HttpMethods.IsPost(method))
        {
            // Both only read: what is asked is too long for an address.
            return value is "/api/v1/search" or "/api/v1/map/groups";
        }

        // Albums and tags are listed and never changed: only the GET of each list is here (design 12, decision 11).
        return HttpMethods.IsGet(method) && (value is "/api/v1/system" or "/api/v1/volumes" or "/api/v1/roots" or "/api/v1/assets" or "/api/v1/albums" or "/api/v1/tags"
            or "/api/v1/ingestion/status" or "/api/v1/ingestion/events" or "/api/v1/devices/me" or "/api/v1/map"
            || value.StartsWith("/api/v1/assets/", StringComparison.Ordinal)
            || value.StartsWith("/api/v1/thumbs/", StringComparison.Ordinal)
            || value.StartsWith("/api/v1/map/tiles/", StringComparison.Ordinal));
    }

    /// <exception cref="InvalidOperationException">A token is configured and is too short to be one.</exception>
    public static void UseTokenGate(this WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("NeonSift.Engine.Api.TokenGate");
        var configured = app.Configuration[EngineToken.ConfigurationKey];
        if (string.IsNullOrEmpty(configured))
        {
            // Development, tests and benchmarks start the engine by hand. Said at every such start.
            LogOpen(logger);
        }
        else if (configured.Length < EngineToken.MinimumLength)
        {
            throw new InvalidOperationException(
                $"{EngineToken.ConfigurationKey} is set but shorter than {EngineToken.MinimumLength} characters. The engine will not start with a token that short.");
        }
        else
        {
            LogClosed(logger);
        }

        if (app.Services.GetRequiredService<LanOptions>().CertificateReplaced is { } why)
        {
            LogCertificateReplaced(logger, why);
        }

        var launch = string.IsNullOrEmpty(configured) ? null : Encoding.UTF8.GetBytes(configured);
        var lan = app.Services.GetRequiredService<LanOptions>();
        var devices = app.Services.GetRequiredService<DeviceRegistry>();

        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var fromLan = lan.IsLan(context);
            if (!request.Path.StartsWithSegments("/api"))
            {
                // Health checks, for whoever started the engine. Not for the network.
                if (fromLan)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                await next(context).ConfigureAwait(false);
                return;
            }

            if (HttpMethods.IsPost(request.Method) && request.Path.Equals(ClaimPath, StringComparison.Ordinal))
            {
                // Not a caller yet. The code in the body is what it is judged on.
                await next(context).ConfigureAwait(false);
                return;
            }

            var bearer = Bearer(request);

            // The owner: this launch's token, or none where none was set, and never from the network.
            if (!fromLan && (launch is null ? bearer.IsEmpty : Matches(bearer, launch)))
            {
                context.Items[s_callerKey] = Api.Caller.Owner;
                await next(context).ConfigureAwait(false);
                return;
            }

            if (devices.Find(bearer) is not { } deviceId)
            {
                // No detail: a caller without a token learns nothing, not even that there is one.
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            if (!DeviceMay(request.Method, request.Path))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            context.Items[s_callerKey] = Api.Caller.Device;
            context.Items[s_deviceKey] = deviceId;

            // Listed as open first, then asked about once more. A removal either finds this
            // request in the list and ends it, or was finished before the second look and is
            // seen there. Looked up only once, a removal between the look and the listing
            // would leave this request, and an event stream is a long one, running.
            using (devices.Track(deviceId, context))
            {
                if (devices.Find(Bearer(request)) != deviceId)
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                await devices.SeenAsync(deviceId, context.RequestAborted).ConfigureAwait(false);
                await next(context).ConfigureAwait(false);
            }
        });
    }

    private static ReadOnlySpan<char> Bearer(HttpRequest request)
    {
        var header = request.Headers.Authorization;
        return header.Count == 1 && header[0] is { } value && value.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            ? value.AsSpan(Scheme.Length)
            : [];
    }

    private static bool Matches(ReadOnlySpan<char> given, byte[] expected)
    {
        // Compared in constant time for the length given, so a wrong guess says nothing about how wrong.
        Span<byte> bytes = stackalloc byte[DeviceRegistry.MaxTokenLength * 3];
        return given.Length is > 0 and <= DeviceRegistry.MaxTokenLength
            && Encoding.UTF8.TryGetBytes(given, bytes, out var written)
            && CryptographicOperations.FixedTimeEquals(bytes[..written], expected);
    }

    /// <summary>Prints where the engine is listening, once it is. Nothing is printed under a test server, which has no address.</summary>
    public static void AnnounceAddress(this WebApplication app) => app.Lifetime.ApplicationStarted.Register(() =>
    {
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
        // The loopback one: it is the app that reads this, and the app is on this machine.
        if (addresses?.FirstOrDefault(address => address.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) is { } address)
        {
            Console.Out.WriteLine(ListeningMark + address);
            Console.Out.Flush();
        }
    });

    [LoggerMessage(Level = LogLevel.Warning, Message = "No Engine:Token is set: the API answers any program on this machine. The NeonSift app and the Aspire dev loop always set one")]
    private static partial void LogOpen(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A new LAN certificate was made because {Why}. Its fingerprint has changed: a browser on another device will warn again, and the Devices screen shows the new one")]
    private static partial void LogCertificateReplaced(ILogger logger, string why);

    [LoggerMessage(Level = LogLevel.Information, Message = "The API answers only requests that carry this launch's token")]
    private static partial void LogClosed(ILogger logger);
}
