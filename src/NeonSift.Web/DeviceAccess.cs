using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using NeonSift.Client;
using NeonSift.Contracts;

namespace NeonSift.Web;

/// <summary>Whether the web host listens for other devices. The same switch as the engine's, read from the same place.</summary>
internal sealed class WebLan
{
    public const string EnabledKey = "Engine:Lan:Enabled";
    public const string PortKey = "Web:LanPort";
    public const string DataDirectoryKey = "Engine:DataDirectory";
    public const int DefaultPort = 7321;

    public bool Enabled { get; init; }

    public int Port { get; init; } = DefaultPort;

    /// <summary>Why the certificate kept from before was not used at this start; null when it was, or there was none.</summary>
    public string? CertificateReplaced { get; private set; }

    /// <summary>
    /// Adds the LAN listener when LAN access is on; otherwise changes nothing, and the web
    /// host listens where it was told to, which is this machine only.
    /// </summary>
    public static WebLan AddTo(WebApplicationBuilder builder)
    {
        var lan = new WebLan
        {
            Enabled = builder.Configuration.GetValue(EnabledKey, false),
            Port = builder.Configuration.GetValue(PortKey, DefaultPort),
        };
        if (lan.Port is < 1 or > 65535)
        {
            throw new InvalidOperationException($"{PortKey} is {lan.Port}; a LAN port is a number from 1 to 65535.");
        }

        builder.Services.AddSingleton(lan);
        if (!lan.Enabled)
        {
            return lan;
        }

        // The same certificate as the engine's LAN listener, so a person compares one fingerprint.
        var directory = builder.Configuration[DataDirectoryKey] is { Length: > 0 } configured
            ? Environment.ExpandEnvironmentVariables(configured)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeonSift");
        var certificate = LanCertificate.GetOrCreate(Path.GetFullPath(directory), out var replaced);
        lan.CertificateReplaced = replaced;

        // Naming a listener in code replaces the addresses given in configuration, so those
        // are restated. Anything among them that is not this machine alone is refused.
        var loopback = LanCertificate.LoopbackUrls(builder.Configuration["urls"], "http://localhost:5320");
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            foreach (var url in loopback)
            {
                var secure = url.Scheme == Uri.UriSchemeHttps;
                void Configure(ListenOptions listener)
                {
                    if (secure)
                    {
                        listener.UseHttps();
                    }
                }

                if (string.Equals(url.Host, "localhost", StringComparison.OrdinalIgnoreCase))
                {
                    kestrel.ListenLocalhost(url.Port, Configure);
                }
                else
                {
                    kestrel.Listen(IPAddress.Parse(url.Host.Trim('[', ']')), url.Port, Configure);
                }
            }

            kestrel.ListenAnyIP(lan.Port, listener => listener.UseHttps(certificate));
        });

        return lan;
    }
}

/// <summary>What the gate does with a request from another device.</summary>
public enum GateAnswer
{
    /// <summary>Let it through.</summary>
    Allow,

    /// <summary>Let it through once the engine has said the device is still paired.</summary>
    AllowIfStillPaired,

    /// <summary>Send the browser to the pairing page.</summary>
    Pair,

    /// <summary>Refuse it: 401, nothing else.</summary>
    Refuse,
}

/// <summary>
/// Stands between a browser on another device and everything the web host serves. Such a
/// browser gets the pairing page and the files that page needs; the rest waits until it has
/// paired. A browser on the engine's machine is not looked at.
/// </summary>
public static partial class DeviceGate
{
    public const string CookieName = "__Host-neonsift-device";
    public const string PairPath = "/pair";

    private static readonly object s_tokenKey = new();

    /// <summary>The paired device's token for this request, when the gate found one. Never for a local browser.</summary>
    public static string? DeviceToken(this HttpContext context) => context.Items.TryGetValue(s_tokenKey, out var token) ? token as string : null;

    /// <param name="path">The request's path.</param>
    /// <param name="hasToken">Whether the browser sent a device cookie this host could read.</param>
    /// <param name="wantsPage">Whether the request is a browser asking for a page (a GET that accepts HTML).</param>
    public static GateAnswer Decide(PathString path, bool hasToken, bool wantsPage)
    {
        // The pairing page, its stylesheet and the framework's scripts: nothing of the library.
        if (path.Equals(PairPath, StringComparison.Ordinal)
            || path.StartsWithSegments("/_content", StringComparison.Ordinal)
            || path.StartsWithSegments("/_framework", StringComparison.Ordinal))
        {
            return GateAnswer.Allow;
        }

        if (!hasToken)
        {
            return wantsPage ? GateAnswer.Pair : GateAnswer.Refuse;
        }

        // Pictures and the live connection reach the engine with the device's token on every
        // use, and the engine refuses a removed device there. Pages are checked here first,
        // so a removed device is shown the pairing page and not a screen full of errors.
        return path.StartsWithSegments("/thumbs", StringComparison.Ordinal) || path.StartsWithSegments("/map/tiles", StringComparison.Ordinal)
            || path.StartsWithSegments("/_blazor", StringComparison.Ordinal)
            ? GateAnswer.Allow
            : wantsPage ? GateAnswer.AllowIfStillPaired : GateAnswer.Refuse;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A new LAN certificate was made because {Why}. Its fingerprint has changed: a browser on another device will warn again, and the Devices screen shows the new one")]
    private static partial void LogCertificateReplaced(ILogger logger, string why);

    public static IApplicationBuilder UseDeviceGate(this WebApplication app)
    {
        var protector = app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("NeonSift.Web.DeviceCookie.v1");
        var lan = app.Services.GetRequiredService<WebLan>();
        if (lan.CertificateReplaced is { } why)
        {
            LogCertificateReplaced(app.Logger, why);
        }

        return app.Use(async (context, next) =>
        {
            if (HostLocality.IsOnEngineMachine(context.Connection.RemoteIpAddress))
            {
                // The owner, but only under a name that means this machine (HostLocality).
                if (!HostLocality.IsThisMachinesName(context.Request.Host.Host))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                await next(context);
                return;
            }

            // Nothing from here is shown inside another site's page.
            context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
            context.Response.Headers.XFrameOptions = "DENY";

            if (!lan.Enabled)
            {
                // Not reachable while the host listens on loopback only. Refused all the same,
                // so a port forward or proxy put in front of it opens nothing.
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            var token = Read(context, protector);
            var wantsPage = HttpMethods.IsGet(context.Request.Method)
                && context.Request.Headers.Accept.Any(value => value is not null && value.Contains("text/html", StringComparison.OrdinalIgnoreCase));

            switch (Decide(context.Request.Path, token is not null, wantsPage))
            {
                case GateAnswer.Allow:
                    break;

                case GateAnswer.AllowIfStillPaired:
                    bool? paired;
                    try
                    {
                        paired = await IsPairedAsync(context, token!);
                    }
                    catch (HttpRequestException)
                    {
                        paired = null;
                    }

                    if (paired is null)
                    {
                        // The engine is starting or restarting. Not a reason to forget the device.
                        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                        context.Response.Headers.RetryAfter = "5";
                        return;
                    }

                    if (paired is false)
                    {
                        context.Response.Cookies.Delete(CookieName, CookieOptions());
                        context.Response.Redirect(PairPath);
                        return;
                    }

                    break;

                case GateAnswer.Pair:
                    context.Response.Redirect(PairPath);
                    return;

                default:
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
            }

            if (token is not null)
            {
                context.Items[s_tokenKey] = token;
            }

            await next(context);
        });
    }

    private static async Task<bool> IsPairedAsync(HttpContext context, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/devices/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await context.RequestServices.GetRequiredService<IHttpClientFactory>()
            .CreateClient(ThumbnailForwarder.EngineClient).SendAsync(request, context.RequestAborted);
        return response.StatusCode == HttpStatusCode.OK;
    }

    private static string? Read(HttpContext context, IDataProtector protector)
    {
        if (context.Request.Cookies[CookieName] is not { Length: > 0 and < 4096 } cookie)
        {
            return null;
        }

        try
        {
            return protector.Unprotect(cookie);
        }
        catch (CryptographicException)
        {
            // Not ours, or from before this host's keys were replaced: the same as no cookie.
            return null;
        }
    }

    private static CookieOptions CookieOptions() => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        IsEssential = true,
    };

    /// <summary>The pairing page and its form. Plain HTML: nothing interactive is served to a browser that has not paired.</summary>
    public static void MapPairing(this WebApplication app)
    {
        var protector = app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("NeonSift.Web.DeviceCookie.v1");
        var guesses = new PairingGuesses(app.Services.GetService<TimeProvider>() ?? TimeProvider.System);

        app.MapGet(PairPath, (HttpContext context) =>
            HostLocality.IsOnEngineMachine(context.Connection.RemoteIpAddress)
                ? Results.Redirect("/")
                : Page(problem: null, name: ""));

        // No antiforgery token: there is no session to ride on before pairing, and what the
        // form does is spend a code the person has to have read off the other screen.
        app.MapPost(PairPath, async (HttpContext context, IHttpClientFactory clients) =>
        {
            if (HostLocality.IsOnEngineMachine(context.Connection.RemoteIpAddress))
            {
                return Results.Redirect("/");
            }

            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            var name = form["name"].ToString();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = DeviceLabel(context.Request.Headers.UserAgent.ToString());
            }

            // An address that has sent too many wrong codes gets the same answer without the
            // engine being asked, so it cannot use up the code's guesses for everyone else.
            const string Refused = "That code is not right, or it has run out. Ask for a new one on the computer NeonSift runs on.";
            if (!guesses.MayTry(context.Connection.RemoteIpAddress))
            {
                return Page(Refused, name, StatusCodes.Status403Forbidden);
            }

            PairedDevice? paired;
            try
            {
                var engine = new NeonSiftHttpClient(clients.CreateClient(ThumbnailForwarder.AnonymousEngineClient));
                paired = await engine.ClaimPairingAsync(form["code"].ToString(), name, context.RequestAborted);
            }
            catch (HttpRequestException)
            {
                return Page("NeonSift is not answering on the computer it runs on. Try again in a moment.", name, StatusCodes.Status503ServiceUnavailable);
            }

            if (paired is null)
            {
                guesses.Wrong(context.Connection.RemoteIpAddress);
                return Page(Refused, name, StatusCodes.Status403Forbidden);
            }

            var options = CookieOptions();
            options.Expires = DateTimeOffset.UtcNow.AddYears(1);
            context.Response.Cookies.Append(CookieName, protector.Protect(paired.Token), options);
            return Results.Redirect("/");
        }).DisableAntiforgery();
    }

    /// <summary>A name for a device that gave none, from what its browser says it is. Shown in the list of devices.</summary>
    public static string DeviceLabel(string userAgent)
    {
        var device =
            userAgent.Contains("iPhone", StringComparison.Ordinal) ? "iPhone"
            : userAgent.Contains("iPad", StringComparison.Ordinal) ? "iPad"
            : userAgent.Contains("Android", StringComparison.Ordinal) ? "Android device"
            : userAgent.Contains("Windows", StringComparison.Ordinal) ? "Windows PC"
            : userAgent.Contains("Macintosh", StringComparison.Ordinal) ? "Mac"
            : userAgent.Contains("Linux", StringComparison.Ordinal) ? "Linux PC"
            : "A device";
        return $"Browser on {(device == "A device" ? "a device" : device)}";
    }

    private static IResult Page(string? problem, string name, int status = StatusCodes.Status200OK)
    {
        var html = HtmlEncoder.Default;
        var alert = problem is null ? "" : $"<p class=\"ns-pair-problem\" role=\"alert\">{html.Encode(problem)}</p>";
        return Results.Content(
            $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
                <meta charset="utf-8" />
                <meta name="viewport" content="width=device-width, initial-scale=1.0" />
                <meta name="referrer" content="no-referrer" />
                <title>Pair this device - NeonSift</title>
                <link rel="stylesheet" href="_content/NeonSift.UI/neonsift.css" />
                <link rel="icon" href="_content/NeonSift.UI/favicon.svg" type="image/svg+xml" sizes="any" />
                <link rel="icon" href="_content/NeonSift.UI/favicon.png" type="image/png" sizes="32x32" />
            </head>
            <body>
                <main class="ns-pair">
                    <h1>Pair this device</h1>
                    <p>This is a NeonSift photo library on another computer. To look through it from here, enter the pairing code that computer is showing.</p>
                    <p class="ns-pair-where">On that computer, open NeonSift, go to <strong>Devices</strong> and choose <strong>Show a pairing code</strong>.</p>
                    {{alert}}
                    <form method="post" action="pair" autocomplete="off">
                        <label for="ns-code">Pairing code</label>
                        <input id="ns-code" name="code" class="ns-pair-code" inputmode="numeric" pattern="[0-9 \-]*" maxlength="12" required autofocus />
                        <label for="ns-name">Name for this device <span class="ns-pair-optional">(so you can tell it apart later)</span></label>
                        <input id="ns-name" name="name" maxlength="60" value="{{html.Encode(name)}}" />
                        <button type="submit" class="ns-button ns-button-primary">Pair</button>
                    </form>
                    <p class="ns-pair-detail">Pairing lets this device browse and search the library. It cannot add or remove folders, and it can be removed again from the Devices screen.</p>
                    <p class="ns-pair-detail">If your browser warned about this site's certificate on the way here, that is expected: the certificate was made on that computer. To be sure you have reached it and nothing in between, compare the certificate's SHA-256 fingerprint in the browser with the one its Devices screen shows, before you enter the code.</p>
                </main>
                <script>
                    // A scanned code arrives after the # of the address, which is never sent to a server.
                    (function () {
                        var code = decodeURIComponent(location.hash.slice(1)).replace(/[^0-9]/g, '');
                        if (code) {
                            document.getElementById('ns-code').value = code;
                            history.replaceState(null, '', location.pathname);
                            document.getElementById('ns-name').focus();
                        }
                    })();
                </script>
            </body>
            </html>
            """,
            "text/html; charset=utf-8",
            statusCode: status);
    }
}
