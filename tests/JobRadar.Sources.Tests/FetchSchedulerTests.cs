using JobRadar.Data;
using Microsoft.Data.Sqlite;

namespace JobRadar.Sources.Tests;

public sealed class FetchSchedulerTests : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-scheduler-tests-").FullName;
    private readonly ManualTime _time = new();
    private readonly List<(string Board, TimeSpan At)> _starts = [];
    private readonly HashSet<string> _active = [];
    private readonly WriterService _writer;
    private readonly SourceStore _store;
    private Func<SourceRow, CancellationToken, Task> _behavior = (_, _) => Task.CompletedTask;
    private bool _overlapped;
    private int _mostAtOnce;

    public FetchSchedulerTests()
    {
        var path = Path.Combine(_folder, "test.db");
        Migrator.Migrate(path, Path.Combine(_folder, "backups"), DateTimeOffset.UnixEpoch);
        _writer = new WriterService(path);
        _store = new SourceStore(_writer, new DatabaseReader(path), _time);
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task StarredBoardsRunFirstAndTheRestAreSpread()
    {
        foreach (var (board, starred) in new[] { ("a", false), ("b", true), ("c", false), ("d", false) })
        {
            await Add(board, starred);
        }

        // One worker: with several, runs due at the same moment start in whatever order the
        // thread pool picks, so only one worker makes start order equal dispatch order.
        await using var scheduler = await Started(workers: 1);
        Assert.Equal("b", _starts[0].Board);
        await Step(scheduler, TimeSpan.FromSeconds(15), 64);

        // Three boards share 15 minutes: slot i starts at i × 5 minutes, ±10% of a slot.
        var firsts = ((string[])["a", "c", "d"]).Select(b => _starts.First(s => s.Board == b).At).ToList();
        for (var i = 0; i < 3; i++)
        {
            Assert.InRange(firsts[i], TimeSpan.FromMinutes(Math.Max(0, i - 0.1) * 5), TimeSpan.FromMinutes((i + 0.1) * 5) + TimeSpan.FromSeconds(15));
        }
    }

    [Fact]
    public async Task TheNextRunWaitsAboutOneInterval()
    {
        await Add("starred", true);
        await Add("other", false);
        await using var scheduler = await Started();
        await Step(scheduler, TimeSpan.FromSeconds(15), 140);

        Assert.InRange(Gap("starred"), TimeSpan.FromMinutes(4.5), TimeSpan.FromMinutes(5.5) + TimeSpan.FromSeconds(15));
        Assert.InRange(Gap("other"), TimeSpan.FromMinutes(13.5), TimeSpan.FromMinutes(16.5) + TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task FetchNowJumpsTheQueueAndNeverOverlapsARun()
    {
        await Add("a", false);
        var b = await Add("b", false);
        await using var scheduler = await Started();
        var before = _starts.Count;

        Assert.True(scheduler.FetchNow(b));
        await ManualTime.Until(() => scheduler.IsIdle);
        Assert.Equal(("b", TimeSpan.Zero), _starts[before]);

        var release = new TaskCompletionSource();
        _behavior = (row, ct) => row.BoardKey == "b" ? release.Task.WaitAsync(ct) : Task.CompletedTask;
        scheduler.FetchNow(b);
        await ManualTime.Until(() => Runs("b") == 2);
        scheduler.FetchNow(b);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(2, Runs("b"));

        release.SetResult();
        await ManualTime.Until(() => scheduler.IsIdle);
        Assert.Equal(3, Runs("b"));
        Assert.False(_overlapped);
    }

    [Fact]
    public async Task ABoardReAddedDuringItsRunWaitsForIt()
    {
        var x = await Add("x", true);
        var release = new TaskCompletionSource();
        _behavior = (_, ct) => release.Task.WaitAsync(ct);
        await using var scheduler = new FetchScheduler(_store, Record, _time, new Random(7));
        scheduler.Start();
        await ManualTime.Until(() => Runs("x") == 1);

        await _store.SetStatusAsync(x, SourceStatus.Disabled, TestContext.Current.CancellationToken);
        scheduler.Refresh();
        await _store.SetStatusAsync(x, SourceStatus.Active, TestContext.Current.CancellationToken);
        scheduler.Refresh();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(1, Runs("x"));

        release.SetResult();
        await ManualTime.Until(() => scheduler.IsIdle);
        Assert.Equal(2, Runs("x"));
        Assert.False(_overlapped);
    }

    [Fact]
    public async Task AtMostTheWorkerCountRunAtOnce()
    {
        foreach (var board in new[] { "a", "b", "c", "d" })
        {
            await Add(board, true);
        }

        var release = new TaskCompletionSource();
        _behavior = (_, ct) => release.Task.WaitAsync(ct);
        await using var scheduler = new FetchScheduler(_store, Record, _time, new Random(7), workers: 2);
        scheduler.Start();
        await ManualTime.Until(() => _starts.Count == 2);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(2, _starts.Count);

        release.SetResult();
        await ManualTime.Until(() => scheduler.IsIdle);
        Assert.Equal(4, _starts.Count);
        Assert.Equal(2, _mostAtOnce);
    }

    [Fact]
    public async Task RefreshAddsNewBoardsAndDropsDisabledOnes()
    {
        var a = await Add("a", true);
        await using var scheduler = await Started();

        await Add("b", true);
        await _store.SetStatusAsync(a, SourceStatus.Disabled, TestContext.Current.CancellationToken);
        scheduler.Refresh();
        await ManualTime.Until(() => scheduler.IsIdle);
        Assert.Equal(("b", TimeSpan.Zero), _starts[^1]);

        await Step(scheduler, TimeSpan.FromMinutes(1), 20);
        Assert.Equal(1, Runs("a"));
        Assert.True(Runs("b") >= 3);
    }

    [Fact]
    public async Task AThrowingRunDoesNotStopLaterRuns()
    {
        await Add("a", true);
        _behavior = (_, _) => throw new InvalidOperationException("Broken board.");
        await using var scheduler = await Started();
        await Step(scheduler, TimeSpan.FromMinutes(1), 12);

        Assert.True(Runs("a") >= 2);
    }

    [Fact]
    public async Task DisposeCancelsAndWaitsForRunsAndNothingStartsAfter()
    {
        await Add("a", true);
        var finished = false;
        _behavior = async (_, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            finally
            {
                await Task.Yield();
                finished = true;
            }
        };
        var scheduler = new FetchScheduler(_store, Record, _time, new Random(7));
        scheduler.Start();
        await ManualTime.Until(() => _starts.Count == 1);

        await scheduler.DisposeAsync();
        Assert.True(finished);
        _time.Advance(TimeSpan.FromHours(1));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Single(_starts);
    }

    [Fact]
    public async Task FetchNowAsARunEndsIsNeverLost()
    {
        var b = await Add("b", true);
        FetchScheduler? scheduler = null;
        var asked = 0;
        _behavior = (_, _) =>
        {
            // The last thing the run does, so it ends before the loop can wake up and see the request.
            if (scheduler is not null && asked < 50 && scheduler.FetchNow(b))
            {
                asked++;
            }

            return Task.CompletedTask;
        };
        await using var started = scheduler = new FetchScheduler(_store, Record, _time, new Random(7));
        scheduler.Start();
        await ManualTime.Until(() => scheduler.IsIdle);
        Assert.Equal((50, 51), (asked, Runs("b")));
    }

    [Fact]
    public async Task TwoPressesDuringOneRunLeadToOneMoreRun()
    {
        var b = await Add("b", true);
        var release = new TaskCompletionSource();
        _behavior = (_, ct) => release.Task.WaitAsync(ct);
        await using var scheduler = new FetchScheduler(_store, Record, _time, new Random(7));
        scheduler.Start();
        await ManualTime.Until(() => Runs("b") == 1);

        Assert.True(scheduler.FetchNow(b));
        Assert.True(scheduler.FetchNow(b));
        release.SetResult();
        await ManualTime.Until(() => scheduler.IsIdle);

        Assert.Equal(2, Runs("b"));
        Assert.False(_overlapped);
    }

    [Fact]
    public async Task ABoardTurnedOffDuringItsRunIsNotFetchedAgain()
    {
        var b = await Add("b", true);
        var release = new TaskCompletionSource();
        _behavior = (_, ct) => release.Task.WaitAsync(ct);
        await using var scheduler = new FetchScheduler(_store, Record, _time, new Random(7));
        scheduler.Start();
        await ManualTime.Until(() => Runs("b") == 1);

        // Asked for before it was turned off, so the request goes with the board.
        Assert.True(scheduler.FetchNow(b));
        await _store.SetStatusAsync(b, SourceStatus.Disabled, TestContext.Current.CancellationToken);
        scheduler.Refresh();
        Assert.False(scheduler.FetchNow(b));
        release.SetResult();
        await ManualTime.Until(() => scheduler.IsIdle);
        await Step(scheduler, FetchScheduler.Interval, 4);

        Assert.Equal(1, Runs("b"));
    }

    private async Task<FetchScheduler> Started(int workers = 6)
    {
        var scheduler = new FetchScheduler(_store, Record, _time, new Random(7), workers);
        scheduler.Start();
        await ManualTime.Until(() => scheduler.IsIdle);
        return scheduler;
    }

    private async Task<long> Add(string board, bool starred)
    {
        var id = await _store.AddSourceAsync("example-ats", board, null, TestContext.Current.CancellationToken);
        await _store.SetStarredAsync(id, starred, TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>Moves the clock in steps, letting the scheduler settle after each.</summary>
    private async Task Step(FetchScheduler scheduler, TimeSpan by, int times)
    {
        for (var i = 0; i < times; i++)
        {
            _time.Advance(by);
            await ManualTime.Until(() => scheduler.IsIdle);
        }
    }

    private async Task Record(SourceRow row, CancellationToken cancellationToken)
    {
        lock (_starts)
        {
            _starts.Add((row.BoardKey, _time.GetElapsedTime(0)));
            _overlapped |= !_active.Add(row.BoardKey);
            _mostAtOnce = Math.Max(_mostAtOnce, _active.Count);
        }

        try
        {
            await _behavior(row, cancellationToken);
        }
        finally
        {
            lock (_starts)
            {
                _active.Remove(row.BoardKey);
            }
        }
    }

    private int Runs(string board)
    {
        lock (_starts)
        {
            return _starts.Count(s => s.Board == board);
        }
    }

    private TimeSpan Gap(string board)
    {
        var times = _starts.Where(s => s.Board == board).Select(s => s.At).ToList();
        return times[1] - times[0];
    }
}
