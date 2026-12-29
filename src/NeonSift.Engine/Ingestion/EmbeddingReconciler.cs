using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// At start-up, before the first run, brings asset states into line with the embeddings
/// stored for the model in use; see <see cref="EmbeddingStore.Reconcile"/>. Without a usable
/// model nothing is touched: the photos keep the state they had.
/// </summary>
internal sealed partial class EmbeddingReconciler(CatalogDatabase database, ModelStore store, Embedder embedder, ILogger<EmbeddingReconciler> logger) : IHostedService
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
            var before = database.Read(connection => EmbeddingStore.ActiveModel(connection));
            var filesKey = await ModelFingerprint.ComputeAsync(store, embedder.BackendId, database, cancellationToken).ConfigureAwait(false);
            var result = await database.WriteAsync(
                (connection, transaction) => EmbeddingStore.Reconcile(
                    connection, transaction, new ModelIdentity(model.Id, model.Version, model.Dimensions, filesKey)),
                cancellationToken).ConfigureAwait(false);
            if (before is not null && before.ModelId != result.ModelId && result.SentBack > 0)
            {
                embedder.Explain(result.SentBack == 1
                    ? "The search model has changed, so 1 photo is being made searchable again."
                    : $"The search model has changed, so {result.SentBack:N0} photos are being made searchable again.");
            }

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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without knowing which files these are, a vector they make could be mixed with another model's.
            LogFilesUnreadable(ex);
            embedder.Disable("The search model's files could not be read. The engine's log says why.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Embeddings checked against model {Model}: {SentBack} photos to embed again, {Recognized} already embedded, {FailuresCleared} failures to retry, {Pruned} unused embeddings removed")]
    private partial void LogReconciled(string model, int sentBack, int recognized, int failuresCleared, int pruned);

    [LoggerMessage(Level = LogLevel.Error, Message = "The search model's files could not be read to tell which model they are")]
    private partial void LogFilesUnreadable(Exception exception);
}
