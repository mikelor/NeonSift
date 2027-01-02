using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// At start-up, before the first run, brings asset states into line with the embeddings
/// stored for the model in use; see <see cref="EmbeddingStore.Reconcile"/>. Without a usable
/// model nothing is touched: the photos keep the state they had.
/// <para>
/// Where the backend is still being chosen when the engine starts (the NPU), this waits for it
/// behind the engine's first answers, and searches and the embedding stage wait for this
/// (<see cref="Embedder.Settled"/>). Otherwise it is over before the engine answers anything.
/// </para>
/// </summary>
internal sealed partial class EmbeddingReconciler(
    CatalogDatabase database, ModelStore store, Embedder embedder, ILogger<EmbeddingReconciler> logger,
    IngestionService? ingestion = null, IHostApplicationLifetime? lifetime = null) : IHostedService, IDisposable
{
    // Canceled as soon as the engine is told to close, not only when this service's turn comes: the web server
    // stops first and waits for its requests, and a search may be waiting for this.
    private readonly CancellationTokenSource _stopping = CancellationTokenSource.CreateLinkedTokenSource(lifetime?.ApplicationStopping ?? CancellationToken.None);
    private bool _disposed;
    private Task _behind = Task.CompletedTask;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (embedder.IsStarting)
        {
            _behind = Task.Run(() => FollowAsync(_stopping.Token), CancellationToken.None);
            return;
        }

        try
        {
            await ReconcileAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            embedder.Settle();
        }
    }

    private async Task FollowAsync(CancellationToken stopping)
    {
        try
        {
            await embedder.Choice.WaitAsync(stopping).ConfigureAwait(false);
            await ReconcileAsync(stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            embedder.Disable("NeonSift is closing.");
        }
        catch (Exception ex)
        {
            // Before the engine answers, this stops the start; here nobody is left to tell but the log and the screen.
            LogNotReconciled(ex);
            embedder.Disable("The catalog could not be checked against the search model. The engine's log says why.");
        }
        finally
        {
            // Whatever came of it: those who wait go on, and find out.
            embedder.Settle();
        }

        await SayAgainAsync(stopping).ConfigureAwait(false);
    }

    /// <summary>
    /// The engine has been answering meanwhile, and may have said how many photos can be searched before this
    /// sent some back to be embedded again. Where no scan follows, nothing else would put that right for a screen
    /// that only listens.
    /// </summary>
    private async Task SayAgainAsync(CancellationToken stopping)
    {
        if (ingestion is null)
        {
            return;
        }

        try
        {
            await ingestion.RefreshRestingStatusAsync(stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Closing: nobody is left to tell.
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            LogNotSaidAgain(ex);
        }
    }

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        if (!embedder.IsReady)
        {
            return;
        }

        var model = embedder.Model!;
        try
        {
            var filesKey = await ModelFingerprint.ComputeAsync(store, embedder.BackendId, database, cancellationToken).ConfigureAwait(false);
            var result = await database.WriteAsync(
                (connection, transaction) => EmbeddingStore.Reconcile(
                    connection, transaction, new ModelIdentity(model.Id, model.Version, model.Dimensions, filesKey)),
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without knowing which files these are, a vector they make could be mixed with another model's.
            LogFilesUnreadable(ex);
            embedder.Disable("The search model's files could not be read. The engine's log says why.");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;     // a host that is disposed may be asked to stop once more
        }

        // Waited for, because it writes to the catalog, which closes after this.
        await _stopping.CancelAsync().ConfigureAwait(false);
        await _behind.ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _stopping.Cancel();
            _stopping.Dispose();
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Embeddings checked against model {Model}: {SentBack} photos to embed again, {Recognized} already embedded, {FailuresCleared} failures to retry, {Pruned} unused embeddings removed")]
    private partial void LogReconciled(string model, int sentBack, int recognized, int failuresCleared, int pruned);

    [LoggerMessage(Level = LogLevel.Error, Message = "The embeddings could not be checked against the model in use")]
    private partial void LogNotReconciled(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "How many photos can be searched could not be read again after the check")]
    private partial void LogNotSaidAgain(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The search model's files could not be read to tell which model they are")]
    private partial void LogFilesUnreadable(Exception exception);
}
