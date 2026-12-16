using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

public sealed class WriterServiceTests : IAsyncDisposable
{
    private readonly TempDatabase _database = new();
    private readonly WriterService _writer;

    public WriterServiceTests()
    {
        Migrator.Migrate(_database.Path, _database.BackupsFolder, DateTimeOffset.UnixEpoch);
        _writer = new WriterService(_database.Path);
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        _database.Dispose();
    }

    [Fact]
    public async Task ConcurrentWritesAllCommitOneAtATime()
    {
        var running = 0;
        var maxRunning = 0;

        await Task.WhenAll(Enumerable.Range(0, 200).Select(i => Task.Run(() => _writer.WriteAsync(c =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref maxRunning, now);
            Db.Execute(c, $"INSERT INTO setting VALUES ({"k" + i}, {"v"}, {0});");
            Thread.SpinWait(10_000);
            Interlocked.Decrement(ref running);
        }, TestContext.Current.CancellationToken))));

        Assert.Equal(200, Count());
        Assert.Equal(1, maxRunning);
    }

    [Fact]
    public async Task FailingJobRollsBackAndTheNextJobCommits()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _writer.WriteAsync(c =>
        {
            Db.Execute(c, $"INSERT INTO setting VALUES ({"partial"}, {"v"}, {0});");
            throw new InvalidOperationException("boom");
        }, TestContext.Current.CancellationToken));
        await _writer.WriteAsync(c => Db.Execute(c, $"INSERT INTO setting VALUES ({"next"}, {"v"}, {0});"), TestContext.Current.CancellationToken);

        Assert.Equal("boom", error.Message);
        Assert.Equal(1, Count());
    }

    [Fact]
    public async Task JobCancelledBeforeItStartsNeverRuns()
    {
        using var gate = new ManualResetEventSlim();
        using var cts = new CancellationTokenSource();
        var blocker = _writer.WriteAsync(_ => gate.Wait(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        var ran = false;
        var cancelled = _writer.WriteAsync(_ => ran = true, cts.Token);

        await cts.CancelAsync();
        gate.Set();
        await blocker;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.True(cancelled.IsCanceled);
        Assert.False(ran);
    }

    [Fact]
    public async Task DisposeDrainsQueuedJobsRejectsNewOnesAndCheckpoints()
    {
        using var gate = new ManualResetEventSlim();
        var queued = new List<Task> { _writer.WriteAsync(_ => gate.Wait(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken) };
        for (var i = 0; i < 10; i++)
        {
            var key = "k" + i;
            queued.Add(_writer.WriteAsync(c => Db.Execute(c, $"INSERT INTO setting VALUES ({key}, {"v"}, {0});"), TestContext.Current.CancellationToken));
        }

        var disposing = _writer.DisposeAsync().AsTask();
        var rejected = _writer.WriteAsync(_ => { }, TestContext.Current.CancellationToken);
        gate.Set();
        await disposing;
        await Task.WhenAll(queued);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => rejected);
        Assert.Equal(10, Count());
        var wal = new FileInfo(_database.Path + "-wal");
        Assert.True(!wal.Exists || wal.Length == 0);
    }

    [Fact]
    public async Task ReadersSeeConsistentSnapshotsWhileTheWriterIsBusy()
    {
        await _writer.WriteAsync(c =>
        {
            Db.Execute(c, $"CREATE TABLE a (x INTEGER) STRICT;");
            Db.Execute(c, $"CREATE TABLE b (x INTEGER) STRICT;");
        }, TestContext.Current.CancellationToken);
        var reader = new DatabaseReader(_database.Path);
        using var done = new CancellationTokenSource();

        var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            var reads = 0;
            while (!done.IsCancellationRequested || reads == 0)
            {
                var (a, b) = reader.Read(c => (Db.ScalarInt64(c, $"SELECT count(*) FROM a;"), Db.ScalarInt64(c, $"SELECT count(*) FROM b;")));
                Assert.Equal(a, b);
                reads++;
            }

            return reads;
        })).ToArray();

        var writes = Enumerable.Range(0, 500).Select(i => _writer.WriteAsync(c =>
        {
            Db.Execute(c, $"INSERT INTO a VALUES ({i});");
            Db.Execute(c, $"INSERT INTO b VALUES ({i});");
        }, TestContext.Current.CancellationToken));
        await Task.WhenAll(writes);
        await done.CancelAsync();

        Assert.All(await Task.WhenAll(readers), reads => Assert.True(reads > 0));
        Assert.Equal(500, reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM b;")));
    }

    [Fact]
    public async Task MaintenanceRunsOnALiveDatabase()
    {
        await _writer.WriteAsync(c => Db.Execute(c, $"INSERT INTO setting VALUES ({"k"}, {"v"}, {0});"), TestContext.Current.CancellationToken);

        await _writer.RunMaintenance();

        Assert.Equal(1, Count());
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);
        while (value > current)
        {
            var seen = Interlocked.CompareExchange(ref target, value, current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }

    private long? Count() =>
        new DatabaseReader(_database.Path).Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM setting;"));
}
