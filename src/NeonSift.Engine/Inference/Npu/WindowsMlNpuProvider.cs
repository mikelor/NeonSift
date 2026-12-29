using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.Windows.AI.MachineLearning;

namespace NeonSift.Engine.Inference.Npu;

/// <summary>
/// Qualcomm's QNN provider, obtained through Windows ML's provider catalog (design 8.2,
/// decision 11.3). Windows does the downloading; this asks, and registers what is there.
/// </summary>
internal sealed class WindowsMlNpuProvider : INpuProvider
{
    /// <summary>The catalog's and ONNX Runtime's name for it.</summary>
    public const string Name = "QNNExecutionProvider";

    // Windows 11 24H2. Windows ML installs hardware providers on nothing older.
    private const int FirstBuildWithProviders = 26100;

    private static readonly TimeSpan PrepareWithin = TimeSpan.FromSeconds(30);

    // ONNX Runtime refuses a second registration under one name, and it is one runtime per process.
    private static readonly Lock s_registering = new();
    private static string? s_identity;

    public string? WhyNotOffered { get; } = RuntimeInformation.ProcessArchitecture != Architecture.Arm64
        ? "the Hexagon NPU is only reachable from an ARM64 build on a Snapdragon PC."
        : Environment.OSVersion.Version.Build < FirstBuildWithProviders
            ? "Windows installs the NPU's software on Windows 11 version 24H2 or later; this is an earlier Windows."
            : null;

    public bool IsRegistered => Volatile.Read(ref s_identity) is not null;

    public string Identity => Volatile.Read(ref s_identity) ?? "";

    public async Task<string?> InstallAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (Find() is not { } provider)
        {
            return NotInCatalog;
        }

        // Also what puts an installed provider where this process can load it, so it is
        // asked even when nothing has to be downloaded.
        var operation = provider.EnsureReadyAsync();
        // Windows ML reports progress out of 100 (its documentation's own sample divides by 100).
        operation.Progress = (_, value) => progress.Report(value / 100);
        var result = await operation.AsTask(cancellationToken).ConfigureAwait(false);
        return result.Status == ExecutionProviderReadyResultState.Success ? null : Failure("install", result);
    }

    public string? Register()
    {
        lock (s_registering)
        {
            if (s_identity is not null)
            {
                return null;
            }

            if (Find() is not { } provider)
            {
                return NotInCatalog;
            }

            switch (provider.ReadyState)
            {
                case ExecutionProviderReadyState.NotPresent:
                    return "Windows does not have Qualcomm's NPU software on this machine any more. Set the NPU up again on the Engine screen.";

                case ExecutionProviderReadyState.NotReady:
                    // Installed, and not yet loadable by this process: Windows ML's documentation
                    // gives this call as the way to make it so. The same documentation says the
                    // call downloads when the installed copy is older than the catalog's minimum,
                    // so it is not promised to fetch nothing; it runs only after the person has
                    // accepted. It is on the engine's way up, so it is not waited on for long.
                    using (var patience = new CancellationTokenSource(PrepareWithin))
                    {
                        try
                        {
                            var result = provider.EnsureReadyAsync().AsTask(patience.Token).GetAwaiter().GetResult();
                            if (result.Status != ExecutionProviderReadyResultState.Success)
                            {
                                return Failure("prepare", result);
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            return $"Windows was still preparing Qualcomm's NPU software after {PrepareWithin.TotalSeconds:F0} seconds. Close NeonSift and open it again, or set the NPU up again on the Engine screen.";
                        }
                    }

                    break;
            }

            // The compiled models are kept under what this file is; without it an update from
            // Windows would go unnoticed, so a provider that cannot be identified is not used.
            if (Stamp(provider.LibraryPath) is not { } identity)
            {
                return "Windows did not say where Qualcomm's NPU software is, so NeonSift cannot tell which version it would be using.";
            }

            if (!provider.TryRegister())
            {
                return $"ONNX Runtime {OrtEnv.Instance().GetVersionString()} would not register Qualcomm's NPU software.";
            }

            Volatile.Write(ref s_identity, identity);
            return null;
        }
    }

    private const string NotInCatalog =
        "Windows offers no NPU software for this machine (no Snapdragon NPU, or its driver is missing).";

    private static ExecutionProvider? Find()
    {
        // NeonSift's ONNX Runtime has to be in the process before Windows ML's library is.
        // That library asks Windows for "onnxruntime.dll" by name, and where the engine's
        // native files are not beside its executable (any run from the build output, where
        // they are under runtimes\), Windows answers with its own old copy in System32. The
        // provider then cannot be registered. .NET knows where ours is, and a library that
        // is already loaded is the one a later request by name gets.
        _ = OrtEnv.Instance();
        return ExecutionProviderCatalog.GetDefault().FindAllProviders().FirstOrDefault(provider => provider.Name == Name);
    }

    private static string Failure(string step, ExecutionProviderReadyResult result)
    {
        var said = string.IsNullOrWhiteSpace(result.DiagnosticText) ? null : result.DiagnosticText.Trim();
        var code = result.ExtendedError is { } error ? $"0x{error.HResult:X8}" : null;
        return $"Windows could not {step} Qualcomm's NPU software: {said ?? "it gave no reason"}{(code is null ? "" : $" ({code})")}";
    }

    private static string? Stamp(string? library)
    {
        if (string.IsNullOrEmpty(library) || !File.Exists(library))
        {
            return null;
        }

        var file = new FileInfo(library);
        return $"{file.Name}:{FileVersionInfo.GetVersionInfo(library).FileVersion}:{file.Length}";
    }
}
