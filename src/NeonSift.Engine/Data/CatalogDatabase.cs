using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Data;

/// <summary>
/// The catalog's SQLite file. All writes go through one connection, fed by a channel, so
/// SQLite never sees two writers; reads use short-lived pooled connections, which WAL mode
/// lets run alongside the writer.
/// </summary>
internal sealed partial class CatalogDatabase : IAsyncDisposable
{
    private readonly ILogger<CatalogDatabase> _logger;
    private readonly string _readConnectionString;
    private readonly SqliteConnection _writer;
    private readonly Channel<PendingWrite> _writes;
    private readonly Task _writeLoop;
    private int _disposed;
    private long _writeVersion;
    private readonly Action _committed;

    public CatalogDatabase(CatalogOptions options, ILogger<CatalogDatabase> logger)
        : this(options, logger, Migrator.Embedded)
    {
    }

    internal CatalogDatabase(CatalogOptions options, ILogger<CatalogDatabase> logger, IReadOnlyList<Migration> migrations)
    {
        _logger = logger;
        Path = options.DatabasePath;
        Directory.CreateDirectory(options.DataDirectory);

        var writeConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false,
        }.ToString();

        _readConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Mode = SqliteOpenMode.ReadOnly,
            ForeignKeys = true,
            Pooling = true,
        }.ToString();

        _writer = new SqliteConnection(writeConnectionString);
        try
        {
            _writer.Open();

            // WAL is a property of the file; synchronous is per connection. NORMAL in WAL mode
            // cannot corrupt the database; a power cut can lose the last few transactions,
            // which a rescan repairs.
            Execute(_writer, "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");

            var before = Migrator.GetVersion(_writer);
            var applied = Migrator.Apply(_writer, migrations);
            SchemaVersion = Migrator.GetVersion(_writer);
            LogOpened(Path, before, SchemaVersion, applied);
        }
        catch
        {
            _writer.Dispose();
            throw;
        }

        _committed = () => Interlocked.Increment(ref _writeVersion);
        _writes = Channel.CreateBounded<PendingWrite>(
            new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        _writeLoop = Task.Run(RunWriteLoopAsync);
    }

    /// <summary>Full path of the database file.</summary>
    public string Path { get; }

    /// <summary>The schema version after migrations ran.</summary>
    public int SchemaVersion { get; }

    /// <summary>
    /// Goes up every time the writer finishes a piece of work. Something that keeps a copy of
    /// catalog data in memory (the search index) compares it to know whether the copy may be stale.
    /// </summary>
    public long WriteVersion => Interlocked.Read(ref _writeVersion);

    /// <summary>
    /// Runs a query on a pooled read-only connection. SQLite calls are synchronous, so this
    /// is too; keep the work short.
    /// </summary>
    public T Read<T>(Func<SqliteConnection, T> query)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);

        using var connection = new SqliteConnection(_readConnectionString);
        connection.Open();
        return query(connection);
    }

    /// <summary>
    /// Queues work for the single writer. The work runs inside a transaction that commits
    /// when it returns and rolls back when it throws; the exception reaches the caller.
    /// </summary>
    public async Task<T> WriteAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);

        var write = new PendingWrite<T>(work, cancellationToken);
        await _writes.Writer.WriteAsync(write, cancellationToken).ConfigureAwait(false);
        return await write.Completion.ConfigureAwait(false);
    }

    /// <summary>
    /// The same, for what a person made: an album, a tag. When this returns, the write is on
    /// the disk and a power cut does not take it. Everything else in the catalog can be made
    /// again from the photos and is written the fast way (<c>synchronous = NORMAL</c>), which
    /// can lose the last writes; these cannot be made again, so this one waits for the disk
    /// (<c>FULL</c>, for this transaction only). It costs a few milliseconds, once per thing a
    /// person does.
    /// </summary>
    public async Task<T> WriteDurablyAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);

        var write = new PendingWrite<T>(work, cancellationToken) { IsDurable = true };
        await _writes.Writer.WriteAsync(write, cancellationToken).ConfigureAwait(false);
        return await write.Completion.ConfigureAwait(false);
    }

    /// <inheritdoc cref="WriteAsync{T}"/>
    public Task WriteAsync(Action<SqliteConnection, SqliteTransaction> work, CancellationToken cancellationToken) =>
        WriteAsync(
            (connection, transaction) =>
            {
                work(connection, transaction);
                return true;
            },
            cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // Finish what is queued, then close. Closing the last connection checkpoints the WAL.
        _writes.Writer.Complete();
        await _writeLoop.ConfigureAwait(false);
        await _writer.DisposeAsync().ConfigureAwait(false);

        using var pooled = new SqliteConnection(_readConnectionString);
        SqliteConnection.ClearPool(pooled);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private async Task RunWriteLoopAsync()
    {
        await foreach (var write in _writes.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                // Set outside the transaction, where SQLite takes it, and put back whatever happens:
                // the next write is a scan's again.
                if (write.IsDurable)
                {
                    Execute(_writer, "PRAGMA synchronous = FULL;");
                }

                try
                {
                    using var transaction = _writer.BeginTransaction();
                    write.Run(_writer, transaction, _committed);
                }
                finally
                {
                    if (write.IsDurable)
                    {
                        Execute(_writer, "PRAGMA synchronous = NORMAL;");
                    }
                }
            }
            catch (SqliteException ex)
            {
                // Only BeginTransaction or the rollback can throw here; the work reports its
                // own failures. Tell the caller and keep the loop alive for the next write.
                LogWriteLoopError(ex);
                write.Fail(ex);
            }
        }
    }

    private abstract class PendingWrite
    {
        /// <summary>Whether the write waits for the disk (<see cref="WriteDurablyAsync{T}"/>).</summary>
        public bool IsDurable { get; init; }

        public abstract void Run(SqliteConnection connection, SqliteTransaction transaction, Action committed);

        public abstract void Fail(Exception exception);
    }

    private sealed class PendingWrite<T>(Func<SqliteConnection, SqliteTransaction, T> work, CancellationToken cancellationToken)
        : PendingWrite
    {
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Completion => _completion.Task;

        public override void Run(SqliteConnection connection, SqliteTransaction transaction, Action committed)
        {
            // Canceled while queued: skip the work. Once it has started it runs to the end,
            // so a write is never half applied.
            if (cancellationToken.IsCancellationRequested)
            {
                _completion.TrySetCanceled(cancellationToken);
                return;
            }

            try
            {
                var result = work(connection, transaction);
                transaction.Commit();

                // Before the caller hears of it, so a reader it starts next already sees the new version.
                committed();
                _completion.TrySetResult(result);
            }
            catch (Exception ex)
            {
                // Handed to the caller through the task; the transaction rolls back on dispose.
                _completion.TrySetException(ex);
            }
        }

        public override void Fail(Exception exception) => _completion.TrySetException(exception);
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Catalog opened at {Path}: schema version {Before} -> {After} ({Applied} migrations applied)")]
    private partial void LogOpened(string path, int before, int after, int applied);

    [LoggerMessage(Level = LogLevel.Error, Message = "Catalog writer could not start or end a transaction")]
    private partial void LogWriteLoopError(Exception exception);
}
