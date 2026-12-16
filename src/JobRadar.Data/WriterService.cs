using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace JobRadar.Data;

/// <summary>
/// Owns the single writer connection. Jobs queue on a channel and run one at a time on one
/// background task, each in its own BEGIN IMMEDIATE transaction; results and errors go back to
/// the caller's task. Runs PRAGMA optimize at open and hourly, and optimizes and checkpoints the
/// WAL when disposed.
/// </summary>
public sealed class WriterService : IAsyncDisposable
{
    private static readonly TimeSpan _maintenanceInterval = TimeSpan.FromHours(1);

    private readonly Channel<IJob> _jobs = Channel.CreateUnbounded<IJob>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SqliteConnection _connection;
    private readonly ITimer _maintenanceTimer;
    private readonly Task _loop;
    private int _disposed;

    public WriterService(string databasePath)
        : this(databasePath, TimeProvider.System)
    {
    }

    public WriterService(string databasePath, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _connection = DbConnections.OpenWriter(databasePath);
        try
        {
            Db.RunMaintenance(_connection, MaintenancePragma.OptimizeAtOpen);
        }
        catch
        {
            _connection.Dispose();
            throw;
        }

        _loop = Task.Run(DrainAsync);
        // The hourly optimize is best-effort: its task isn't observed, so a failure, or an
        // ObjectDisposedException if the timer fires after shutdown, is ignored until logging exists.
        _maintenanceTimer = timeProvider.CreateTimer(_ => _ = RunMaintenance(), null, _maintenanceInterval, _maintenanceInterval);
    }

    private interface IJob
    {
        void Run(SqliteConnection connection);
    }

    /// <summary>Queues work that runs inside its own immediate transaction and returns its result.</summary>
    public Task<T> WriteAsync<T>(Func<SqliteConnection, T> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Enqueue(new Job<T>(connection => Db.ImmediateTransaction(connection, () => work(connection)), cancellationToken));
    }

    /// <summary>Queues work that runs inside its own immediate transaction.</summary>
    public Task WriteAsync(Action<SqliteConnection> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return WriteAsync(connection =>
        {
            work(connection);
            return true;
        }, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _jobs.Writer.TryComplete();
        await _maintenanceTimer.DisposeAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        try
        {
            Db.RunMaintenance(_connection, MaintenancePragma.Optimize);
            Db.RunMaintenance(_connection, MaintenancePragma.CheckpointTruncate);
        }
        finally
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Queues a plain PRAGMA optimize, outside any transaction. The timer calls this hourly.</summary>
    internal Task RunMaintenance() =>
        Enqueue(new Job<bool>(connection =>
        {
            Db.RunMaintenance(connection, MaintenancePragma.Optimize);
            return true;
        }, CancellationToken.None));

    private Task<T> Enqueue<T>(Job<T> job)
    {
        if (job.CancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(job.CancellationToken);
        }

        return _jobs.Writer.TryWrite(job)
            ? job.Task
            : Task.FromException<T>(new ObjectDisposedException(nameof(WriterService)));
    }

    private async Task DrainAsync()
    {
        await foreach (var job in _jobs.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            job.Run(_connection);
        }
    }

    private sealed class Job<T>(Func<SqliteConnection, T> work, CancellationToken cancellationToken) : IJob
    {
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken CancellationToken => cancellationToken;

        public Task<T> Task => _completion.Task;

        public void Run(SqliteConnection connection)
        {
            // A job cancelled while it waited is skipped. Once it starts it runs to the end, so a
            // cancelled task always means nothing was written.
            if (cancellationToken.IsCancellationRequested)
            {
                _completion.TrySetCanceled(cancellationToken);
                return;
            }

            try
            {
                _completion.TrySetResult(work(connection));
            }
            catch (Exception exception)
            {
                _completion.TrySetException(exception);
            }
        }
    }
}
