using JobRadar.Data;

namespace JobRadar.Sources;

/// <summary>
/// Runs each active board on a timer while the app runs: starred boards every 5 minutes, others
/// every 15, with ±10% jitter. At most <c>workers</c> runs at once, and a board never overlaps
/// itself. One background loop sleeps on the injected clock until the next board is due.
/// </summary>
public sealed class FetchScheduler : IAsyncDisposable
{
    // Per-source intervals come later.
    public static readonly TimeSpan StarredInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    private readonly SourceStore _store;
    private readonly Func<SourceRow, CancellationToken, Task> _run;
    private readonly TimeProvider _time;
    private readonly Random _random;
    private readonly SemaphoreSlim _workers;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<long, Board> _boards = [];
    private readonly PriorityQueue<(long Id, int Version), (DateTimeOffset At, long Order)> _queue = new();
    private readonly HashSet<Task> _running = [];

    // By id, not on the board object, so a board dropped and re-added mid-run can't overlap itself.
    private readonly HashSet<long> _runningIds = [];
    private TaskCompletionSource _wake = NewWake();
    private (Task Wake, Task Delay)? _sleep;
    private Task? _loop;
    private long _order;
    private int _inFlight;
    private int _disposed;

    public FetchScheduler(SourceStore store, Func<SourceRow, CancellationToken, Task> run, TimeProvider? time = null, Random? random = null, int workers = 6)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
        (_store, _run, _time, _random) = (store, run, time ?? TimeProvider.System, random ?? Random.Shared);
        _workers = new SemaphoreSlim(workers, workers);
    }

    /// <summary>True when no run is in flight and the loop is asleep with nothing to wake it: for tests.</summary>
    internal bool IsIdle
    {
        get
        {
            lock (_lock)
            {
                return _inFlight == 0 && _sleep is { } sleep && !sleep.Wake.IsCompleted && !sleep.Delay.IsCompleted;
            }
        }
    }

    /// <summary>
    /// Loads the active boards and starts the loop. Starred boards are due now, in list order; the
    /// others are spread evenly across the first 15 minutes.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed == 1, this);
        var rows = _store.ListActive();
        lock (_lock)
        {
            if (_loop is not null)
            {
                throw new InvalidOperationException("The scheduler has already started.");
            }

            var now = _time.GetUtcNow();
            var others = rows.Where(r => !r.Starred).ToList();
            foreach (var row in rows.Where(r => r.Starred))
            {
                Schedule(Add(row), now);
            }

            // Board i goes in slot i of n, moved by up to 10% of a slot either way.
            for (var i = 0; i < others.Count; i++)
            {
                var slots = Math.Max(0, i + Jitter());
                Schedule(Add(others[i]), now + (Interval * slots / others.Count));
            }

            _loop = Task.Run(LoopAsync, CancellationToken.None);
        }
    }

    /// <summary>Makes a board due now; if it's running, it runs again right after. False if it isn't scheduled.</summary>
    public bool FetchNow(long sourceId)
    {
        lock (_lock)
        {
            if (_disposed == 1 || !_boards.TryGetValue(sourceId, out var board))
            {
                return false;
            }

            if (_runningIds.Contains(sourceId))
            {
                // Not queued: the run could end, and reschedule the board over the entry, before the loop saw it.
                board.RunAgain = true;
                return true;
            }

            Schedule(board, DateTimeOffset.MinValue);
            _wake.TrySetResult();
            return true;
        }
    }

    /// <summary>
    /// Reloads the active boards: new ones are due now and ones no longer active are dropped.
    /// A starred change takes effect at the board's next scheduling.
    /// </summary>
    public void Refresh()
    {
        ObjectDisposedException.ThrowIf(_disposed == 1, this);
        var rows = _store.ListActive();
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            foreach (var row in rows)
            {
                if (_boards.TryGetValue(row.Id, out var board))
                {
                    board.Row = row;
                }
                else
                {
                    Schedule(Add(row), now);
                }
            }

            // A dropped board's queue entries go stale, and a running one isn't rescheduled.
            foreach (var id in _boards.Keys.Except(rows.Select(r => r.Id)).ToList())
            {
                _boards.Remove(id);
            }

            _wake.TrySetResult();
        }
    }

    /// <summary>Cancels running fetches, then waits for the loop and every running fetch to finish.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        Task[] running;
        lock (_lock)
        {
            _wake.TrySetResult();
        }

        if (_loop is { } loop)
        {
            await loop.ConfigureAwait(false);
        }

        lock (_lock)
        {
            running = [.. _running];
        }

        await Task.WhenAll(running).ConfigureAwait(false);
        _stop.Dispose();
        _workers.Dispose();
    }

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task LoopAsync()
    {
        var token = _stop.Token;
        try
        {
            while (true)
            {
                Board? next;
                Task wake;
                TimeSpan sleep;
                lock (_lock)
                {
                    _sleep = null;
                    if (_wake.Task.IsCompleted)
                    {
                        _wake = NewWake();
                    }

                    wake = _wake.Task;
                    next = TakeDue(out sleep);
                }

                if (next is not null)
                {
                    await _workers.WaitAsync(token).ConfigureAwait(false);
                    var row = next.Row;
                    var task = Task.Run(() => RunAsync(next, row), CancellationToken.None);
                    lock (_lock)
                    {
                        _running.RemoveWhere(t => t.IsCompleted);
                        _running.Add(task);
                    }

                    continue;
                }

                using var sleeping = CancellationTokenSource.CreateLinkedTokenSource(token);
                var delay = Task.Delay(sleep, _time, sleeping.Token);
                lock (_lock)
                {
                    _sleep = (wake, delay);
                }

                await Task.WhenAny(wake, delay).ConfigureAwait(false);
                await sleeping.CancelAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    /// <summary>The earliest due board that isn't running, marked running; otherwise how long to sleep.</summary>
    private Board? TakeDue(out TimeSpan sleep)
    {
        var now = _time.GetUtcNow();
        while (_queue.TryPeek(out var entry, out var due))
        {
            if (!_boards.TryGetValue(entry.Id, out var board) || board.Version != entry.Version)
            {
                _queue.Dequeue();
                continue;
            }

            if (due.At > now)
            {
                sleep = due.At - now;
                return null;
            }

            _queue.Dequeue();
            if (_runningIds.Contains(entry.Id))
            {
                // Due while a run of this board is going (even one from before it was re-added):
                // it runs again right after.
                board.RunAgain = true;
                continue;
            }

            _runningIds.Add(entry.Id);
            _inFlight++;
            sleep = TimeSpan.Zero;
            return board;
        }

        sleep = Timeout.InfiniteTimeSpan;
        return null;
    }

    private async Task RunAsync(Board board, SourceRow row)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        try
        {
            await _run(row, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // Shutdown, not a failure.
        }
#pragma warning disable CA1031 // A run's failure must never stop the scheduler.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Logging comes later; the board is rescheduled as usual.
        }
        finally
        {
            _workers.Release();
        }

        Finished(board);
    }

    private void Finished(Board board)
    {
        lock (_lock)
        {
            _runningIds.Remove(board.Row.Id);
            _inFlight--;
            if (!_stop.IsCancellationRequested && _boards.TryGetValue(board.Row.Id, out var current))
            {
                if (current.RunAgain)
                {
                    current.RunAgain = false;
                    Schedule(current, DateTimeOffset.MinValue);
                }
                else if (current == board)
                {
                    var interval = board.Row.Starred ? StarredInterval : Interval;
                    Schedule(board, _time.GetUtcNow() + (interval * (1 + Jitter())));
                }

                // Otherwise the board was re-added and its own first run is still queued.
            }

            _wake.TrySetResult();
        }
    }

    private Board Add(SourceRow row) => _boards[row.Id] = new Board { Row = row };

    private void Schedule(Board board, DateTimeOffset due) => _queue.Enqueue((board.Row.Id, ++board.Version), (due, _order++));

    /// <summary>A factor in [-0.1, 0.1). Called only under the lock, since Random isn't thread-safe.</summary>
    private double Jitter() => (_random.NextDouble() * 0.2) - 0.1;

    private sealed class Board
    {
        public required SourceRow Row { get; set; }

        public int Version { get; set; }

        public bool RunAgain { get; set; }
    }
}
