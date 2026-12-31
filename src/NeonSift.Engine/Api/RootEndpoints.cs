using System.Net;
using Microsoft.AspNetCore.Http.HttpResults;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Api;

internal static class RootEndpoints
{
    public static IEndpointRouteBuilder MapRootEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/volumes", ListVolumesAsync).WithName("ListVolumes");
        routes.MapGet("/roots", ListRootsAsync).WithName("ListRoots");
        routes.MapPost("/roots", AddRootAsync).WithName("AddRoot");
        routes.MapDelete("/roots/{rootId:long}", RemoveRootAsync).WithName("RemoveRoot");
        return routes;
    }

    private static async Task<Ok<IReadOnlyList<VolumeInfo>>> ListVolumesAsync(
        CatalogDatabase database, VolumeCatalog volumes, CancellationToken cancellationToken)
    {
        var mounts = await volumes.RefreshMountsAsync(cancellationToken);
        IReadOnlyList<VolumeInfo> result =
        [
            .. database.Read(connection => VolumeStore.ListVolumes(connection)).Select(volume => new VolumeInfo(
                volume.VolumeId,
                volume.Label,
                volume.FileSystem,
                volume.IsRemovable,
                mounts.ContainsKey(volume.VolumeId),
                mounts.GetValueOrDefault(volume.VolumeId, volume.LastMountPath!),
                volume.LastSeenUtc)),
        ];
        return TypedResults.Ok(result);
    }

    private static async Task<Ok<IReadOnlyList<RootInfo>>> ListRootsAsync(
        CatalogDatabase database, VolumeCatalog volumes, CancellationToken cancellationToken)
    {
        var mounts = await volumes.RefreshMountsAsync(cancellationToken);
        IReadOnlyList<RootInfo> result = database.Read(connection =>
        {
            var labels = VolumeStore.ListVolumes(connection).ToDictionary(v => v.VolumeId, v => v.Label);
            return VolumeStore.ListRoots(connection)
                .Select(root => new RootInfo(
                    root.RootId, root.VolumeId, labels[root.VolumeId], root.RelativePath, mounts.ContainsKey(root.VolumeId),
                    AssetStore.CountUnder(connection, root.VolumeId, root.RelativePath)))
                .ToList();
        });
        return TypedResults.Ok(result);
    }

    /// <summary>
    /// The one endpoint that takes a file-system path from a client. It exists because the
    /// engine has no folder picker of its own. The path is accepted from the local machine
    /// only, must name an existing folder by a plain absolute path, and is only ever read.
    /// </summary>
    private static async Task<Results<Created<RootInfo>, Ok<RootInfo>, BadRequest<ApiError>, JsonHttpResult<ApiError>>> AddRootAsync(
        AddRootRequest request,
        HttpContext http,
        CatalogDatabase database,
        VolumeCatalog volumes,
        IngestionService ingestion,
        CancellationToken cancellationToken)
    {
        // Null is the in-memory test server; a real connection always has an address.
        if (http.Connection.RemoteIpAddress is { } remote && !IPAddress.IsLoopback(remote))
        {
            return TypedResults.Json(
                new ApiError("local_only", "Folders can only be added from the machine the engine runs on."),
                NeonSiftJsonContext.Default.ApiError,
                statusCode: StatusCodes.Status403Forbidden);
        }

        var path = RootPath.Canonicalize(request.Path, out var error);
        if (path is null)
        {
            return TypedResults.BadRequest(new ApiError("invalid_path", error!));
        }

        if (await volumes.ResolveAsync(path, cancellationToken) is not var (volume, relativePath))
        {
            return TypedResults.BadRequest(new ApiError("volume_unreadable", "The volume that holds the folder cannot be read."));
        }

        var (root, created) = await database.WriteAsync(
            (connection, transaction) => VolumeStore.AddRoot(connection, transaction, volume.VolumeId, relativePath),
            cancellationToken);

        ingestion.RequestScan();

        var info = new RootInfo(root.RootId, volume.VolumeId, volume.Label, root.RelativePath, IsOnline: true);
        return created ? TypedResults.Created($"/api/v1/roots/{root.RootId}", info) : TypedResults.Ok(info);
    }

    private static async Task<Results<NoContent, NotFound>> RemoveRootAsync(
        long rootId, CatalogDatabase database, CancellationToken cancellationToken)
    {
        var removed = await database.WriteAsync(
            (connection, transaction) =>
            {
                var found = VolumeStore.RemoveRoot(connection, transaction, rootId);
                if (found)
                {
                    // The folder's photos are gone from the catalog; so are the vectors only they had.
                    EmbeddingStore.PruneOrphans(connection, transaction);

                    // One that was in an album may be in another watched folder too.
                    MarkedPhotoStore.Reattach(connection, transaction);
                    PairStore.Share(connection, transaction);       // found again as one file of a pair: the other is where it is
                }

                return found;
            },
            cancellationToken);
        return removed ? TypedResults.NoContent() : TypedResults.NotFound();
    }
}
