using System.Net;

namespace NeonSift.Web;

/// <summary>
/// Counts the wrong pairing codes each browser address has sent. The engine sees every
/// browser's guess as coming from this host, so only here can one address be told from
/// another: after a handful of wrong codes an address waits out the life of a code before it
/// is passed on again. One misbehaving machine on the network can then neither go on
/// guessing nor use up the guesses of the person who is pairing (design 6.3).
/// </summary>
internal sealed class PairingGuesses(TimeProvider time)
{
    /// <summary>Wrong codes from one address before it has to wait. The engine's own limit per address.</summary>
    public const int Allowed = 5;

    /// <summary>How long a code lasts on the engine: a wrong guess is forgotten after this.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    // A network that sends from more addresses than this is not one a household has; the
    // oldest are forgotten first, which costs a guesser nothing it could use.
    private const int MostAddresses = 512;

    private readonly Lock _gate = new();
    private readonly Dictionary<IPAddress, (int Wrong, DateTimeOffset First)> _wrong = [];

    /// <summary>Whether a code from this address is passed on to the engine at all.</summary>
    public bool MayTry(IPAddress? from)
    {
        if (Key(from) is not { } address)
        {
            return true;
        }

        lock (_gate)
        {
            Forget(time.GetUtcNow());
            return !_wrong.TryGetValue(address, out var seen) || seen.Wrong < Allowed;
        }
    }

    /// <summary>Notes that the engine refused a code from this address.</summary>
    public void Wrong(IPAddress? from)
    {
        if (Key(from) is not { } address)
        {
            return;
        }

        lock (_gate)
        {
            var now = time.GetUtcNow();
            Forget(now);
            if (!_wrong.TryGetValue(address, out var seen) && _wrong.Count >= MostAddresses)
            {
                _wrong.Remove(_wrong.MinBy(entry => entry.Value.First).Key);
            }

            _wrong[address] = (seen.Wrong + 1, seen.Wrong == 0 ? now : seen.First);
        }
    }

    // Removing from a Dictionary while walking it is allowed since .NET Core 3.0 (Remove no
    // longer invalidates enumerators); PairingGuessesTests holds it to that.
    private void Forget(DateTimeOffset now)
    {
        foreach (var (address, seen) in _wrong)
        {
            if (now - seen.First >= Window)
            {
                _wrong.Remove(address);
            }
        }
    }

    private static IPAddress? Key(IPAddress? from) => from is null ? null : from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from;
}
