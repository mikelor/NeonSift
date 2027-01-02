using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using NeonSift.Contracts;
using NeonSift.Engine.Data;
using NeonSift.Engine.Inference;
using NeonSift.Engine.Power;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Ingestion;

/// <summary>
/// Runs the ingestion pipeline: walks the watched folders and pushes assets through the
/// stages, each with its own bounded queue and workers so slow I/O in one does not block
/// another. Progress lives in the catalog, so a run that is canceled, crashes or loses its
/// drive is picked up by the next run from where it stopped.
/// </summary>
internal sealed partial class IngestionService(
    CatalogDatabase database,
    VolumeCatalog volumes,
    Scanner scanner,
    IEnumerable<IPipelineStage> stages,
    IngestionStatusHub hub,
    Embedder embedder,
    EmbedThrottle throttle,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<IngestionService> logger,
    Search.SearchIndexWarmup? searchIndex = null) : BackgroundService
{
    public const string ScanOnStartupKey = "Engine:ScanOnStartup";

    private const int QueueCapacity = 256;
    private static readonly TimeSpan s_statusInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>The longest the scan at start-up waits for the search index to be read.</summary>
    private static readonly TimeSpan s_longestBehindIndex = TimeSpan.FromSeconds(10);

    private readonly IPipelineStage[] _stages = [.. stages];
    private readonly SemaphoreSlim _oneRun = new(1, 1);

    // One slot: a request made while a run is in progress means "run once more afterwards";
    // further requests add nothing and TryWrite turns them away.
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    private CancellationTokenSource? _currentRun;
    private long _changes;
    private int _pendingRequests;

    // Held from reading the counts until they are published, so that counts read earlier never replace newer ones.
    private readonly Lock _resting = new();
    private TaskCompletionSource? _startUpScan;

    /// <summary>The result of the most recent run, or null before the first one ends.</summary>
    public IngestionRunResult? LastRun { get; private set; }

    /// <summary>True from the moment a run is requested until the pipeline is idle again.</summary>
    public bool IsBusy => Volatile.Read(ref _pendingRequests) > 0;

    /// <summary>
    /// Ends when the scan at start-up has been asked for, or there is none. Until then it may be waiting for the
    /// search index, and a scan that nobody asked for (<see cref="LiveFolders"/>) waits with it.
    /// </summary>
    public Task StartUpScanAsked => Volatile.Read(ref _startUpScan)?.Task ?? Task.CompletedTask;

    /// <summary>Asks for a scan of every watched folder. Returns at once.</summary>
    public void RequestScan()
    {
        if (_requests.Writer.TryWrite(true))
        {
            Interlocked.Increment(ref _pendingRequests);
        }
    }

    /// <summary>Stops the run in progress, if any. What it has stored stays stored.</summary>
    public void CancelCurrentRun()
    {
        try
        {
            Volatile.Read(ref _currentRun)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run ended between the read and the cancel; nothing left to stop.
        }
    }

    /// <summary>The live status while a run is in progress; fresh catalog totals otherwise.</summary>
    public IngestionStatus GetStatus()
    {
        RefreshRestingStatus();
        return hub.Current;
    }

    /// <summary>Runs the pipeline once, from walking the watched folders to an empty queue.</summary>
    public async Task<IngestionRunResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        await _oneRun.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Volatile.Write(ref _currentRun, run);

        var counters = new IngestionCounters();
        var started = Stopwatch.GetTimestamp();
        var offlineRoots = 0;
        var canceled = false;
        var reattached = 0;

        try
        {
            using var reporting = CancellationTokenSource.CreateLinkedTokenSource(run.Token);
            var reporter = ReportAsync(counters, started, reporting.Token);
            try
            {
                offlineRoots = await RunPipelineAsync(counters, run).ConfigureAwait(false);

                // Again now that every file was read: one that failed, or was renamed or lost, hides nothing.
                LogPaired(await database.WriteAsync((connection, transaction) => PairStore.Refresh(connection, transaction, run.Token), run.Token).ConfigureAwait(false));

                // Now that every file found has been hashed: photos in albums that were lost sight of.
                if (database.Read(MarkedPhotoStore.AnyLost))
                {
                    // Found again as one file of a pair, the other file is in its albums and under its tags too.
                    var found = await database.WriteAsync(
                        (connection, transaction) =>
                        {
                            var attached = MarkedPhotoStore.Reattach(connection, transaction);
                            PairStore.Share(connection, transaction);
                            return attached;
                        }, run.Token).ConfigureAwait(false);
                    LogReattached(found);
                    reattached = found;
                }
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested)
            {
                canceled = true;
            }
            finally
            {
                await reporting.CancelAsync().ConfigureAwait(false);
                await reporter.ConfigureAwait(false);
            }

            var result = new IngestionRunResult(
                counters.Discovered, counters.Unchanged, counters.Added, counters.Changed, counters.Restored, counters.Missing,
                counters.CloudOnly, counters.Hashed, counters.Relinked, counters.Thumbnailed, counters.Embedded, counters.Failed, offlineRoots, canceled,
                Stopwatch.GetElapsedTime(started));

            // Said in the status, for a screen that shows photos: counts alone do not say that a
            // file went missing, came back or was renamed.
            if (result.Added + result.Changed + result.Restored + result.Missing + result.Relinked + reattached > 0)
            {
                Interlocked.Increment(ref _changes);
            }

            LastRun = result;
            LogRunFinished(result);
            PublishResting();
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            hub.Publish(new Faulted("ingestion", ex.GetType().Name));
            throw;
        }
        finally
        {
            Volatile.Write(ref _currentRun, null);
            _oneRun.Release();
        }
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Here and not in ExecuteAsync, which runs beside the services that are started next.
        Volatile.Write(ref _startUpScan, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // A catalog from before pairs (migration 014) has them from here on, with or without a scan.
            LogPaired(await database.WriteAsync((connection, transaction) => PairStore.Refresh(connection, transaction, stoppingToken), stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            // The next scan tries again; until then a RAW and its JPEG are two photos, as they were.
            LogPairingFailed(ex);
        }

        PublishResting();

        var scanOnStartup = !string.Equals(configuration[ScanOnStartupKey], "false", StringComparison.OrdinalIgnoreCase);
        var first = scanOnStartup && database.Read(connection => VolumeStore.ListRoots(connection)).Count > 0
            ? RequestFirstScanAsync(searchIndex?.ExecuteTask ?? Task.CompletedTask, s_longestBehindIndex, stoppingToken)
            : Task.CompletedTask;
        if (first.IsCompleted)
        {
            _startUpScan?.TrySetResult();
        }

        try
        {
            await foreach (var _ in _requests.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Reported through the status as Faulted. The service stays up so the
                    // next request can try again.
                    LogRunFailed(ex);
                }
                finally
                {
                    Interlocked.Decrement(ref _pendingRequests);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }

        await first.ConfigureAwait(false);
    }

    /// <summary>
    /// The scan at start-up, once the search index has been read: both read the whole catalog, and side by side the
    /// index took a fifth longer, which the first search waits for (design 5.2). A scan asked for meanwhile does not wait.
    /// Internal so tests need no library to read.
    /// </summary>
    internal async Task RequestFirstScanAsync(Task indexRead, TimeSpan longest, CancellationToken stoppingToken)
    {
        Interlocked.CompareExchange(ref _startUpScan, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), null);
        try
        {
            await indexRead.WaitAsync(longest, time, stoppingToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A catalog on a slow disk: what is new in the folders is not put off any longer.
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        RequestScan();
        _startUpScan?.TrySetResult();
    }

    public override void Dispose()
    {
        _oneRun.Dispose();
        base.Dispose();
    }

    /// <returns>The number of watched folders skipped because their volume is offline.</returns>
    private async Task<int> RunPipelineAsync(IngestionCounters counters, CancellationTokenSource run)
    {
        var cancellationToken = run.Token;
        var mounts = await volumes.RefreshMountsAsync(cancellationToken).ConfigureAwait(false);
        var knownVolumes = database.Read(connection => VolumeStore.ListVolumes(connection)).ToDictionary(v => v.VolumeId);
        var roots = database.Read(connection => VolumeStore.ListRoots(connection));
        var context = new PipelineRun(mounts, counters, volumes.IsStillMounted);
        var offlineRoots = roots.Count(root => !mounts.ContainsKey(root.VolumeId));

        // The first queue has no bound, so the walk never waits for hashing: it finishes at the
        // speed of directory listings and the status can say how much work there is. An asset
        // id is eight bytes, and everything queued is also in the catalog. Later queues are
        // bounded, so a slow stage holds back the ones before it, unless the stage says otherwise.
        var queues = _stages
            .Select((stage, i) => i == 0 || !stage.HoldsBackEarlierStages ? Channel.CreateUnbounded<long>() : Channel.CreateBounded<long>(QueueCapacity))
            .ToArray();
        var tasks = new List<Task>();

        // What earlier runs left for the later stages is looked up before this run can add to it, so that no photo
        // gets to a stage twice: one that fails would count as two. A stage that is not ready yet (the NPU is still
        // starting) cannot say now; what this run hands it meanwhile is remembered, and left out when it can.
        var left = _stages.Select((stage, i) => i > 0 && stage.ReadyAsync(cancellationToken).IsCompletedSuccessfully ? database.Read(stage.FindPending) : null).ToArray();
        var handed = left.Select((known, i) => i > 0 && known is null ? new ConcurrentDictionary<long, bool>() : null).ToArray();

        // Feeds the first stage: what earlier runs left, then everything the walk finds.
        var feedFirst = Guarded(run, async () =>
        {
            var first = queues.Length > 0 ? queues[0].Writer : null;

            async ValueTask EmitAsync(long assetId, CancellationToken token)
            {
                if (first is not null)
                {
                    counters.AddQueued();
                    await first.WriteAsync(assetId, token).ConfigureAwait(false);
                }
            }

            if (first is not null)
            {
                foreach (var assetId in database.Read(_stages[0].FindPending))
                {
                    await EmitAsync(assetId, cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var root in roots)
            {
                if (!mounts.TryGetValue(root.VolumeId, out var mountPath))
                {
                    // Offline: its assets stay as they are. Nothing is marked missing.
                    continue;
                }

                counters.ScanningVolume = knownVolumes.TryGetValue(root.VolumeId, out var volume) ? volume.Label : string.Empty;
                await scanner.ScanRootAsync(
                    root.VolumeId, mountPath, root.RelativePath, counters, EmitAsync,
                    () => !context.IsVolumeGone(root.VolumeId), cancellationToken).ConfigureAwait(false);

                // The files of this folder are known now, long before they are read: a RAW goes behind its JPEG at once.
                // (Again when every file has been read, in RunOnceAsync: one that failed or was lost hides nothing.)
                await database.WriteAsync((connection, transaction) => PairStore.Refresh(connection, transaction, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            counters.ScanningVolume = null;
        });
        tasks.Add(feedFirst);

        var upstream = feedFirst;
        for (var i = 0; i < _stages.Length; i++)
        {
            var stage = _stages[i];
            var input = queues[i];
            var output = i + 1 < queues.Length ? queues[i + 1].Writer : null;
            var (leftHere, handedHere, handedOn) = (left[i], handed[i], i + 1 < handed.Length ? handed[i + 1] : null);
            var isFirst = i == 0;

            // Later stages also pick up what earlier runs left for them.
            var feed = isFirst
                ? Task.CompletedTask
                : Guarded(run, async () =>
                {
                    await stage.ReadyAsync(cancellationToken).ConfigureAwait(false);
                    foreach (var assetId in leftHere ?? database.Read(stage.FindPending))
                    {
                        if (handedHere?.ContainsKey(assetId) != true)
                        {
                            counters.AddQueued();
                            await input.Writer.WriteAsync(assetId, cancellationToken).ConfigureAwait(false);
                        }
                    }
                });

            // The queue closes when nothing can add to it any more, whatever the reason.
            var producers = Task.WhenAll(upstream, feed);
            var close = producers.ContinueWith(
                static (_, state) => ((ChannelWriter<long>)state!).TryComplete(),
                input.Writer, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            var workers = Task.WhenAll(Enumerable.Range(0, stage.Concurrency).Select(_ => Guarded(run, async () =>
            {
                await stage.ReadyAsync(cancellationToken).ConfigureAwait(false);
                await foreach (var assetId in input.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    var next = await stage.ProcessAsync(assetId, context, cancellationToken).ConfigureAwait(false);
                    counters.AddProcessed();

                    if (output is null)
                    {
                        counters.AddFinished();
                    }
                    else if (next is { } forward)
                    {
                        counters.AddQueued();
                        handedOn?.TryAdd(forward, true);
                        await output.WriteAsync(forward, cancellationToken).ConfigureAwait(false);
                    }
                }
            })));

            tasks.Add(feed);
            tasks.Add(close);
            tasks.Add(workers);
            upstream = workers;
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return offlineRoots;
    }

    /// <summary>
    /// Runs part of the pipeline; if it fails, stops the rest so nothing waits for ever on a
    /// queue that is no longer read or written.
    /// </summary>
    private static async Task Guarded(CancellationTokenSource run, Func<Task> work)
    {
        try
        {
            await Task.Yield();
            await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await run.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Publishes progress a few times a second instead of once per file.</summary>
    private async Task ReportAsync(IngestionCounters counters, long started, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(s_statusInterval, time);
        try
        {
            // The first report comes after one interval, so a run that has nothing to do
            // goes from idle to idle without flickering through "processing".
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (counters.ScanningVolume is { } label)
                {
                    hub.Publish(new Scanning(label, counters.Discovered));
                }
                else
                {
                    var seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
                    hub.Publish(new Processing(
                        counters.Hashed, counters.Thumbnailed, counters.Embedded,
                        Math.Max(0, counters.Queued - counters.Processed),
                        seconds > 0 ? Math.Round(counters.Finished / seconds, 1) : 0,
                        embedder.IsStarting ? Embedder.NoBackend : embedder.BackendId,
                        embedder.IsReady ? throttle.Current.Reason : null));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The run ended; the caller publishes the final status.
        }
    }

    /// <summary>
    /// Publishes the resting status again. For when something other than a run changed what
    /// it should say: embedding has been held, or let go.
    /// </summary>
    public void RefreshRestingStatus()
    {
        if (_oneRun.CurrentCount > 0 && hub.Current is Idle or Paused)
        {
            PublishResting();
        }
    }

    /// <summary>
    /// The same, between runs: waits for one under way, and none begins until it is said. For a change in the
    /// catalog itself, which the end of that run may have been too early to count.
    /// </summary>
    public async Task RefreshRestingStatusAsync(CancellationToken cancellationToken)
    {
        await _oneRun.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (hub.Current is Idle or Paused)
            {
                PublishResting();
            }
        }
        finally
        {
            _oneRun.Release();
        }
    }

    private void PublishResting()
    {
        lock (_resting)
        {
            hub.Publish(ReadIdle());
        }
    }

    /// <summary>
    /// Nothing is running: idle, unless photos are waiting to be embedded only because
    /// embedding is held (battery saver, heat), which is said so the wait is not a mystery.
    /// </summary>
    private IngestionStatus ReadIdle()
    {
        var counts = database.Read(AssetStore.Count);
        if (embedder.IsReady && throttle.Current is { Pace: EmbedPace.Held, Reason: { } reason } &&
            database.Read(connection => EmbeddingStore.ListAwaitingEmbedding(connection).Count) > 0)
        {
            return new Paused(reason);
        }

        return new Idle(counts.Assets, counts.Browsable, counts.Searchable, Volatile.Read(ref _changes));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Photos in albums or with tags whose file had gone: {Found} found again")]
    private partial void LogReattached(int found);

    [LoggerMessage(Level = LogLevel.Debug, Message = "RAW+JPEG pairs looked for: {Changed} files changed sides")]
    private partial void LogPaired(int changed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "RAW+JPEG pairs could not be looked for at start-up")]
    private partial void LogPairingFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Ingestion run finished: {Result}")]
    private partial void LogRunFinished(IngestionRunResult result);

    [LoggerMessage(Level = LogLevel.Error, Message = "Ingestion run failed")]
    private partial void LogRunFailed(Exception exception);
}
