using JobRadar.Data;
using JobRadar.Rating;
using Microsoft.Data.Sqlite;

namespace JobRadar.Rating.Tests;

// PostingStore.ScoreUnscoredAsync against a real temp database, with the starter rules and IngestScorer.
public sealed class ScoreUnscoredTests : IAsyncDisposable
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _asOf = _t0.AddDays(1);

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-score-unscored-").FullName;
    private readonly WriterService _writer;
    private readonly DatabaseReader _reader;
    private readonly PostingStore _postings;
    private readonly ScoreStore _scores;
    private readonly SourceStore _sources;
    private readonly IngestScorer _scorer = new();

    public ScoreUnscoredTests()
    {
        var database = Path.Combine(_folder, "test.db");
        Migrator.Migrate(database, Path.Combine(_folder, "backups"), _t0);
        _writer = new WriterService(database);
        _reader = new DatabaseReader(database);
        _postings = new PostingStore(_writer, _reader);
        _scores = new ScoreStore(_writer, _reader);
        _sources = new SourceStore(_writer, _reader);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task ANewVersionGetsAScoreForEveryStoredPosting()
    {
        var starter = await DefaultRuleSet.EnsureInstalledAsync(_scores, _t0, Ct) ?? throw new InvalidOperationException("Not installed.");
        var source = await Source();
        await Ingest(source, true, scored: true, "Engineer", "Analyst", "Designer");

        // A complete run without the designer closes it; closed postings are still scored.
        await Ingest(source, true, scored: true, "Engineer", "Analyst");
        var mine = await _scores.AddRuleSetVersionAsync("Mine", RuleSetTests.Valid, _t0, Ct);
        await _scores.ActivateRuleSetVersionAsync(mine, Ct);

        Assert.Equal(3, await _postings.ScoreUnscoredAsync(_scorer.Score, _asOf, cancellationToken: Ct));

        var rows = _postings.ListBySource(source);
        Assert.NotNull(rows.Single(r => r.Title == "Designer").ClosedAt);
        Assert.All(rows, r => Assert.Equal(_asOf, _scores.GetScore(r.Id, mine)?.ScoredAt));
        Assert.All(rows, r => Assert.Equal(_t0, _scores.GetScore(r.Id, starter)?.ScoredAt));
    }

    [Fact]
    public async Task PostingsAlreadyScoredAreLeftAsTheyAre()
    {
        var version = await DefaultRuleSet.EnsureInstalledAsync(_scores, _t0, Ct) ?? throw new InvalidOperationException("Not installed.");
        var source = await Source();
        await Ingest(source, false, scored: true, "Engineer", "Analyst");
        await Ingest(source, false, scored: false, "Designer");
        var before = _postings.ListBySource(source).Where(r => r.Title != "Designer").Select(r => _scores.GetScore(r.Id, version)).ToList();

        Assert.Equal(1, await _postings.ScoreUnscoredAsync(_scorer.Score, _asOf, cancellationToken: Ct));

        var rows = _postings.ListBySource(source);
        Assert.Equivalent(before, rows.Where(r => r.Title != "Designer").Select(r => _scores.GetScore(r.Id, version)).ToList(), strict: true);
        Assert.Equal(_asOf, _scores.GetScore(rows.Single(r => r.Title == "Designer").Id, version)?.ScoredAt);
    }

    [Fact]
    public async Task FivePostingsInBatchesOfTwoTakeThreeBatches()
    {
        await DefaultRuleSet.EnsureInstalledAsync(_scores, _t0, Ct);
        var source = await Source();
        await Ingest(source, false, scored: false, "A", "B", "C", "D", "E");
        var batches = new List<int>();

        var written = await _postings.ScoreUnscoredAsync(
            (rules, postings, asOf) =>
            {
                batches.Add(postings.Count);
                return _scorer.Score(rules, postings, asOf);
            },
            _asOf, batchSize: 2, Ct);

        Assert.Equal(5, written);
        Assert.Equal([2, 2, 1], batches);
    }

    [Fact]
    public async Task ScoreAllReplacesEveryScoreAcrossSeveralBatches()
    {
        var version = await DefaultRuleSet.EnsureInstalledAsync(_scores, _t0, Ct) ?? throw new InvalidOperationException("Not installed.");
        var source = await Source();
        await Ingest(source, false, scored: true, "A", "B", "C");
        await Ingest(source, false, scored: false, "D", "E");
        var batches = new List<int>();

        var written = await _postings.ScoreAllAsync(
            (rules, postings, asOf) =>
            {
                batches.Add(postings.Count);
                return _scorer.Score(rules, postings, asOf);
            },
            _asOf, batchSize: 2, Ct);

        Assert.Equal(5, written);
        Assert.Equal([2, 2, 1], batches);
        Assert.All(_postings.ListBySource(source), r => Assert.Equal(_asOf, _scores.GetScore(r.Id, version)?.ScoredAt));
    }

    [Fact]
    public async Task APostingTheScorerSkipsDoesNotStopTheRun()
    {
        var version = await DefaultRuleSet.EnsureInstalledAsync(_scores, _t0, Ct) ?? throw new InvalidOperationException("Not installed.");
        var source = await Source();
        await Ingest(source, false, scored: false, "A", "Skipped", "C");

        // One posting per batch, so the skipped one fills a whole batch and the run must move past it.
        var written = await _postings.ScoreUnscoredAsync(
            (rules, postings, asOf) => _scorer.Score(rules, [.. postings.Where(p => p.Title != "Skipped")], asOf), _asOf, batchSize: 1, Ct);

        Assert.Equal(2, written);
        Assert.Equal(["A", "C"], _postings.ListBySource(source).Where(r => _scores.GetScore(r.Id, version) is not null).Select(r => r.Title));
    }

    [Fact]
    public async Task WithNoActiveVersionNothingIsWritten()
    {
        await _scores.AddRuleSetVersionAsync("Inactive", RuleSetTests.Valid, _t0, Ct);
        await Ingest(await Source(), false, scored: false, "A", "B");
        var called = false;

        var written = await _postings.ScoreUnscoredAsync((rules, postings, asOf) => { called = true; return []; }, _asOf, cancellationToken: Ct);

        Assert.Equal((0, false, 0L), (written, called, _reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM posting_score;") ?? 0)));
    }

    [Fact]
    public async Task CancellingKeepsTheBatchesAlreadySaved()
    {
        var version = await DefaultRuleSet.EnsureInstalledAsync(_scores, _t0, Ct) ?? throw new InvalidOperationException("Not installed.");
        var source = await Source();
        await Ingest(source, false, scored: false, "A", "B", "C", "D");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // Cancelled while the first batch is scored: that batch still commits, and the run stops before the next.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _postings.ScoreUnscoredAsync(
            (rules, postings, asOf) =>
            {
                cancel.Cancel();
                return _scorer.Score(rules, postings, asOf);
            },
            _asOf, batchSize: 2, cancel.Token));

        Assert.Equal(["A", "B"], _postings.ListBySource(source).Where(r => _scores.GetScore(r.Id, version) is not null).Select(r => r.Title));
    }

    private Task<long> Source() => _sources.AddSourceAsync("example-ats", "a", null, Ct);

    // Lists the titles as postings (job id = title) at _t0, scoring them at ingest when asked.
    private async Task<IngestCounts> Ingest(long source, bool complete, bool scored, params string[] titles) =>
        (await _postings.IngestAsync(
            source,
            [.. titles.Select(t => new IncomingPosting(SeenKey.Compute("example-ats", "a", t), t, t, "https://jobs.example.com/" + t, null, null))],
            complete,
            _t0,
            score: scored ? _scorer.Score : null,
            cancellationToken: Ct)).Counts;
}
