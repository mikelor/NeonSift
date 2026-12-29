using NeonSift.Contracts;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Inference.Fetch;

/// <summary>
/// The one way the engine reaches out for a model: the person at the computer asks, and the
/// files the build names are downloaded, checked and put in the models folder. The engine
/// looks for its model when it starts, so what arrives here is used from the next start.
/// </summary>
internal sealed partial class ModelSetupService(
    ModelStore store, ModelSource source, ModelFetcher fetcher, CatalogOptions catalog,
    IHostApplicationLifetime lifetime, ILogger<ModelSetupService> logger)
{
    /// <summary>Written when the person says "not now", so the app does not bring it up again by itself.</summary>
    public const string DeclinedFileName = "model-declined.txt";

    private readonly Lock _gate = new();
    private readonly string _declined = Path.Combine(catalog.DataDirectory, DeclinedFileName);
    private Task? _fetching;
    private CancellationTokenSource? _stop;
    private double? _progress;
    private string? _failure;
    private bool _fetchedThisRun;

    public ModelSetup Status()
    {
        lock (_gate)
        {
            // First: the last file is in place a moment before the download has tidied up.
            if (_stop is not null)
            {
                return With(ModelSetupState.Downloading, progress: _progress);
            }

            if (Missing() is null)
            {
                return With(_fetchedThisRun ? ModelSetupState.RestartNeeded : ModelSetupState.Installed);
            }

            if (WhyNotOffered() is { } why)
            {
                return With(ModelSetupState.Unavailable, why);
            }

            if (_failure is not null)
            {
                return With(ModelSetupState.Failed, _failure);
            }

            return With(File.Exists(_declined) ? ModelSetupState.Declined : ModelSetupState.Offered);
        }
    }

    /// <summary>Starts the download. Returns at once; <see cref="Status"/> follows it.</summary>
    public ModelSetup Download()
    {
        lock (_gate)
        {
            if (_stop is null && Missing() is not null && WhyNotOffered() is null)
            {
                _failure = null;
                _progress = null;
                try
                {
                    File.Delete(_declined);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The yes just given is acted on all the same; the stale note only matters while the model is missing.
                    LogNoteNotChanged(ex);
                }

                var stop = _stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);

                // A download that was just stopped may still be letting go of its file.
                var before = _fetching;
                _fetching = Task.Run(async () =>
                {
                    if (before is not null)
                    {
                        await before.ConfigureAwait(false);
                    }

                    await FetchAsync(stop).ConfigureAwait(false);
                });
            }
        }

        return Status();
    }

    /// <summary>
    /// "Not now", and "stop" for a download that is running. What has arrived is kept, so a
    /// later yes carries on from there. A model that is in place stays in place.
    /// </summary>
    public ModelSetup Decline()
    {
        lock (_gate)
        {
            _stop?.Cancel();
            _stop = null;
            _failure = null;

            if (Missing() is not null)
            {
                try
                {
                    Directory.CreateDirectory(catalog.DataDirectory);
                    File.WriteAllText(_declined, "The search model was offered and not wanted for now. Deleting this file has NeonSift offer it again.\n");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LogNoteNotChanged(ex);
                    _failure = $"NeonSift could not write down that you do not want the model for now: {ex.Message}";
                }
            }
        }

        return Status();
    }

    private async Task FetchAsync(CancellationTokenSource stop)
    {
        string? failure = null;
        try
        {
            await fetcher.FetchAsync(source, store.Directory, new Kept(this, stop), stop.Token).ConfigureAwait(false);
        }
        catch (ModelFetchException ex)
        {
            LogFetchFailed(ex);
            failure = ex.Message;
        }
        catch (OperationCanceledException)
        {
            failure = "NeonSift was closed before the model had arrived. What has arrived is kept.";
        }
        catch (Exception ex)
        {
            // Whatever else a download or a zip can throw: it is said on the screen, and the engine carries on.
            LogFetchFailed(ex);
            failure = $"The model could not be fetched: {ex.Message}";
        }

        lock (_gate)
        {
            // Stopped, or stopped and started again, while this ran: its outcome is nobody's news.
            if (ReferenceEquals(_stop, stop))
            {
                _failure = failure;
                _fetchedThisRun = failure is null;
                _stop = null;
            }
        }

        stop.Dispose();
    }

    /// <summary>What of the model is not in place right now, in words; null when all of it is.</summary>
    private string? Missing() =>
        store.ImageProblem(ModelManifest.DefaultBackend) ?? store.TextProblem(ModelManifest.DefaultBackend);

    /// <summary>Why this engine does not download the model that is missing; null when it does.</summary>
    private string? WhyNotOffered()
    {
        if (store.Manifest is not { } manifest)
        {
            return store.Problem;
        }

        return source.Covers(manifest)
            ? null
            : $"NeonSift does not know where to download {manifest.Id} ({manifest.Version}) from. It downloads only the model it was built for; the files of this one are put in the models folder by hand.";
    }

    private ModelSetup With(string state, string? detail = null, double? progress = null) => new(
        state, detail, progress,
        DownloadBytes: WhyNotOffered() is null ? source.DownloadBytes : 0,
        Model: store.Manifest?.Id,
        License: store.Manifest?.License);

    private sealed class Kept(ModelSetupService owner, CancellationTokenSource fetch) : IProgress<double>
    {
        public void Report(double value)
        {
            lock (owner._gate)
            {
                if (ReferenceEquals(owner._stop, fetch))
                {
                    owner._progress = Math.Clamp(value, 0, 1);
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Model: the download did not finish")]
    private partial void LogFetchFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Model: the note of the model not being wanted could not be written or removed")]
    private partial void LogNoteNotChanged(Exception exception);
}
