namespace NeonSift.Engine.Ingestion;

/// <summary>Running totals for one ingestion run. Written from several stages at once.</summary>
internal sealed class IngestionCounters
{
    private int _discovered;
    private int _unchanged;
    private int _added;
    private int _changed;
    private int _restored;
    private int _missing;
    private int _cloudOnly;
    private int _queued;
    private int _processed;
    private int _hashed;
    private int _relinked;
    private int _thumbnailed;
    private int _embedded;
    private int _finished;
    private int _failed;

    /// <summary>The volume being walked, or null once the walk is over.</summary>
    public volatile string? ScanningVolume;

    public int Discovered => Volatile.Read(ref _discovered);

    public int Unchanged => Volatile.Read(ref _unchanged);

    public int Added => Volatile.Read(ref _added);

    public int Changed => Volatile.Read(ref _changed);

    public int Restored => Volatile.Read(ref _restored);

    public int Missing => Volatile.Read(ref _missing);

    public int CloudOnly => Volatile.Read(ref _cloudOnly);

    /// <summary>Pieces of work put on a stage's queue, over all stages.</summary>
    public int Queued => Volatile.Read(ref _queued);

    /// <summary>Pieces of work a stage has finished with, whatever the outcome.</summary>
    public int Processed => Volatile.Read(ref _processed);

    /// <summary>Assets the last stage has finished with: the pipeline's output.</summary>
    public int Finished => Volatile.Read(ref _finished);

    public int Thumbnailed => Volatile.Read(ref _thumbnailed);

    public int Embedded => Volatile.Read(ref _embedded);

    public int Hashed => Volatile.Read(ref _hashed);

    public int Relinked => Volatile.Read(ref _relinked);

    public int Failed => Volatile.Read(ref _failed);

    public void AddDiscovered() => Interlocked.Increment(ref _discovered);

    public void AddUnchanged() => Interlocked.Increment(ref _unchanged);

    public void AddAdded() => Interlocked.Increment(ref _added);

    public void AddChanged() => Interlocked.Increment(ref _changed);

    public void AddRestored() => Interlocked.Increment(ref _restored);

    public void AddMissing(int count = 1) => Interlocked.Add(ref _missing, count);

    public void AddCloudOnly() => Interlocked.Increment(ref _cloudOnly);

    public void AddQueued() => Interlocked.Increment(ref _queued);

    public void AddProcessed() => Interlocked.Increment(ref _processed);

    public void AddHashed() => Interlocked.Increment(ref _hashed);

    public void AddThumbnailed() => Interlocked.Increment(ref _thumbnailed);

    public void AddEmbedded(int count) => Interlocked.Add(ref _embedded, count);

    public void AddFinished() => Interlocked.Increment(ref _finished);

    public void AddRelinked() => Interlocked.Increment(ref _relinked);

    public void AddFailed() => Interlocked.Increment(ref _failed);
}

/// <summary>What one ingestion run did.</summary>
/// <param name="Discovered">Supported files seen on disk.</param>
/// <param name="Unchanged">Files skipped because size and modified time matched the catalog.</param>
/// <param name="Added">Files not in the catalog before.</param>
/// <param name="Changed">Files whose size or modified time changed.</param>
/// <param name="Restored">Files that had been missing and are back unchanged.</param>
/// <param name="Missing">Catalog entries whose file is gone.</param>
/// <param name="CloudOnly">Files left alone because reading them would download them.</param>
/// <param name="Hashed">Files hashed, including the relinked ones.</param>
/// <param name="Relinked">Moved or renamed files matched to their existing catalog entry.</param>
/// <param name="Thumbnailed">Files made browsable, including duplicates that shared an existing thumbnail.</param>
/// <param name="Embedded">Files made searchable, including duplicates that shared an existing embedding.</param>
/// <param name="Failed">Files a stage could not process.</param>
/// <param name="OfflineRoots">Watched folders skipped because their volume is not mounted.</param>
/// <param name="Cancelled">True when the run was stopped before it finished.</param>
internal sealed record IngestionRunResult(
    int Discovered,
    int Unchanged,
    int Added,
    int Changed,
    int Restored,
    int Missing,
    int CloudOnly,
    int Hashed,
    int Relinked,
    int Thumbnailed,
    int Embedded,
    int Failed,
    int OfflineRoots,
    bool Cancelled,
    TimeSpan Duration);
