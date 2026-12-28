using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace NeonSift.Engine.Api;

/// <summary>
/// The code a device is paired with. One at a time, for a few minutes, good once, and kept
/// in memory only: a restart forgets it, which is the safe way round. Six digits are few,
/// so guesses are counted twice over. One address gets a handful of wrong guesses at a code
/// and is then refused whatever it sends, so one misbehaving machine on the network can
/// neither go on guessing nor take the code away from the person pairing. All the wrong
/// guesses together, from however many addresses, withdraw the code after a few more;
/// whoever is at the engine's machine asks for another.
/// </summary>
internal sealed class PairingCodes(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>Wrong codes from one address after which that address is refused for the current code.</summary>
    public const int WrongGuessesPerAddress = 5;

    /// <summary>Wrong codes from everywhere after which the current code is withdrawn.</summary>
    public const int WrongGuessesAllowed = 20;

    private readonly Lock _gate = new();
    private byte[]? _code;
    private DateTimeOffset _expires;
    private int _wrong;

    // Never more entries than wrong guesses allowed in all: the code goes before it can grow.
    private readonly Dictionary<IPAddress, int> _wrongFrom = [];

    /// <summary>Makes a new code. Any earlier one stops working.</summary>
    public (string Code, DateTimeOffset ExpiresUtc) Create()
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        lock (_gate)
        {
            _code = Encoding.ASCII.GetBytes(code);
            _expires = time.GetUtcNow() + Lifetime;
            _wrong = 0;
            _wrongFrom.Clear();
            return (code, _expires);
        }
    }

    /// <summary>True once, for the current code, before it expires. Spaces and dashes in what was typed are ignored.</summary>
    /// <param name="given">What was typed.</param>
    /// <param name="from">
    /// The address the guess came from, as the connection has it. This machine's own
    /// addresses (the owner, and the web host passing on a browser's guess, which keeps its
    /// own count by browser address) and an unknown one are not counted singly, only in all.
    /// </param>
    public bool TryRedeem(string? given, IPAddress? from = null)
    {
        var address = from is null || IPAddress.IsLoopback(from) ? null : from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from;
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

            // An address that has used up its guesses is refused without a look at what it
            // sent, the right code included, and without counting against the code.
            var wrongFromHere = 0;
            if (address is not null && _wrongFrom.TryGetValue(address, out wrongFromHere) && wrongFromHere >= WrongGuessesPerAddress)
            {
                return false;
            }

            // In constant time for the length given, so a wrong guess says nothing about how wrong.
            if (!CryptographicOperations.FixedTimeEquals(typed, _code))
            {
                if (address is not null)
                {
                    _wrongFrom[address] = wrongFromHere + 1;
                }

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
