using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

public sealed class PostingStoreTests : IAsyncDisposable
{
    // 12:00 UTC on day 20802.
    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] _hash = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];

    private readonly TempDatabase _database = new();
    private readonly WriterService _writer;
    private readonly DatabaseReader _reader;
    private readonly PostingStore _store;
    private readonly SourceStore _sources;

    public PostingStoreTests()
    {
        Migrator.Migrate(_database.Path, _database.BackupsFolder, _t0);
        _writer = new WriterService(_database.Path);
        _reader = new DatabaseReader(_database.Path);
        _store = new PostingStore(_writer, _reader);
        _sources = new SourceStore(_writer, _reader);
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        _database.Dispose();
    }

    [Theory]
    [InlineData("greenhouse", "example-co", "4012345678", 3737818251444485077)]
    [InlineData("lever", "example-co", "0a1b2c3d-4e5f-6789-abcd-ef0123456789", 168479759543881546)]
    [InlineData("ashby", "example-co", "job-0", -1675298121505334444)]
    [InlineData("x", "y", "東京", 9207968167928412138)]
    public void SeenKeyIsTheFirstEightBytesOfSha256LittleEndian(string definition, string board, string job, long expected) =>
        Assert.Equal(expected, SeenKey.Compute(definition, board, job));

    [Fact]
    public void A0002DatabaseUpgradesAndKeepsItsSources()
    {
        using var old = new TempDatabase();
        new Migrator(MigrationScript.LoadEmbedded().Take(2).ToList()).Apply(old.Path, old.BackupsFolder, _t0);
        using (var c = DbConnections.OpenWriter(old.Path))
        {
            Db.Execute(c, $"INSERT INTO source (definition_id, board_key, created_at) VALUES ({"example-ats"}, {"a"}, {0});");
        }

        Migrator.Migrate(old.Path, old.BackupsFolder, _t0.AddMinutes(1));

        Assert.Equal("jobradar-v2-20261215T120100Z.db", Path.GetFileName(Assert.Single(Directory.GetFiles(old.BackupsFolder))));
        using var upgraded = DbConnections.OpenWriter(old.Path);
        Assert.Equal(MigrationScript.LoadEmbedded().Count, Db.ScalarInt64(upgraded, $"PRAGMA user_version;"));
        Assert.Equal(1, Db.ScalarInt64(upgraded, $"SELECT count(*) FROM source;"));
        Assert.Equal(5, Db.ScalarInt64(upgraded, $"SELECT count(*) FROM sqlite_schema WHERE name IN ('description', 'seen', 'posting', 'posting_seen_key', 'posting_source_closed');"));
    }

    [Fact]
    public async Task AListedPostingIsNewOnceThenSeen()
    {
        var source = await Source("a");

        Assert.Equal(new IngestCounts(1, 0, 0, 0, 0), await Ingest(source, false, 0, Posting("1")));
        foreach (var day in new[] { 1, 30, 60 })
        {
            Assert.Equal(new IngestCounts(0, 0, 1, 0, 0), await Ingest(source, false, day, Posting("1")));
        }

        var row = Assert.Single(_store.ListBySource(source));
        Assert.Equal((_t0, _t0.AddDays(60), (DateTimeOffset?)null, false), (row.FirstSeenAt, row.LastSeenAt, row.ClosedAt, row.Reposted));
        Assert.Equal((20802L, 20862L, false), SeenRow(Key("1")));
    }

    [Theory]
    [InlineData(60, false)]
    [InlineData(61, true)]
    public async Task AGapOverTheGracePeriodIsARepost(int gapDays, bool repost)
    {
        var source = await Source("a");
        await Ingest(source, false, 0, Posting("1"));

        var counts = await Ingest(source, false, gapDays, Posting("1"));

        Assert.Equal(repost ? new IngestCounts(0, 1, 0, 0, 0) : new IngestCounts(0, 0, 1, 0, 0), counts);
    }

    [Fact]
    public async Task ASecondRunTheSameDayWritesNoLastSeenChange()
    {
        var source = await Source("a");
        await Ingest(source, false, 0, Posting("1"));

        var counts = (await _store.IngestAsync(source, [Posting("1")], false, _t0.AddHours(3), cancellationToken: Ct)).Counts;

        Assert.Equal(new IngestCounts(0, 0, 1, 0, 0), counts);
        Assert.Equal(_t0, Assert.Single(_store.ListBySource(source)).LastSeenAt);
        Assert.Equal((20802L, 20802L, false), SeenRow(Key("1")));
    }

    [Fact]
    public async Task ARepostKeepsItsDismissalAndFirstSeenDay()
    {
        var source = await Source("a");
        await Ingest(source, false, 0, Posting("1"));
        await _store.SetDismissedAsync(Key("1"), true, Ct);

        Assert.Equal(new IngestCounts(0, 1, 0, 0, 0), await Ingest(source, false, 61, Posting("1", "New title")));

        var row = Assert.Single(_store.ListBySource(source));
        Assert.Equal(("New title", _t0.AddDays(61), _t0.AddDays(61), true, true), (row.Title, row.FirstSeenAt, row.LastSeenAt, row.Reposted, row.Dismissed));
        Assert.Equal((20802L, 20863L, true), SeenRow(Key("1")));
    }

    [Fact]
    public async Task OnlyACompleteRunClosesAndListingAgainReopens()
    {
        var source = await Source("a");
        Assert.Equal(new IngestCounts(2, 0, 0, 0, 0), await Ingest(source, true, 0, Posting("1"), Posting("2")));

        Assert.Equal(new IngestCounts(0, 0, 1, 0, 0), await Ingest(source, false, 1, Posting("1")));
        Assert.Null(ClosedAt(source, "2"));

        Assert.Equal(new IngestCounts(0, 0, 1, 1, 0), await Ingest(source, true, 2, Posting("1")));
        Assert.Equal(_t0.AddDays(2), ClosedAt(source, "2"));

        Assert.Equal(new IngestCounts(0, 0, 2, 0, 1), await Ingest(source, true, 3, Posting("1"), Posting("2")));
        Assert.Null(ClosedAt(source, "2"));
    }

    [Fact]
    public async Task APrunedPostingStillListedIsNotReinsertedOrNew()
    {
        var source = await Source("a");
        await Ingest(source, false, 0, Posting("1"));
        await _writer.WriteAsync(c => Db.Execute(c, $"DELETE FROM posting WHERE source_job_id = {"1"};"), Ct);

        Assert.Equal(new IngestCounts(0, 0, 1, 0, 0), await Ingest(source, false, 1, Posting("1")));
        Assert.Empty(_store.ListBySource(source));
    }

    [Fact]
    public async Task ADescriptionIsStoredOnceAndMayBeMissing()
    {
        var source = await Source("a");

        await Ingest(source, false, 0, Posting("1", hash: _hash), Posting("2", hash: _hash), Posting("3"));

        Assert.Equal(1, _reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM description;")));
        Assert.Equal([_hash, _hash, null], _store.ListBySource(source).Select(p => p.DescriptionHash));
    }

    [Fact]
    public async Task TheSameJobIdOnAnotherBoardIsIndependent()
    {
        var (a, b) = (await Source("a"), await Source("b"));
        await Ingest(a, false, 0, Posting("1"));

        Assert.Equal(new IngestCounts(1, 0, 0, 0, 0), await Ingest(b, false, 0, Posting("1", board: "b")));
        Assert.Equal(new IngestCounts(0, 0, 0, 1, 0), await Ingest(b, true, 1));
        Assert.Null(ClosedAt(a, "1"));
        Assert.NotNull(ClosedAt(b, "1"));
    }

    [Fact]
    public async Task PinnedAndDismissedRoundTrip()
    {
        var source = await Source("a");
        await Ingest(source, false, 0, Posting("1"));
        var id = Assert.Single(_store.ListBySource(source)).Id;

        await _store.SetPinnedAsync(id, true, Ct);
        await _store.SetDismissedAsync(Key("1"), true, Ct);
        Assert.Equal((true, true), Assert.Single(_store.ListBySource(source)) is var r ? (r.Pinned, r.Dismissed) : default);

        await _store.SetPinnedAsync(id, false, Ct);
        await _store.SetDismissedAsync(Key("1"), false, Ct);
        Assert.Equal((false, false), Assert.Single(_store.ListBySource(source)) is var s ? (s.Pinned, s.Dismissed) : default);
    }

    [Fact]
    public async Task AFailureMidBatchLeavesNothingWritten()
    {
        var source = await Source("a");

        await Assert.ThrowsAsync<SqliteException>(() => Ingest(source, true, 0, Posting("1", hash: _hash), Posting("2", hash: _hash[..15]), Posting("3")));

        Assert.Empty(_store.ListBySource(source));
        Assert.Equal(0, _reader.Read(c => Db.ScalarInt64(c, $"SELECT (SELECT count(*) FROM seen) + (SELECT count(*) FROM description);")));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static long Key(string job, string board = "a") => SeenKey.Compute("example-ats", board, job);

    private static IncomingPosting Posting(string job, string title = "Widget Engineer", byte[]? hash = null, string board = "a") =>
        new(Key(job, board), job, title, "https://jobs.example.com/" + job, hash, hash is null ? null : [0x01, 0x02]);

    private Task<long> Source(string board) => _sources.AddSourceAsync("example-ats", board, null, Ct);

    private async Task<IngestCounts> Ingest(long source, bool complete, int day, params IncomingPosting[] postings) =>
        (await _store.IngestAsync(source, postings, complete, _t0.AddDays(day), cancellationToken: Ct)).Counts;

    private DateTimeOffset? ClosedAt(long source, string job) => _store.ListBySource(source).Single(p => p.SourceJobId == job).ClosedAt;

    private (long First, long Last, bool Dismissed) SeenRow(long key) =>
        _reader.Read(c => Db.Query(c, $"SELECT first_seen_day, last_seen_day, dismissed FROM seen WHERE key = {key};", r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2) == 1)).Single());
}
