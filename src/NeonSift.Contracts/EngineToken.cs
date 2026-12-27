using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace NeonSift.Contracts;

/// <summary>
/// The secret a host shares with the engine it talks to. The engine listens on loopback,
/// which every program on the machine can reach; the token is what tells the hosts that
/// belong to it from everything else. Whoever starts the engine makes one for that launch
/// and gives it to the engine and to its own HTTP clients, and to nothing else: it is never
/// sent to a browser or a web view, logged, or kept on disk.
/// </summary>
public static class EngineToken
{
    /// <summary>The configuration key the engine and its hosts read it from (<c>Engine__Token</c> as an environment variable).</summary>
    public const string ConfigurationKey = "Engine:Token";

    /// <summary>The shortest token the engine accepts: anything shorter is a mistake, not a secret.</summary>
    public const int MinimumLength = 32;

    /// <summary>A new token: 256 random bits as text.</summary>
    public static string Create() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>Makes <paramref name="http"/> send the token with every request. Does nothing when there is none.</summary>
    public static void Apply(HttpClient http, string? token)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (!string.IsNullOrEmpty(token))
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }
}
