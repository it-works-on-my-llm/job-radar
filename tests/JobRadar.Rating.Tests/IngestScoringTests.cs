using JobRadar.Data;
using JobRadar.Extraction;
using JobRadar.Rating;
using JobRadar.Sources;
using JobRadar.Sources.Transforms;
using Microsoft.Data.Sqlite;

namespace JobRadar.Rating.Tests;

// End to end: a real temp database, PostingIngest with the extractor and the scorer, and a fixed clock.
public sealed class IngestScoringTests : IAsyncDisposable
{
    // "engineer" in the title is worth 60 × 1/(1 + 1) = 30; age is worth 40, halving every 24 hours.
    private const string Rules = """
        { "schemaVersion": 1, "name": "Test", "threshold": 50, "concepts": [{ "id": "eng", "terms": ["engineer"] }], "knockouts": [],
          "factors": [
            { "type": "textConcepts", "id": "skills", "maxPoints": 60, "concepts": ["eng"], "fieldWeights": { "title": 1 },
              "value": { "fn": "saturation", "k": 1 }, "missing": { "policy": "neutral" } },
            { "type": "age", "id": "fresh", "maxPoints": 40, "value": { "fn": "decay", "shape": "exp", "origin": 0, "offset": 0, "scale": 24, "decay": 0.5 },
              "missing": { "policy": "neutral" } }] }
        """;

    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-scoring-ingest-").FullName;
    private readonly Clock _clock = new() { Now = _t0 };
    private readonly WriterService _writer;
    private readonly SourceStore _sources;
    private readonly PostingStore _postings;
    private readonly ScoreStore _scores;

    public IngestScoringTests()
    {
        var database = Path.Combine(_folder, "test.db");
        Migrator.Migrate(database, Path.Combine(_folder, "backups"), _t0);
        _writer = new WriterService(database);
        var reader = new DatabaseReader(database);
        _sources = new SourceStore(_writer, reader, _clock);
        _postings = new PostingStore(_writer, reader);
        _scores = new ScoreStore(_writer, reader);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task WithNoActiveRuleSetNothingIsScored()
    {
        await _scores.AddRuleSetVersionAsync("Test", Rules, _t0, Ct);
        var source = await Source();

        await Run(source, 0, "Backend Engineer");

        Assert.Null(_scores.GetScore(Assert.Single(_postings.ListBySource(source.Id)).Id, 1));
    }

    [Fact]
    public async Task NewPostingsAreScoredAsOfTheFetchTime()
    {
        var version = await Activated();
        var source = await Source();

        await Run(source, 0, "Backend Engineer", "Data Analyst");

        // First seen now with no posted date, so 0 hours old: 30 + 40 and 0 + 40.
        var (engineer, analyst) = Scores(source, version);
        Assert.Equal((70.0, true, 30.0, _t0), (engineer.Score, engineer.Curated, engineer.StaticPoints, engineer.ScoredAt));
        Assert.Equal((40.0, false, 0.0, _t0), (analyst.Score, analyst.Curated, analyst.StaticPoints, analyst.ScoredAt));
        Assert.Equal(10, ScoreExplanation.Decode(analyst.Explanation).Gap);
    }

    [Fact]
    public async Task OnlyChangedPostingsAreRescored()
    {
        var version = await Activated();
        var source = await Source();
        await Run(source, 0, "Backend Engineer", "Data Analyst");

        // Three days on the first title changes; the second posting is listed again unchanged.
        await Run(source, 3, "Platform Engineer", "Data Analyst");

        // 72 hours since its first sighting: 30 + 40 × 0.5³ = 35. The analyst keeps its day-0 score.
        var (engineer, analyst) = Scores(source, version);
        Assert.Equal((35.0, false, _t0.AddDays(3)), (engineer.Score, engineer.Curated, engineer.ScoredAt));
        Assert.Equal(72, ScoreExplanation.Decode(engineer.Explanation).Factors[1].Evidence.Hours);
        Assert.Equal((40.0, _t0), (analyst.Score, analyst.ScoredAt));
    }

    [Fact]
    public async Task OnlyNewAndRepostedCuratedPostingsThatAreNotDismissedAreNamed()
    {
        // Only "engineer" counts, worth 100 × 1/(1 + 1) = 50, so age changes nothing.
        const string TitleOnly = """
            { "schemaVersion": 1, "name": "Test", "threshold": 50, "concepts": [{ "id": "eng", "terms": ["engineer"] }], "knockouts": [],
              "factors": [{ "type": "textConcepts", "id": "skills", "maxPoints": 100, "concepts": ["eng"], "fieldWeights": { "title": 1 },
                            "value": { "fn": "saturation", "k": 1 }, "missing": { "policy": "neutral" } }] }
            """;
        await _scores.AddActiveRuleSetVersionAsync("Test", TitleOnly, _t0, Ct);
        var source = await Source();

        var first = await Run(source, 0, "Backend Engineer", "Data Analyst", "Site Engineer");
        var rows = _postings.ListBySource(source.Id);
        Assert.Equal([rows[0].Id, rows[2].Id], first);

        // Listed again: a changed title is rescored, and the second is Curated now, but neither is new.
        Assert.Empty(await Run(source, 1, "Platform Engineer", "Data Engineer", "Site Engineer"));

        // Gone for longer than the grace period, so all three are reposts; the dismissed one stays out.
        await _postings.SetDismissedAsync(rows[2].SeenKey, true, Ct);
        Assert.Equal([rows[0].Id, rows[1].Id], await Run(source, 70, "Platform Engineer", "Data Engineer", "Site Engineer"));
    }

    [Fact]
    public void APostingThatFailsIsLeftOutAndReportedWithoutItsText()
    {
        var reports = new List<string>();
        var scorer = new IngestScorer(reports.Add);

        // Title is never null from the database; null here makes the scorer throw for this posting only.
        ScoringCandidate[] postings = [new(1, null!, null, "Example Co", null, null, null, null, null, null), new(2, "Engineer", null, null, null, null, null, null, null, null)];
        var scores = scorer.Score(new RuleSetVersion(1, "Test", Rules), postings, _t0);

        Assert.Equal([2L], scores.Select(s => s.PostingId));
        Assert.Equal(["Posting 1 wasn't scored (ArgumentNullException)."], reports);
    }

    [Theory]
    [InlineData("""["Denver, CO"]""", true)]
    [InlineData("""["Denver, CO", "Columbus, OH"]""", false)]
    [InlineData("""["Denver, CO", 7]""", false)]
    [InlineData("[\"Denver, CO\"", false)]
    [InlineData("7", false)]
    [InlineData(null, false)]
    public void TheProfileIsComparedWithTheStoredLocations(string? locations, bool excluded)
    {
        const string Places = """{ "schemaVersion": 1, "name": "Test", "threshold": 50, "concepts": [], "knockouts": [{ "type": "places", "id": "p", "reason": "r" }], "factors": [""";
        const string Fresh = """{ "type": "age", "id": "fresh", "maxPoints": 100, "value": { "fn": "decay", "shape": "exp", "origin": 0, "offset": 0, "scale": 24, "decay": 0.5 }, "missing": { "policy": "neutral" } }] }""";
        var scorer = new IngestScorer { Profile = CompiledProfile.Compile(new(1, Places: ["Ohio"])) };
        var scores = scorer.Score(new RuleSetVersion(1, "Test", Places + Fresh), [new(1, "Baker", null, null, 3, null, null, null, null, null, locations)], _t0);
        Assert.Equal(excluded, Assert.Single(scores).Excluded);
    }

    [Fact]
    public void ARuleSetThatDoesNotLoadScoresNothing()
    {
        var reports = new List<string>();
        Assert.Empty(new IngestScorer(reports.Add).Score(new RuleSetVersion(3, "Broken", "{}"), [new(2, "Engineer", null, null, null, null, null, null, null, null)], _t0));
        Assert.Equal(["Rule set version 3 didn't load (InvalidDataException); 1 postings weren't scored."], reports);
    }

    private async Task<long> Activated()
    {
        var version = await _scores.AddRuleSetVersionAsync("Test", Rules, _t0, Ct);
        await _scores.ActivateRuleSetVersionAsync(version, Ct);
        return version;
    }

    private async Task<SourceRow> Source() =>
        _sources.GetSource(await _sources.AddSourceAsync("lever", "acme", "Acme Inc", Ct)) ?? throw new InvalidOperationException("The source wasn't added.");

    private Task<IReadOnlyList<long>> Run(SourceRow source, int day, params string[] titles)
    {
        _clock.Now = _t0.AddDays(day);
        var run = new ListRun(
            [.. titles.Select((title, i) => new MappedPosting($"job-{i}", title, $"https://jobs.example.com/job-{i}", new Dictionary<FieldTarget, MappedField>()))],
            0, 1, true, StopReason.SinglePage, null, false, null, null);
        return new PostingIngest(_postings, _clock, PostingExtractor.Extract, new IngestScorer().Score).OnRunAsync(source, run, Ct);
    }

    private (PostingScore First, PostingScore Second) Scores(SourceRow source, long version)
    {
        var rows = _postings.ListBySource(source.Id);
        Assert.Equal(2, rows.Count);
        return (_scores.GetScore(rows[0].Id, version) ?? throw new InvalidOperationException("No first score."),
                _scores.GetScore(rows[1].Id, version) ?? throw new InvalidOperationException("No second score."));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
