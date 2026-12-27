using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NeonSift.Contracts;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Power;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>How hard embedding may work, decided from the machine's power source and heat.</summary>
public sealed class EmbedThrottleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static (EmbedThrottle Throttle, FakePower Power, ManualClock Clock) Create(string? setting = null)
    {
        var power = new FakePower();
        var clock = new ManualClock();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [EmbedThrottle.ThrottleKey] = setting }).Build();
        return (new EmbedThrottle(power, configuration, clock, NullLogger<EmbedThrottle>.Instance), power, clock);
    }

    [Theory]
    [InlineData("Mains", 100, "Full", null)]
    [InlineData("Mains", null, "Full", null)]                    // a desktop: no thermal zones reported
    [InlineData("Battery", 100, "Gentle", "on battery")]
    [InlineData("Battery", null, "Gentle", "on battery")]
    [InlineData("BatterySaver", 100, "Held", "battery saver")]
    [InlineData("Mains", 99, "Gentle", "heat")]
    [InlineData("Mains", 51, "Gentle", "heat")]
    [InlineData("Mains", 50, "Held", "heat")]
    [InlineData("Battery", 80, "Gentle", "heat")]                 // heat is the more pressing reason
    [InlineData("BatterySaver", 30, "Held", "battery saver")]
    public void The_pace_follows_the_power_source_and_how_far_windows_is_holding_the_processor_back(
        string source, int? passiveLimit, string pace, string? reason)
    {
        Assert.Equal(
            new EmbedAllowance(Enum.Parse<EmbedPace>(pace), reason),
            EmbedThrottle.Decide(new PowerReading(Enum.Parse<PowerSource>(source), passiveLimit)));
    }

    [Fact]
    public void The_machine_is_asked_at_most_every_two_seconds_however_often_the_pipeline_asks()
    {
        var (throttle, power, clock) = Create();

        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(EmbedPace.Full, throttle.Current.Pace);
        }

        power.Reading = new PowerReading(PowerSource.BatterySaver, 100);
        clock.Advance(TimeSpan.FromSeconds(1.9));
        Assert.Equal(EmbedPace.Full, throttle.Current.Pace);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.Equal(new EmbedAllowance(EmbedPace.Held, "battery saver"), throttle.Current);
        Assert.Equal(2, power.Reads);
    }

    [Fact]
    public void Switched_off_it_never_holds_back_and_never_asks()
    {
        var (throttle, power, _) = Create("OFF");
        power.Reading = new PowerReading(PowerSource.BatterySaver, 10);

        Assert.Equal(EmbedAllowance.Full, throttle.Current);
        Assert.True(throttle.RestAsync(TimeSpan.FromSeconds(1), Token).IsCompleted);
        Assert.Equal(0, power.Reads);
    }

    [Fact]
    public void Not_being_able_to_read_the_state_is_not_a_reason_to_stop()
    {
        var (throttle, power, clock) = Create();
        power.Failure = new System.ComponentModel.Win32Exception(5);

        Assert.Equal(EmbedAllowance.Full, throttle.Current);

        power.Failure = null;
        power.Reading = new PowerReading(PowerSource.Battery, 100);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(EmbedPace.Gentle, throttle.Current.Pace);
    }

    [Fact]
    public async Task At_gentle_pace_a_photo_is_followed_by_a_rest_as_long_as_it_took_and_at_full_pace_by_none()
    {
        var (throttle, power, clock) = Create();
        Assert.True(throttle.RestAsync(TimeSpan.FromSeconds(5), Token).IsCompleted);

        power.Reading = new PowerReading(PowerSource.Battery, 100);
        clock.Advance(TimeSpan.FromSeconds(2));

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await throttle.RestAsync(TimeSpan.FromMilliseconds(120), Token);
        var rested = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        Assert.True(rested >= TimeSpan.FromMilliseconds(100), $"rested {rested.TotalMilliseconds:F0} ms");

        // A stuck inference does not earn a rest as long as itself.
        started = System.Diagnostics.Stopwatch.GetTimestamp();
        await throttle.RestAsync(TimeSpan.FromMinutes(10), Token);
        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5));

        Assert.True(throttle.RestAsync(TimeSpan.Zero, Token).IsCompleted);
    }
}

/// <summary>The pipeline under battery saver, heat and battery, with the fake model.</summary>
public sealed class ThrottledPipelineTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<IngestionHarness> LibraryAsync(int photos = 4)
    {
        var harness = await IngestionHarness.CreateAsync(Token, thumbnails: true, model: true);
        for (var i = 0; i < photos; i++)
        {
            TestImages.WriteJpeg(Path.Combine(harness.Photos.Path, $"photo-{i}.jpg"), TestImages.Quadrants(64 + (i * 8), 48));
        }

        return harness;
    }

    [Fact]
    public async Task On_battery_saver_photos_become_browsable_but_wait_to_be_embedded_and_the_status_says_why()
    {
        await using var harness = await LibraryAsync();
        harness.SetPower(PowerSource.BatterySaver);

        var held = await harness.RunAsync(Token);

        Assert.Equal((4, 0, 0), (held.Thumbnailed, held.Embedded, held.Failed));
        Assert.Equal((4L, 0L), (harness.Counts().Browsable, harness.Counts().Searchable));
        Assert.Equal(0, harness.Backend.Images);
        Assert.Equal(new Paused("battery saver"), harness.Service.GetStatus());

        // Back on mains: the next run embeds what waited, with nothing recorded against any photo.
        harness.SetPower(PowerSource.Mains);
        var resumed = await harness.RunAsync(Token);

        Assert.Equal((4, 0), (resumed.Embedded, resumed.Failed));
        Assert.Equal(4L, harness.Counts().Searchable);
        Assert.IsType<Idle>(harness.Service.GetStatus());
    }

    [Fact]
    public async Task Held_with_nothing_waiting_is_simply_idle()
    {
        await using var harness = await LibraryAsync();
        await harness.RunAsync(Token);

        harness.SetPower(PowerSource.Mains, passiveLimitPercent: 40);

        Assert.Equal(EmbedPace.Held, harness.Throttle.Current.Pace);
        Assert.IsType<Idle>(harness.Service.GetStatus());
    }

    [Fact]
    public async Task A_machine_that_gets_too_hot_part_way_stops_embedding_and_keeps_what_it_has()
    {
        await using var harness = await LibraryAsync(photos: 6);
        harness.Backend.BeforeImage = number =>
        {
            if (number == 3)
            {
                harness.SetPower(PowerSource.Mains, passiveLimitPercent: 45);
            }
        };

        var run = await harness.RunAsync(Token);

        // The photos in hand when the heat was noticed are finished (two workers); the rest wait.
        Assert.InRange(run.Embedded, 3, 4);
        Assert.Equal(0, run.Failed);
        Assert.Equal(6L, harness.Counts().Browsable);
        Assert.Equal(new Paused("heat"), harness.Service.GetStatus());
    }

    [Fact]
    public async Task On_battery_everything_is_still_embedded_only_more_slowly()
    {
        await using var harness = await LibraryAsync();
        harness.SetPower(PowerSource.Battery);

        var run = await harness.RunAsync(Token);

        Assert.Equal((4, 0), (run.Embedded, run.Failed));
        Assert.Equal(new EmbedAllowance(EmbedPace.Gentle, "on battery"), harness.Throttle.Current);
        Assert.IsType<Idle>(harness.Service.GetStatus());
    }

    [Fact]
    public async Task When_battery_saver_goes_off_the_waiting_photos_are_embedded_without_anyone_asking()
    {
        await using var harness = await LibraryAsync();
        harness.SetPower(PowerSource.BatterySaver);
        await harness.RunAsync(Token);
        Assert.Equal(0L, harness.Counts().Searchable);

        await harness.Service.StartAsync(Token);
        using var services = new ServiceCollection().AddSingleton(harness.Service).BuildServiceProvider();
        using var watcher = new PowerWatcher(harness.Throttle, services, TimeProvider.System, TimeSpan.FromMilliseconds(20));
        await watcher.StartAsync(Token);
        try
        {
            harness.SetPower(PowerSource.Mains);

            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (harness.Counts().Searchable < 4 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20, Token);
            }

            Assert.Equal(4L, harness.Counts().Searchable);
        }
        finally
        {
            await watcher.StopAsync(Token);
            await harness.Service.StopAsync(Token);
        }
    }
}

/// <summary>The real probe, on whatever machine runs the tests.</summary>
public sealed class WindowsPowerProbeTests
{
    [Fact]
    public void It_reads_a_power_source_and_a_thermal_limit_that_makes_sense_or_none()
    {
        using var probe = new WindowsPowerProbe();

        var first = probe.Read();
        var second = probe.Read();

        Assert.True(Enum.IsDefined(first.Source));
        Assert.True(first.PassiveLimitPercent is null or (> 0 and <= 100), $"passive limit {first.PassiveLimitPercent}");
        Assert.Equal(first.PassiveLimitPercent is null, second.PassiveLimitPercent is null);
        Measured.Report($"power: {first.Source}, passive limit: {first.PassiveLimitPercent?.ToString() ?? "not reported"}");
    }

    [Fact]
    public void Reading_after_dispose_is_refused_not_a_crash()
    {
        var probe = new WindowsPowerProbe();
        probe.Read();
        probe.Dispose();
        probe.Dispose();

        Assert.Throws<ObjectDisposedException>(() => probe.Read());
    }
}
