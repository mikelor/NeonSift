using NeonSift.Engine.Data;
using NeonSift.Engine.Inference.Npu;

namespace NeonSift.Engine.Tests.Support;

/// <summary>Windows' provider catalog, played: what it would say, and a count of how often it was asked.</summary>
internal sealed class FakeNpuProvider : INpuProvider
{
    private int _installs;
    private int _registrations;

    public string? WhyNotOffered { get; set; }

    public bool IsRegistered { get; set; }

    public string Identity => IsRegistered ? "fake provider 1" : "";

    /// <summary>What installing does; by default it succeeds at once.</summary>
    public Func<IProgress<double>, CancellationToken, Task<string?>> Install { get; set; } = (_, _) => Task.FromResult<string?>(null);

    /// <summary>What registering answers; null is success.</summary>
    public string? RegisterProblem { get; set; }

    public int Installs => Volatile.Read(ref _installs);

    public int Registrations => Volatile.Read(ref _registrations);

    public Task<string?> InstallAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _installs);
        return Install(progress, cancellationToken);
    }

    /// <summary>While set, registering waits here. Set it free to go on.</summary>
    public ManualResetEventSlim? RegisterHeld { get; set; }

    public string? Register()
    {
        RegisterHeld?.Wait(TimeSpan.FromMinutes(1));
        Interlocked.Increment(ref _registrations);
        IsRegistered = RegisterProblem is null;
        return RegisterProblem;
    }
}

/// <summary>For the tests that run on the real NPU.</summary>
internal static class RealNpu
{
    /// <summary>
    /// A consent note in the test's own scratch folder. Whoever runs these tests on a
    /// Snapdragon PC has the provider from Windows already or the tests skip: registering
    /// downloads nothing.
    /// </summary>
    public static NpuConsent Accepted(CatalogOptions catalog)
    {
        var consent = new NpuConsent(catalog);
        consent.Accept(DateTimeOffset.UtcNow);
        return consent;
    }
}
