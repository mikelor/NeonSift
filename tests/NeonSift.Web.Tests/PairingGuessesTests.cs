using System.Net;

namespace NeonSift.Web.Tests;

public class PairingGuessesTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static IPAddress Address(int last) => new([192, 168, 4, (byte)last]);

    [Fact]
    public void An_address_waits_after_its_wrong_codes_and_may_try_again_when_they_have_expired()
    {
        var clock = new Clock();
        var guesses = new PairingGuesses(clock);
        for (var i = 0; i < PairingGuesses.Allowed; i++)
        {
            Assert.True(guesses.MayTry(Address(20)));
            guesses.Wrong(Address(20));
        }

        Assert.False(guesses.MayTry(Address(20)));
        Assert.True(guesses.MayTry(Address(21)));

        clock.Now += PairingGuesses.Window;

        Assert.True(guesses.MayTry(Address(20)));
    }

    // Forgetting removes entries from the dictionary while walking it. That is allowed since
    // .NET Core 3.0; this holds it to that with many entries expiring in one pass, some kept.
    [Fact]
    public void Many_addresses_expiring_at_once_are_all_forgotten_and_the_rest_are_kept()
    {
        var clock = new Clock();
        var guesses = new PairingGuesses(clock);
        for (var last = 1; last <= 100; last++)
        {
            for (var i = 0; i < PairingGuesses.Allowed; i++)
            {
                guesses.Wrong(Address(last));
            }
        }

        clock.Now += PairingGuesses.Window - TimeSpan.FromSeconds(1);
        for (var last = 101; last <= 150; last++)
        {
            for (var i = 0; i < PairingGuesses.Allowed; i++)
            {
                guesses.Wrong(Address(last));
            }
        }

        clock.Now += TimeSpan.FromSeconds(1);

        for (var last = 1; last <= 100; last++)
        {
            Assert.True(guesses.MayTry(Address(last)));
        }

        for (var last = 101; last <= 150; last++)
        {
            Assert.False(guesses.MayTry(Address(last)));
        }
    }
}
