using NeonSift.Contracts;

namespace NeonSift.Engine.Inference.Npu;

/// <summary>
/// The one way the NPU's software gets onto the machine: the person accepts, and Windows is
/// asked to install it. The engine picks its backend when it starts, so what is installed
/// here is used from the next start.
/// </summary>
internal sealed partial class NpuSetupService(
    INpuProvider provider, NpuConsent consent, TimeProvider time, IHostApplicationLifetime lifetime, ILogger<NpuSetupService> logger)
{
    private readonly Lock _gate = new();
    private Task? _installing;
    private double? _progress;
    private string? _failure;
    private bool _installedThisRun;

    public NpuSetup Status()
    {
        if (provider.WhyNotOffered is { } why)
        {
            return new NpuSetup(NpuSetupState.Unavailable, Sentence(why));
        }

        lock (_gate)
        {
            var accepted = consent.AcceptedAt();
            if (_installing is { IsCompleted: false })
            {
                return new NpuSetup(NpuSetupState.Installing, Progress: _progress, AcceptedAtUtc: accepted);
            }

            if (accepted is null)
            {
                // Said no after saying yes: the choice of backend was made when the engine started.
                return new NpuSetup(NpuSetupState.Offered, provider.IsRegistered ? "The NPU stays in use until NeonSift is closed and opened again." : null);
            }

            if (_failure is not null)
            {
                return new NpuSetup(NpuSetupState.Failed, _failure, AcceptedAtUtc: accepted);
            }

            return new NpuSetup(_installedThisRun && !provider.IsRegistered ? NpuSetupState.RestartNeeded : NpuSetupState.Accepted, AcceptedAtUtc: accepted);
        }
    }

    /// <summary>Records the acceptance and has Windows install the software. Returns at once; <see cref="Status"/> follows it.</summary>
    public NpuSetup Accept()
    {
        if (provider.WhyNotOffered is null)
        {
            lock (_gate)
            {
                if (_installing is not { IsCompleted: false })
                {
                    consent.Accept(time.GetUtcNow());
                    _failure = null;
                    _progress = null;
                    _installing = Task.Run(InstallAsync);
                }
            }
        }

        return Status();
    }

    /// <summary>Takes the acceptance back. Windows keeps the software: other programs may use it.</summary>
    public NpuSetup Withdraw()
    {
        lock (_gate)
        {
            consent.Withdraw();
            _failure = null;
            _installedThisRun = false;
        }

        return Status();
    }

    private async Task InstallAsync()
    {
        string? failure;
        try
        {
            // Not a progress object that posts back: each report is just kept for the next look.
            failure = await provider.InstallAsync(new Kept(this), lifetime.ApplicationStopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            failure = "NeonSift was closed before Windows had finished.";
        }
        catch (Exception ex)
        {
            // Whatever a Windows Runtime call throws: it is said on the screen, and the CPU carries on.
            LogInstallFailed(ex);
            failure = $"Windows could not install Qualcomm's NPU software: {ex.Message}";
        }

        lock (_gate)
        {
            _failure = failure;
            _installedThisRun = failure is null;
        }
    }

    private static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private sealed class Kept(NpuSetupService owner) : IProgress<double>
    {
        public void Report(double value)
        {
            lock (owner._gate)
            {
                owner._progress = Math.Clamp(value, 0, 1);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "NPU: asking Windows to install the QNN provider failed")]
    private partial void LogInstallFailed(Exception exception);
}
