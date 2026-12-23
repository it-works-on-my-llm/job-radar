using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

public sealed class PrunerTests : IAsyncDisposable
{
    // 12:00 UTC on day 20802.
    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-pruner-tests-").FullName;
    private readonly Database _database;
    private readonly PostingStore _postings;
    private readonly SourceStore _sources;
    private readonly Pruner _pruner;

    public PrunerTests()
    {
        _database = Database.Open(_folder);
        _postings = new PostingStore(_database.Writer, _database.Reader);
        _sources = new SourceStore(_database.Writer, _database.Reader);
        _pruner = new Pruner(_database.Writer);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task APrunedPostingKeepsItsSeenRowAndIsNotNewAgain()
    {
        var source = await Source();
        await Ingest(source, 0, "old");
        await Ingest(source, 2, "recent");

        // Day 8 with a 7-day window: the cutoff is day 1 at 12:00, so day 0 goes and day 2 stays.
        Assert.Equal((1, 0, 0, 0), Removed(await _pruner.PruneAsync(_t0.AddDays(8), 7, Ct)));
        Assert.Equal(["recent"], _postings.ListBySource(source).Select(p => p.SourceJobId));
        Assert.Equal(2, SeenCount());

        Assert.Equal(new IngestCounts(0, 0, 1, 0, 0), await Ingest(source, 9, "old"));
        Assert.Equal(["recent"], _postings.ListBySource(source).Select(p => p.SourceJobId));
    }

    [Fact]
    public async Task APinnedPostingAndItsSeenRowSurviveEveryPrune()
    {
        var source = await Source();
        await Ingest(source, 0, "pinned", "other");
        var pinned = _postings.ListBySource(source).Single(p => p.SourceJobId == "pinned");
        await _postings.SetPinnedAsync(pinned.Id, true, Ct);
        await _postings.SetDismissedAsync(pinned.SeenKey, true, Ct);

        Assert.Equal((1, 0, 0, 0), Removed(await _pruner.PruneAsync(_t0.AddDays(8), cancellationToken: Ct)));
        // Day 367: both seen rows are 367 days stale; only the unreferenced one goes.
        Assert.Equal((0, 1, 0, 0), Removed(await _pruner.PruneAsync(_t0.AddDays(367), cancellationToken: Ct)));

        var row = Assert.Single(_postings.ListBySource(source));
        Assert.Equal(("pinned", true, true), (row.SourceJobId, row.Pinned, row.Dismissed));
        Assert.Equal(1, SeenCount());
    }

    [Fact]
    public async Task SeenRowsGoOnlyAfter365DaysUnlisted()
    {
        // Today is day 20802, so the cutoff is day 20437: 366 days stale goes, 365 stays.
        await _database.Writer.WriteAsync(c => Db.Execute(c, $"INSERT INTO seen (key, first_seen_day, last_seen_day) VALUES (1, 20436, 20436), (2, 20437, 20437);"), Ct);

        Assert.Equal((0, 1, 0, 0), Removed(await _pruner.PruneAsync(_t0, cancellationToken: Ct)));
        Assert.Equal(2, _database.Reader.Read(c => Db.ScalarInt64(c, $"SELECT key FROM seen;")));
    }

    [Fact]
    public async Task OnlyOrphanDescriptionsAreDeleted()
    {
        var source = await Source();
        byte[] used = [.. Enumerable.Repeat((byte)1, 16)], orphan = [.. Enumerable.Repeat((byte)2, 16)];
        await _database.Writer.WriteAsync(c => Db.Execute(c, $"INSERT INTO description (hash, data) VALUES ({orphan}, {new byte[] { 9 }});"), Ct);
        await _postings.IngestAsync(source, [new(Key("a"), "a", "T", "https://example.com/a", used, [7])], false, _t0, cancellationToken: Ct);

        Assert.Equal((0, 0, 1, 0), Removed(await _pruner.PruneAsync(_t0, cancellationToken: Ct)));
        Assert.Equal(used, _database.Reader.Read(c => Db.Query(c, $"SELECT hash FROM description;", r => (byte[])r.GetValue(0))).Single());
    }

    [Fact]
    public async Task OldFetchRunsGoExceptEachSourcesNewestCompleteRun()
    {
        var (a, b) = (await Source("a"), await Source("b"));
        await Run(a, -50, true);
        await Run(a, -40, true);
        await Run(a, -35, false);
        await Run(a, -1, false);
        await Run(b, -31, false);

        Assert.Equal((0, 0, 0, 3), Removed(await _pruner.PruneAsync(_t0, cancellationToken: Ct)));
        var left = _database.Reader.Read(c => Db.Query(c, $"SELECT source_id, finished_at FROM fetch_run ORDER BY id;", r => (r.GetInt64(0), r.GetInt64(1))));
        Assert.Equal([(a, At(-40)), (a, At(-1))], left);
    }

    [Fact]
    public async Task EveryBatchRunsUntilOneIsShort()
    {
        var source = await Source();
        await Ingest(source, 0, [.. Enumerable.Range(0, 10).Select(i => $"job-{i}")]);

        var counts = await new Pruner(_database.Writer, batchSize: 3).PruneAsync(_t0.AddDays(8), cancellationToken: Ct);

        Assert.Equal((10, 0, 0, 0), Removed(counts));
        Assert.Empty(_postings.ListBySource(source));
    }

    [Fact]
    public async Task TheVacuumGivesFreedPagesBack()
    {
        var source = await Source();
        // 300 incompressible 16 KiB descriptions: about 1,200 pages of 4 KiB, more than one vacuum step.
        var random = new Random(13);
        var incoming = Enumerable.Range(0, 300).Select(i =>
        {
            var (hash, data) = (new byte[16], new byte[16 * 1024]);
            random.NextBytes(hash);
            random.NextBytes(data);
            return new IncomingPosting(Key($"job-{i}"), $"job-{i}", "T", "https://example.com/" + i, hash, data);
        }).ToList();
        await _postings.IngestAsync(source, incoming, false, _t0, cancellationToken: Ct);

        var counts = await _pruner.PruneAsync(_t0.AddDays(8), cancellationToken: Ct);

        Assert.Equal((300, 0, 300, 0), Removed(counts));
        Assert.True(counts.PagesFreed > 1000, $"{counts.PagesFreed} pages freed");
        Assert.Equal(0, _database.Reader.Read(c => Db.ScalarInt64(c, $"PRAGMA freelist_count;")));
    }

    [Fact]
    public async Task PruningAnEmptyDatabaseDoesNothing() =>
        Assert.Equal(new PruneCounts(0, 0, 0, 0, 0), await _pruner.PruneAsync(_t0, cancellationToken: Ct));

    private static long Key(string job) => SeenKey.Compute("example-ats", "acme", job);

    private static long At(int days) => _t0.AddDays(days).ToUnixTimeSeconds();

    private static (int, int, int, int) Removed(PruneCounts c) => (c.Postings, c.Seen, c.Descriptions, c.FetchRuns);

    private Task<long> Source(string board = "acme") => _sources.AddSourceAsync("example-ats", board, null, Ct);

    private async Task<IngestCounts> Ingest(long source, int day, params string[] jobs) =>
        (await _postings.IngestAsync(source, [.. jobs.Select(j => new IncomingPosting(Key(j), j, "T", "https://example.com/" + j, null, null))], false, _t0.AddDays(day), cancellationToken: Ct)).Counts;

    private Task<int> Run(long source, int days, bool complete) =>
        _database.Writer.WriteAsync(c => Db.Execute(c, $"""
            INSERT INTO fetch_run (source_id, started_at, finished_at, pages, postings, skipped, complete, stop_reason)
            VALUES ({source}, {At(days)}, {At(days)}, 1, 0, 0, {complete}, 0);
            """), Ct);

    private long SeenCount() => _database.Reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM seen;")) ?? -1;
}
