using System.Security.Cryptography;
using System.Text;

namespace NeonSift.Engine.Api;

/// <summary>
/// The code a device is paired with. One at a time, for a few minutes, good once, and kept
/// in memory only: a restart forgets it, which is the safe way round. Six digits are few,
/// so guesses are counted and the code is withdrawn after a handful; whoever is at the
/// engine's machine asks for another.
/// </summary>
internal sealed class PairingCodes(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>Wrong codes after which the current code is withdrawn.</summary>
    public const int WrongGuessesAllowed = 5;

    private readonly Lock _gate = new();
    private byte[]? _code;
    private DateTimeOffset _expires;
    private int _wrong;

    /// <summary>Makes a new code. Any earlier one stops working.</summary>
    public (string Code, DateTimeOffset ExpiresUtc) Create()
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        lock (_gate)
        {
            _code = Encoding.ASCII.GetBytes(code);
            _expires = time.GetUtcNow() + Lifetime;
            _wrong = 0;
            return (code, _expires);
        }
    }

    /// <summary>True once, for the current code, before it expires. Spaces and dashes in what was typed are ignored.</summary>
    public bool TryRedeem(string? given)
    {
        var typed = Encoding.UTF8.GetBytes(new string([.. (given ?? "").Where(char.IsAsciiDigit).Take(32)]));
        lock (_gate)
        {
            if (_code is null)
            {
                return false;
            }

            if (time.GetUtcNow() >= _expires)
            {
                _code = null;
                return false;
            }

            // In constant time for the length given, so a wrong guess says nothing about how wrong.
            if (!CryptographicOperations.FixedTimeEquals(typed, _code))
            {
                if (++_wrong >= WrongGuessesAllowed)
                {
                    _code = null;
                }

                return false;
            }

            _code = null;
            return true;
        }
    }
}
