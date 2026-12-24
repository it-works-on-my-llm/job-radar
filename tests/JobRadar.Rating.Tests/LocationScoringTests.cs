using System.Text.Json;
using JobRadar.Data;
using JobRadar.Extraction;
using JobRadar.Sources;
using Microsoft.Data.Sqlite;

namespace JobRadar.Rating.Tests;

// From a board's JSON to the score: the built-in definitions, a real temp database, the extractor and the starter rules.
public sealed class LocationScoringTests : IAsyncDisposable
{
    private const string Greenhouse = """
        { "jobs": [{ "id": 1, "title": "Baker (Hybrid)", "absolute_url": "https://jobs.example.com/1", "location": { "name": "New York, NY; Columbus, OH" } }] }
        """;

    private const string Lever = """
        [{ "id": "1", "text": "Baker", "hostedUrl": "https://jobs.example.com/1", "workplaceType": "hybrid",
           "categories": { "location": "New York, NY", "allLocations": ["New York, NY", "Columbus, OH"] } }]
        """;

    private const string Ashby = """
        { "jobs": [{ "id": "1", "title": "Baker", "jobUrl": "https://jobs.example.com/1", "workplaceType": "Hybrid",
                     "location": "New York, NY", "secondaryLocations": [{ "location": "Columbus, OH" }] }] }
        """;

    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-locations-").FullName;
    private readonly WriterService _writer;
    private readonly SourceStore _sources;
    private readonly PostingStore _postings;
    private readonly ScoreStore _scores;

    public LocationScoringTests()
    {
        var database = Path.Combine(_folder, "test.db");
        Migrator.Migrate(database, Path.Combine(_folder, "backups"), _t0);
        _writer = new WriterService(database);
        var reader = new DatabaseReader(database);
        (_sources, _postings, _scores) = (new(_writer, reader), new(_writer, reader), new(_writer, reader));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("greenhouse", Greenhouse, "Columbus, OH", false)]
    [InlineData("greenhouse", Greenhouse, "Denver, CO", true)]
    [InlineData("lever", Lever, "Columbus, OH", false)]
    [InlineData("lever", Lever, "Denver, CO", true)]
    [InlineData("lever-eu", Lever, "Columbus, OH", false)]
    [InlineData("lever-eu", Lever, "Denver, CO", true)]
    [InlineData("ashby", Ashby, "Columbus, OH", false)]
    [InlineData("ashby", Ashby, "Denver, CO", true)]
    public async Task AHybridPostingFitsWhenAnyOfItsLocationsDoes(string board, string json, string wanted, bool excluded) =>
        Assert.Equal(excluded, await Excluded(board, json, wanted));

    [Fact]
    public async Task AStoredPostingGetsItsOtherLocationsWithTheNextFullList()
    {
        // Stored as before, with the first location only.
        Assert.True(await Excluded("lever", Lever, "Columbus, OH", fields => fields with { Locations = """["New York, NY"]""" }));
        Assert.False(await Excluded("lever", Lever, "Columbus, OH"));

        var stored = Assert.Single(_postings.ListBySource(Assert.Single(_sources.ListActive()).Id));
        Assert.Equal("""["New York, NY","Columbus, OH"]""", _postings.FieldsOf(stored.Id)?.Fields.Locations);
    }

    /// <summary>Ingests the board's JSON as a full list for someone who wants <paramref name="place"/>, and says whether the posting is excluded.</summary>
    private async Task<bool> Excluded(string board, string json, string place, Func<PostingFields, PostingFields>? stored = null)
    {
        await DefaultRuleSet.EnsureInstalledAsync(_scores, _t0, Ct);
        var source = _sources.FindSource(board, "example-co") ?? _sources.GetSource(await _sources.AddSourceAsync(board, "example-co", null, Ct));
        Assert.NotNull(source);
        using var document = JsonDocument.Parse(json);
        var mapped = RecordMapper.Map(BuiltInDefinitions.Load()[board], document.RootElement, new(new Uri("https://jobs.example.com/")));
        var scorer = new IngestScorer { Profile = CompiledProfile.Compile(new(1, Places: [place])) };
        var ingest = new PostingIngest(_postings, null, (s, p, first, now) => (stored ?? (f => f))(PostingExtractor.Extract(s, p, first, now)), scorer.Score);
        await ingest.OnRunAsync(source, new(mapped.Records, 0, 1, true, StopReason.SinglePage, null, false, null, null), Ct);

        var rules = _scores.GetActiveRuleSet() ?? throw new InvalidOperationException("No rules.");
        return _scores.GetScore(Assert.Single(_postings.ListBySource(source.Id)).Id, rules.Version)?.Excluded ?? throw new InvalidOperationException("No score.");
    }
}
