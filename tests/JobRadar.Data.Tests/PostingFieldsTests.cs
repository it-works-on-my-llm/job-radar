using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

public sealed class PostingFieldsTests : IAsyncDisposable
{
    // 12:00 UTC on day 20802, Unix second 1797336000.
    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly PostingFields _fields = new(
        "Senior Backend Engineer", "senior backend engineer", "backend engineer", "senior", 0, "Acme", "Engineering",
        """["Berlin","US"]""", 1, 1, 12000000, 15000000, "USD", 1, 1796000000, 1796000000, [1, 2, 3], "abc123", 1);

    private readonly TempDatabase _database = new();
    private readonly WriterService _writer;
    private readonly DatabaseReader _reader;
    private readonly PostingStore _store;
    private readonly SourceStore _sources;

    public PostingFieldsTests()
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

    [Fact]
    public void A0003DatabaseUpgradesWithTheNewColumnsNull()
    {
        using var old = new TempDatabase();
        new Migrator(MigrationScript.LoadEmbedded().Take(3).ToList()).Apply(old.Path, old.BackupsFolder, _t0);
        using (var c = DbConnections.OpenWriter(old.Path))
        {
            Db.Execute(c, $"INSERT INTO source (definition_id, board_key, created_at) VALUES ({"example-ats"}, {"a"}, {0});");
            Db.Execute(c, $"INSERT INTO seen (key, first_seen_day, last_seen_day) VALUES ({7}, {20800}, {20802});");
            Db.Execute(c, $"""
                INSERT INTO posting (source_id, seen_key, source_job_id, title, listing_url, first_seen_at, last_seen_at)
                VALUES ({1}, {7}, {"1"}, {"Widget Engineer"}, {"https://jobs.example.com/1"}, {0}, {0});
                """);
        }

        Migrator.Migrate(old.Path, old.BackupsFolder, _t0.AddMinutes(1));

        using var upgraded = DbConnections.OpenWriter(old.Path);
        Assert.Equal(MigrationScript.LoadEmbedded().Count, Db.ScalarInt64(upgraded, $"PRAGMA user_version;"));
        Assert.Equal((1L, "Widget Engineer"), Db.Query(upgraded, $"SELECT count(*), max(title) FROM posting;", r => (r.GetInt64(0), r.GetString(1))).Single());
        Assert.Equal((1L, 20800L), Db.Query(upgraded, $"SELECT count(*), max(first_seen_day) FROM seen;", r => (r.GetInt64(0), r.GetInt64(1))).Single());
        Assert.Equal(1, Db.ScalarInt64(upgraded, $"""
            SELECT count(*) FROM posting WHERE coalesce(title_clean, title_key, title_family_key, seniority, seniority_confidence, company,
                department, locations, workplace, employment_type, salary_min_minor, salary_max_minor, salary_currency, salary_period,
                posted_at, effective_at, evidence, config_version, extractor_version, fields_hash) IS NULL;
            """));
        Assert.Equal(1, Db.ScalarInt64(upgraded, $"SELECT count(*) FROM seen WHERE first_seen_at IS NULL;"));
        Assert.Equal(2, Db.ScalarInt64(upgraded, $"SELECT count(*) FROM sqlite_schema WHERE name IN ('posting_description_hash', 'posting_effective_at');"));
    }

    [Fact]
    public async Task ANewPostingStoresItsFields()
    {
        var source = await Source();
        await Ingest(source, 0, Posting(_fields));

        var stored = Stored(source);
        AssertFields(_fields, stored.Fields);
        Assert.Equal(16, stored.FieldsHash!.Length);
        Assert.Equal(_fields.Hash(), stored.FieldsHash);
    }

    [Fact]
    public async Task SeenAgainRewritesFieldsOnlyWhenTheyChange()
    {
        var source = await Source();
        await Ingest(source, 0, Posting(_fields));
        await _writer.WriteAsync(c => Db.Execute(c, $"""
            CREATE TABLE field_writes (n INTEGER NOT NULL) STRICT;
            INSERT INTO field_writes VALUES (0);
            CREATE TRIGGER count_field_writes AFTER UPDATE OF fields_hash ON posting BEGIN UPDATE field_writes SET n = n + 1; END;
            """), Ct);

        await Ingest(source, 1, Posting(_fields with { Evidence = [1, 2, 3] }));
        Assert.Equal(0, Writes());
        AssertFields(_fields, Stored(source).Fields);

        var raised = _fields with { SalaryMaxMinor = 16000000 };
        await Ingest(source, 2, Posting(raised));
        Assert.Equal(1, Writes());
        Assert.Equal(16000000L, Stored(source).Fields.SalaryMaxMinor);
        Assert.Equal(raised.Hash(), Stored(source).FieldsHash);

        await Ingest(source, 3, Posting(null));
        Assert.Equal(1, Writes());
        AssertFields(raised, Stored(source).Fields);

        long? Writes() => _reader.Read(c => Db.ScalarInt64(c, $"SELECT n FROM field_writes;"));
    }

    [Fact]
    public async Task ARepostWritesTheNewFields()
    {
        var source = await Source();
        await Ingest(source, 0, Posting(_fields));
        var reposted = _fields with { TitleClean = "Staff Backend Engineer", Seniority = "staff", EffectiveAt = 1802000000 };

        Assert.Equal(new IngestCounts(0, 1, 0, 0, 0), await Ingest(source, 61, Posting(reposted)));

        AssertFields(reposted, Stored(source).Fields);
        Assert.Equal(reposted.Hash(), Stored(source).FieldsHash);
    }

    [Fact]
    public async Task FirstSightingsAreExactOrTheStartOfTheFirstDay()
    {
        var source = await Source();
        await Ingest(source, 0, Posting(null));
        await _writer.WriteAsync(c => Db.Execute(c, $"INSERT INTO seen (key, first_seen_day, last_seen_day) VALUES ({42}, {20000}, {20000});"), Ct);

        var sightings = _store.FirstSightings([Key(), 42, 99]);

        Assert.Equal(2, sightings.Count);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797336000), sightings[Key()]);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1728000000), sightings[42]);
        Assert.False(sightings.ContainsKey(99));
    }

    [Theory]
    [InlineData(4, """["Berlin"]""")]
    [InlineData(1, "[Berlin")]
    public async Task ABadFieldFailsTheWholeBatch(int workplace, string locations)
    {
        var source = await Source();
        var bad = Posting(_fields with { Workplace = workplace, Locations = locations }) with { SeenKey = Key("2"), SourceJobId = "2" };

        await Assert.ThrowsAsync<SqliteException>(() => Ingest(source, 0, Posting(_fields), bad));

        Assert.Empty(_store.ListBySource(source));
        Assert.Equal(0, _reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM seen;")));
    }

    [Fact]
    public async Task AFieldsHashMustBe16Bytes()
    {
        var source = await Source();
        await Ingest(source, 0, Posting(_fields));

        await Assert.ThrowsAsync<SqliteException>(() => _writer.WriteAsync(c => Db.Execute(c, $"UPDATE posting SET fields_hash = {new byte[15]};"), Ct));

        Assert.Equal(_fields.Hash(), Stored(source).FieldsHash);
    }

    [Fact]
    public void TheFieldsHashIsStable()
    {
        var copy = _fields with { Evidence = [1, 2, 3] };
        Assert.Equal(_fields.Hash(), copy.Hash());
        Assert.Equal("de3e693cce403a1909378e8b31d7f5c2", Convert.ToHexStringLower(_fields.Hash()));
        Assert.NotEqual(_fields.Hash(), (_fields with { SalaryMinMinor = 12000001 }).Hash());
        Assert.NotEqual(_fields.Hash(), (_fields with { Evidence = null }).Hash());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static long Key(string job = "1") => SeenKey.Compute("example-ats", "a", job);

    private static IncomingPosting Posting(PostingFields? fields) =>
        new(Key(), "1", "Senior Backend Engineer", "https://jobs.example.com/1", null, null, fields);

    private static void AssertFields(PostingFields expected, PostingFields actual)
    {
        Assert.Equal(expected with { Evidence = null }, actual with { Evidence = null });
        Assert.Equal(expected.Evidence, actual.Evidence);
    }

    private Task<long> Source() => _sources.AddSourceAsync("example-ats", "a", null, Ct);

    private async Task<IngestCounts> Ingest(long source, int day, params IncomingPosting[] postings) =>
        (await _store.IngestAsync(source, postings, false, _t0.AddDays(day), cancellationToken: Ct)).Counts;

    private StoredFields Stored(long source) => _store.FieldsOf(Assert.Single(_store.ListBySource(source)).Id)!;
}
