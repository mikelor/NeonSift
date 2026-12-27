using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// At start-up, before the first run, brings asset states into line with the embeddings
/// stored for the model in use; see <see cref="EmbeddingStore.Reconcile"/>. Without a usable
/// model nothing is touched: the photos keep the state they had.
/// </summary>
internal sealed partial class EmbeddingReconciler(CatalogDatabase database, Embedder embedder, ILogger<EmbeddingReconciler> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!embedder.IsReady)
        {
            return;
        }

        var model = embedder.Model!;
        try
        {
            var result = await database.WriteAsync(
                (connection, transaction) => EmbeddingStore.Reconcile(connection, transaction, model.Id, model.Version, model.Dimensions),
                cancellationToken).ConfigureAwait(false);
            if (result is not { SentBack: 0, Recognized: 0, FailuresCleared: 0, Pruned: 0 })
            {
                LogReconciled(model.Id, result.SentBack, result.Recognized, result.FailuresCleared, result.Pruned);
            }
        }
        catch (InvalidDataException ex)
        {
            // The manifest contradicts what the catalog recorded for this model. Embedding with it would corrupt the index.
            embedder.Disable(ex.Message);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Embeddings checked against model {Model}: {SentBack} photos to embed again, {Recognized} already embedded, {FailuresCleared} failures to retry, {Pruned} unused embeddings removed")]
    private partial void LogReconciled(string model, int sentBack, int recognized, int failuresCleared, int pruned);
}
