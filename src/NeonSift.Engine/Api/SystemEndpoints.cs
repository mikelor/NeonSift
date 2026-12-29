using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using NeonSift.Contracts;
using Microsoft.AspNetCore.Http.HttpResults;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Inference.Npu;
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
        routes.MapGet("/system/npu", (NpuSetupService npu) => npu.Status()).WithName("GetNpuSetup");
        routes.MapPost("/system/npu", AcceptNpu).WithName("AcceptNpuLicence");
        routes.MapDelete("/system/npu", WithdrawNpu).WithName("WithdrawNpuLicence");
        return routes;
    }

    /// <summary>
    /// The person at the computer accepts Qualcomm's licence, and Windows is asked to install
    /// the NPU's software. Answers at once; the state is followed with the GET.
    /// </summary>
    private static Results<Ok<NpuSetup>, JsonHttpResult<ApiError>> AcceptNpu(HttpContext http, NpuSetupService npu) =>
        AtTheComputer(http) ? TypedResults.Ok(npu.Accept()) : NotHere();

    private static Results<Ok<NpuSetup>, JsonHttpResult<ApiError>> WithdrawNpu(HttpContext http, NpuSetupService npu) =>
        AtTheComputer(http) ? TypedResults.Ok(npu.Withdraw()) : NotHere();

    // A licence is accepted by the person whose computer it is, not by a paired phone or
    // browser. Null is the in-memory test server; a real connection always has an address.
    //
    // And not by a web page open in that person's browser: an engine started by hand has no
    // token, and a page anywhere could post here with no body (a "simple" request, which a
    // browser sends without asking first). A browser always names the page such a request
    // comes from; NeonSift's own callers are programs and name none.
    private static bool AtTheComputer(HttpContext http)
    {
        if (http.Caller() != Caller.Owner || http.Connection.RemoteIpAddress is { } remote && !IPAddress.IsLoopback(remote))
        {
            return false;
        }

        var site = http.Request.Headers["Sec-Fetch-Site"];
        return !http.Request.Headers.ContainsKey("Origin") && (site.Count == 0 || site == "none");
    }

    private static JsonHttpResult<ApiError> NotHere() => TypedResults.Json(
        new ApiError("local_only", "The NPU can only be set up from the machine the engine runs on."),
        NeonSiftJsonContext.Default.ApiError,
        statusCode: StatusCodes.Status403Forbidden);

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
