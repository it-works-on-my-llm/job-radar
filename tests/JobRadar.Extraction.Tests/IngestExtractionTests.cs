using JobRadar.Data;
using JobRadar.Sources;
using JobRadar.Sources.Transforms;
using Microsoft.Data.Sqlite;

namespace JobRadar.Extraction.Tests;

// End to end: a real temp database, PostingIngest with the extractor, and a fixed clock.
public sealed class IngestExtractionTests : IAsyncDisposable
{
    // 12:00 UTC on day 20802, Unix second 1797336000.
    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-extraction-ingest-").FullName;
    private readonly Clock _clock = new() { Now = _t0 };
    private readonly WriterService _writer;
    private readonly SourceStore _sources;
    private readonly PostingStore _postings;

    public IngestExtractionTests()
    {
        var database = Path.Combine(_folder, "test.db");
        Migrator.Migrate(database, Path.Combine(_folder, "backups"), _t0);
        _writer = new WriterService(database);
        var reader = new DatabaseReader(database);
        _sources = new SourceStore(_writer, reader, _clock);
        _postings = new PostingStore(_writer, reader);
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task ANewPostingStoresItsExtractedFields()
    {
        var source = await Lever();
        await Run(source, 0, 150000m);

        var stored = Stored(source);
        Assert.Equal(("Sr. Software Engineer", "senior", 12000000L, 15000000L, "USD", 1797336000L), (
            stored.Fields.TitleClean, stored.Fields.Seniority, stored.Fields.SalaryMinMinor, stored.Fields.SalaryMaxMinor,
            stored.Fields.SalaryCurrency, stored.Fields.EffectiveAt));
        Assert.Equal(16, stored.FieldsHash!.Length);
    }

    [Fact]
    public async Task TheSameRunRewritesNothingAndAChangedSalaryRewrites()
    {
        var source = await Lever();
        await Run(source, 0, 150000m);
        var first = Stored(source);

        await Run(source, 1, 150000m);
        Assert.Equal(first.FieldsHash, Stored(source).FieldsHash);
        Assert.Equal(first.Fields with { Evidence = null }, Stored(source).Fields with { Evidence = null });

        await Run(source, 2, 160000m);
        var raised = Stored(source);
        Assert.Equal((16000000L, 1797336000L), (raised.Fields.SalaryMaxMinor, raised.Fields.EffectiveAt));
        Assert.NotEqual(first.FieldsHash, raised.FieldsHash);
    }

    [Fact]
    public async Task ARepostKeepsTheFirstSightingInItsEffectiveDate()
    {
        var source = await Lever();
        await Run(source, 0, 150000m);

        await Run(source, 61, 150000m);

        var row = Assert.Single(_postings.ListBySource(source.Id));
        Assert.Equal((true, _t0.AddDays(61), 1797336000L), (row.Reposted, row.FirstSeenAt, Stored(source).Fields.EffectiveAt));
    }

    [Fact]
    public async Task WithoutAnExtractorNoFieldsAreStored()
    {
        var source = await Lever();
        await new PostingIngest(_postings, _clock).OnRunAsync(source, Listed(150000m), TestContext.Current.CancellationToken);

        var stored = Stored(source);
        Assert.Equal((null, null, null), (stored.Fields.TitleClean, stored.Fields.ConfigVersion, stored.FieldsHash));
    }

    private async Task<SourceRow> Lever() => _sources.GetSource(await _sources.AddSourceAsync("lever", "acme", "Acme Inc", TestContext.Current.CancellationToken))!;

    private Task<IReadOnlyList<long>> Run(SourceRow source, int day, decimal max)
    {
        _clock.Now = _t0.AddDays(day);
        return new PostingIngest(_postings, _clock, PostingExtractor.Extract).OnRunAsync(source, Listed(max), TestContext.Current.CancellationToken);
    }

    private StoredFields Stored(SourceRow source) => _postings.FieldsOf(Assert.Single(_postings.ListBySource(source.Id)).Id)!;

    // A Lever-shaped posting with no posted date, so its effective date is its first sighting.
    private static ListRun Listed(decimal max) => new(
        [
            new MappedPosting("0a1b", "Sr. Software Engineer - Remote", "https://jobs.example.com/0a1b", new Dictionary<FieldTarget, MappedField>
            {
                [FieldTarget.SalaryMin] = new(new NumberValue(120000m), "$.salaryRange.min", []),
                [FieldTarget.SalaryMax] = new(new NumberValue(max), "$.salaryRange.max", []),
                [FieldTarget.SalaryCurrency] = new(new TextValue("USD"), "$.salaryRange.currency", []),
                [FieldTarget.SalaryPeriod] = new(new TextValue("per-year-salary"), "$.salaryRange.interval", []),
            }),
        ],
        0, 1, true, StopReason.SinglePage, null, false, null, null);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
