using Microsoft.AspNetCore.Http.HttpResults;
using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Api;

/// <summary>
/// Pairing, the list of devices, and how the engine can be reached from them. All of it is
/// the owner's, except the claim (which a device makes before it is one) and "who am I".
/// </summary>
internal static partial class DeviceEndpoints
{
    public const int MaxNameLength = 60;

    public static IEndpointRouteBuilder MapDeviceEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/pairing/codes", CreateCode).WithName("CreatePairingCode");
        routes.MapPost("/pairing/claim", ClaimAsync).WithName("ClaimPairing").WithMetadata(new BodyLimit(1024));
        routes.MapGet("/devices", ListDevices).WithName("ListDevices");
        routes.MapGet("/devices/me", GetSelf).WithName("GetThisDevice");
        routes.MapDelete("/devices/{deviceId:long}", RevokeAsync).WithName("RevokeDevice");
        routes.MapGet("/lan", GetLan).WithName("GetLanStatus");
        return routes;
    }

    private static Ok<PairingCode> CreateCode(PairingCodes codes)
    {
        var (code, expires) = codes.Create();
        return TypedResults.Ok(new PairingCode(code, expires));
    }

    private static async Task<Results<Ok<PairedDevice>, JsonHttpResult<ApiError>>> ClaimAsync(
        ClaimPairingRequest request, HttpContext context, PairingCodes codes, DeviceRegistry devices, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        // The address is the connection's own, never one a header claims.
        if (!codes.TryRedeem(request.Code, context.Connection.RemoteIpAddress))
        {
            // One answer for wrong, expired, used and withdrawn: a guesser learns nothing from it.
            LogRefused(loggers.CreateLogger("NeonSift.Engine.Api.DeviceEndpoints"));
            return TypedResults.Json(
                new ApiError("pairing_refused", "That code is not right, or it has run out. Ask for a new one on the computer NeonSift runs on."),
                NeonSiftJsonContext.Default.ApiError,
                statusCode: StatusCodes.Status403Forbidden);
        }

        var name = TidyName(request.DeviceName);
        var (id, token) = await devices.PairAsync(name, cancellationToken);
        return TypedResults.Ok(new PairedDevice(id, name, token));
    }

    /// <summary>A name fit to show in a list and write in a log: no control characters, one line, not long.</summary>
    internal static string TidyName(string? given)
    {
        // A tab or a line break stood between two words: it becomes the space that keeps them apart.
        var kept = new string([.. (given ?? "").Where(c => !char.IsSurrogate(c)).Select(c => char.IsControl(c) || char.IsWhiteSpace(c) ? ' ' : c)]);
        kept = string.Join(' ', kept.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return kept.Length == 0 ? "A device" : kept.Length <= MaxNameLength ? kept : kept[..MaxNameLength].TrimEnd();
    }

    private static Ok<IReadOnlyList<DeviceInfo>> ListDevices(CatalogDatabase database)
    {
        IReadOnlyList<DeviceInfo> devices = [.. database.Read(DeviceStore.ListPaired).Select(ToInfo)];
        return TypedResults.Ok(devices);
    }

    private static Results<Ok<DeviceInfo>, NotFound> GetSelf(HttpContext http, CatalogDatabase database) =>
        http.DeviceId() is { } id && database.Read(connection => DeviceStore.Get(connection, id)) is { RevokedUtc: null } device
            ? TypedResults.Ok(ToInfo(device))
            : TypedResults.NotFound();

    private static async Task<Results<NoContent, NotFound>> RevokeAsync(long deviceId, DeviceRegistry devices, CancellationToken cancellationToken) =>
        await devices.RevokeAsync(deviceId, cancellationToken) ? TypedResults.NoContent() : TypedResults.NotFound();

    private static Ok<LanStatus> GetLan(LanOptions lan) => TypedResults.Ok(new LanStatus(
        lan.Enabled,
        lan.Enabled ? lan.Port : null,
        lan.Enabled ? LanOptions.LocalAddresses() : [],
        lan.Certificate is { } certificate ? LanCertificate.Fingerprint(certificate) : null));

    private static DeviceInfo ToInfo(DeviceRecord device) => new(device.DeviceId, device.Name, device.PairedUtc, device.LastSeenUtc);

    private sealed record BodyLimit(long? MaxRequestBodySize) : Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata;

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pairing code was refused")]
    private static partial void LogRefused(ILogger logger);
}
