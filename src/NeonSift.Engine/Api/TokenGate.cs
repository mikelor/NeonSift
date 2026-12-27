using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using NeonSift.Contracts;

namespace NeonSift.Engine.Api;

/// <summary>
/// Closes the API to everything but the hosts that were given this launch's token (design
/// 6.3). Loopback alone keeps other machines out; it does not keep out other programs on
/// this one. Health checks stay open, so whoever started the engine can tell "not up yet"
/// from "wrong token"; they say nothing about the library.
/// </summary>
internal static partial class TokenGate
{
    /// <summary>
    /// What the engine prints, followed by its address, once it is listening. A supervisor
    /// that asked for a port chosen by the system (<c>http://127.0.0.1:0</c>) reads it from here.
    /// </summary>
    public const string ListeningMark = "NEONSIFT-LISTENING ";

    private const string Scheme = "Bearer ";

    /// <exception cref="InvalidOperationException">A token is configured and is too short to be one.</exception>
    public static void UseTokenGate(this WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("NeonSift.Engine.Api.TokenGate");
        var configured = app.Configuration[EngineToken.ConfigurationKey];
        if (string.IsNullOrEmpty(configured))
        {
            // Development, tests and benchmarks start the engine by hand. Said at every such start.
            LogOpen(logger);
            return;
        }

        if (configured.Length < EngineToken.MinimumLength)
        {
            throw new InvalidOperationException(
                $"{EngineToken.ConfigurationKey} is set but shorter than {EngineToken.MinimumLength} characters. The engine will not start with a token that short.");
        }

        var expected = Encoding.UTF8.GetBytes(configured);
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api") && !Carries(context.Request, expected))
            {
                // No detail: a caller without the token learns nothing, not even that there is one.
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            await next(context).ConfigureAwait(false);
        });

        LogClosed(logger);
    }

    private static bool Carries(HttpRequest request, byte[] expected)
    {
        var header = request.Headers.Authorization;
        if (header.Count != 1 || header[0] is not { } value || !value.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Compared in constant time for the length given, so a wrong guess says nothing about how wrong.
        var given = value.AsSpan(Scheme.Length);
        Span<byte> bytes = given.Length <= 256 ? stackalloc byte[Encoding.UTF8.GetMaxByteCount(given.Length)] : [];
        return given.Length <= 256
            && Encoding.UTF8.TryGetBytes(given, bytes, out var written)
            && CryptographicOperations.FixedTimeEquals(bytes[..written], expected);
    }

    /// <summary>Prints where the engine is listening, once it is. Nothing is printed under a test server, which has no address.</summary>
    public static void AnnounceAddress(this WebApplication app) => app.Lifetime.ApplicationStarted.Register(() =>
    {
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses?.FirstOrDefault() is { } address)
        {
            Console.Out.WriteLine(ListeningMark + address);
            Console.Out.Flush();
        }
    });

    [LoggerMessage(Level = LogLevel.Warning, Message = "No Engine:Token is set: the API answers any program on this machine. The NeonSift app and the Aspire dev loop always set one")]
    private static partial void LogOpen(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "The API answers only requests that carry this launch's token")]
    private static partial void LogClosed(ILogger logger);
}
