using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using NeonSift.Contracts;
using Microsoft.AspNetCore.Http.HttpResults;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Inference.Fetch;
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
        routes.MapPost("/system/npu", AcceptNpu).WithName("AcceptNpuLicense");
        routes.MapDelete("/system/npu", WithdrawNpu).WithName("WithdrawNpuLicense");
        routes.MapGet("/system/model", (ModelSetupService model) => model.Status()).WithName("GetModelSetup");
        routes.MapPost("/system/model", DownloadModel).WithName("DownloadModel");
        routes.MapDelete("/system/model", DeclineModel).WithName("DeclineModel");
        return routes;
    }

    /// <summary>
    /// The person at the computer accepts Qualcomm's license, and Windows is asked to install
    /// the NPU's software. Answers at once; the state is followed with the GET.
    /// </summary>
    private static Results<Ok<NpuSetup>, JsonHttpResult<ApiError>> AcceptNpu(HttpContext http, NpuSetupService npu) =>
        AtTheComputer(http) ? TypedResults.Ok(npu.Accept()) : NotHere(NpuOnlyHere);

    private static Results<Ok<NpuSetup>, JsonHttpResult<ApiError>> WithdrawNpu(HttpContext http, NpuSetupService npu) =>
        AtTheComputer(http) ? TypedResults.Ok(npu.Withdraw()) : NotHere(NpuOnlyHere);

    /// <summary>
    /// The person at the computer asks for the search model, and the engine starts downloading
    /// it. Besides the map's pictures (<see cref="MapEndpoints"/>) this is all the engine asks of the internet. Answers at once; the state is
    /// followed with the GET.
    /// </summary>
    private static Results<Ok<ModelSetup>, JsonHttpResult<ApiError>> DownloadModel(HttpContext http, ModelSetupService model) =>
        AtTheComputer(http) ? TypedResults.Ok(model.Download()) : NotHere(ModelOnlyHere);

    private static Results<Ok<ModelSetup>, JsonHttpResult<ApiError>> DeclineModel(HttpContext http, ModelSetupService model) =>
        AtTheComputer(http) ? TypedResults.Ok(model.Decline()) : NotHere(ModelOnlyHere);

    // A license is accepted, and a download is asked for, by the person whose computer it is, not by a paired phone or
    // browser. Null is the in-memory test server; a real connection always has an address.
    //
    // And not by a web page open in that person's browser: an engine started by hand has no
    // token, and a page anywhere could post here with no body (a "simple" request, which a
    // browser sends without asking first). A browser always names the page such a request
    // comes from; NeonSift's own callers are programs and name none.
    internal static bool AtTheComputer(HttpContext http)
    {
        if (http.Caller() != Caller.Owner || http.Connection.RemoteIpAddress is { } remote && !IPAddress.IsLoopback(remote))
        {
            return false;
        }

        var site = http.Request.Headers["Sec-Fetch-Site"];
        return !http.Request.Headers.ContainsKey("Origin") && (site.Count == 0 || site == "none");
    }

    private const string NpuOnlyHere = "The NPU can only be set up from the machine the engine runs on.";
    private const string ModelOnlyHere = "The search model can only be downloaded from the machine the engine runs on.";

    private static JsonHttpResult<ApiError> NotHere(string message) => TypedResults.Json(
        new ApiError("local_only", message),
        NeonSiftJsonContext.Default.ApiError,
        statusCode: StatusCodes.Status403Forbidden);

    private static SystemInfo GetSystemInfo(IImageCodec codec, Embedder embedder, CatalogDatabase database) => new(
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
        BackendNote: embedder.BackendNote,
        ModelNote: ModelNote(embedder, database));

    /// <summary>Why photos that were searchable are not for now, in words for a person; null when none are waiting for that reason.</summary>
    internal static string? ModelNote(Embedder embedder, CatalogDatabase database) =>
        (embedder.IsReady ? database.Read(EmbeddingStore.CountToEmbedAgain) : 0) switch
        {
            0 => null,
            1 => "The search model has changed. 1 photo is still to be made searchable again.",
            var count => $"The search model has changed. {count:N0} photos are still to be made searchable again.",
        };
}
