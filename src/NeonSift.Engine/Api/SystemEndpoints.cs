using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using NeonSift.Contracts;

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

    private static SystemInfo GetSystemInfo() => new(
        Version: s_version,
        OperatingSystem: RuntimeInformation.OSDescription,
        Architecture: RuntimeInformation.ProcessArchitecture.ToString(),
        Runtime: RuntimeInformation.FrameworkDescription,
        IsNativeAot: s_isNativeAot,
        Backend: "none",
        StartedAtUtc: Process.GetCurrentProcess().StartTime.ToUniversalTime());
}
