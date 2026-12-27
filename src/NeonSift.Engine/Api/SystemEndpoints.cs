using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using NeonSift.Contracts;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Media;

namespace NeonSift.Engine.Api;

internal static class SystemEndpoints
{
    private static readonly string s_version =
        typeof(SystemEndpoints).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0]
        ?? "unknown";

    // RuntimeFeature.IsDynamicCodeSupported is no use here: PublishAot switches it off for
    // ordinary JIT runs of this project too. A Native AOT process has no JIT, so it never
    // reports a JIT-compiled method.
    private static readonly bool s_isNativeAot = JitInfo.GetCompiledMethodCount() == 0;

    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/system", GetSystemInfo);
        return routes;
    }

    private static SystemInfo GetSystemInfo(IImageCodec codec, Embedder embedder) => new(
        Version: s_version,
        OperatingSystem: RuntimeInformation.OSDescription,
        Architecture: RuntimeInformation.ProcessArchitecture.ToString(),
        Runtime: RuntimeInformation.FrameworkDescription,
        IsNativeAot: s_isNativeAot,
        Backend: embedder.BackendId,
        Decoders: [.. codec.DecodableMediaTypes.Order(StringComparer.Ordinal)],
        StartedAtUtc: Process.GetCurrentProcess().StartTime.ToUniversalTime(),
        Model: embedder.Model is { } model ? $"{model.Id} ({model.Version})" : null,
        ModelProblem: embedder.Problem,
        SearchProblem: embedder.Problem is null ? embedder.TextProblem : null,
        BackendNote: embedder.BackendNote);
}
