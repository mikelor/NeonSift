using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http.HttpResults;
using NeonSift.Contracts;
using NeonSift.Engine.Ingestion;

namespace NeonSift.Engine.Api;

internal static class IngestionEndpoints
{
    public static IEndpointRouteBuilder MapIngestionEndpoints(this IEndpointRouteBuilder routes)
    {
        var ingestion = routes.MapGroup("/ingestion");
        ingestion.MapPost("/scan", Scan).WithName("StartScan");
        ingestion.MapPost("/cancel", Cancel).WithName("CancelScan");
        ingestion.MapGet("/status", GetStatus).WithName("GetIngestionStatus");
        ingestion.MapGet("/events", StreamStatus).WithName("StreamIngestionStatus");
        return routes;
    }

    private static Accepted Scan(IngestionService ingestion)
    {
        ingestion.RequestScan();
        return TypedResults.Accepted("/api/v1/ingestion/status");
    }

    private static Accepted Cancel(IngestionService ingestion)
    {
        ingestion.CancelCurrentRun();
        return TypedResults.Accepted("/api/v1/ingestion/status");
    }

    private static Ok<IngestionStatus> GetStatus(IngestionService ingestion) => TypedResults.Ok(ingestion.GetStatus());

    /// <summary>Server-sent events: the current status at once, then each change, a few per second at most.</summary>
    private static ServerSentEventsResult<IngestionStatus> StreamStatus(
        IngestionService ingestion, IngestionStatusHub hub, IHostApplicationLifetime lifetime, HttpContext http)
    {
        // Refresh the idle totals for the first event.
        ingestion.GetStatus();
        return TypedResults.ServerSentEvents(StreamUntilStoppedAsync(hub, lifetime, http.RequestAborted), eventType: "status");
    }

    private static async IAsyncEnumerable<IngestionStatus> StreamUntilStoppedAsync(
        IngestionStatusHub hub, IHostApplicationLifetime lifetime, [EnumeratorCancellation] CancellationToken requestAborted)
    {
        // An open stream must not hold up shutdown.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, lifetime.ApplicationStopping);
        var statuses = hub.SubscribeAsync(stop.Token).GetAsyncEnumerator(stop.Token);
        try
        {
            while (true)
            {
                try
                {
                    if (!await statuses.MoveNextAsync())
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    // The client went away or the engine is stopping: end the stream quietly.
                    break;
                }

                yield return statuses.Current;
            }
        }
        finally
        {
            await statuses.DisposeAsync();
        }
    }
}
