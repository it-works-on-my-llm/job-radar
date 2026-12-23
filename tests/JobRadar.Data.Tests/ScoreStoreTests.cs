using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

public sealed class ScoreStoreTests : IAsyncDisposable
{
    private const string Document = """{"schemaVersion":1}""";

    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDatabase _database = new();
    private readonly WriterService _writer;
    private readonly DatabaseReader _reader;
    private readonly ScoreStore _scores;
    private readonly PostingStore _postings;
    private readonly SourceStore _sources;

    public ScoreStoreTests()
    {
        Migrator.Migrate(_database.Path, _database.BackupsFolder, _t0);
        _writer = new WriterService(_database.Path);
        _reader = new DatabaseReader(_database.Path);
        _scores = new ScoreStore(_writer, _reader);
        _postings = new PostingStore(_writer, _reader);
        _sources = new SourceStore(_writer, _reader);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        _database.Dispose();
    }

    [Fact]
    public void A0004DatabaseUpgradesAndKeepsItsPostings()
    {
        using var old = new TempDatabase();
        new Migrator(MigrationScript.LoadEmbedded().Take(4).ToList()).Apply(old.Path, old.BackupsFolder, _t0);
        using (var c = DbConnections.OpenWriter(old.Path))
        {
            Db.Execute(c, $"INSERT INTO source (definition_id, board_key, created_at) VALUES ({"example-ats"}, {"a"}, {0});");
            Db.Execute(c, $"""
                INSERT INTO posting (source_id, seen_key, source_job_id, title, listing_url, first_seen_at, last_seen_at, company)
                VALUES ({1}, {7}, {"1"}, {"Widget Engineer"}, {"https://jobs.example.com/1"}, {0}, {0}, {"Example Co"});
                """);
        }

        Migrator.Migrate(old.Path, old.BackupsFolder, _t0.AddMinutes(1));

        using var upgraded = DbConnections.OpenWriter(old.Path);
        Assert.Equal(MigrationScript.LoadEmbedded().Count, Db.ScalarInt64(upgraded, $"PRAGMA user_version;"));
        Assert.Equal("Example Co", Db.ScalarString(upgraded, $"SELECT company FROM posting WHERE title = {"Widget Engineer"};"));
        Assert.Equal(5, Db.ScalarInt64(upgraded, $"""
            SELECT count(*) FROM sqlite_schema WHERE name IN ('rule_set_version', 'rule_set_version_one_active', 'rule_set_version_no_delete',
                'rule_set_version_no_update', 'posting_score');
            """));
        Assert.Equal(0, Db.ScalarInt64(upgraded, $"SELECT count(*) FROM posting_score;"));
    }

    [Fact]
    public async Task RuleSetVersionsAreAppendOnlyExceptActive()
    {
        var version = await _scores.AddRuleSetVersionAsync("Mine", Document, _t0, Ct);

        await Assert.ThrowsAsync<SqliteException>(() => _writer.WriteAsync(c => Db.Execute(c, $"UPDATE rule_set_version SET document = {"[]"} WHERE version = {version};"), Ct));
        await Assert.ThrowsAsync<SqliteException>(() => _writer.WriteAsync(c => Db.Execute(c, $"UPDATE rule_set_version SET name = {"Other"};"), Ct));
        await Assert.ThrowsAsync<SqliteException>(() => _writer.WriteAsync(c => Db.Execute(c, $"DELETE FROM rule_set_version WHERE version = {version};"), Ct));
        await _writer.WriteAsync(c => Db.Execute(c, $"UPDATE rule_set_version SET active = 1 WHERE version = {version};"), Ct);

        Assert.Equal(new RuleSetVersion(version, "Mine", Document), _scores.GetActiveRuleSet());
        Assert.Equal(_t0.ToUnixTimeSeconds(), _reader.Read(c => Db.ScalarInt64(c, $"SELECT created_at FROM rule_set_version;")));
    }

    [Fact]
    public async Task AtMostOneVersionIsActive()
    {
        Assert.Null(_scores.GetActiveRuleSet());
        var (first, second) = (await _scores.AddRuleSetVersionAsync("A", Document, _t0, Ct), await _scores.AddRuleSetVersionAsync("B", Document, _t0, Ct));
        await _scores.ActivateRuleSetVersionAsync(first, Ct);

        await Assert.ThrowsAsync<SqliteException>(() => _writer.WriteAsync(c => Db.Execute(c, $"UPDATE rule_set_version SET active = 1 WHERE version = {second};"), Ct));
        Assert.Equal(first, _scores.GetActiveRuleSet()?.Version);
    }

    [Fact]
    public async Task ActivatingSwitchesVersionsAtomically()
    {
        var (first, second) = (await _scores.AddRuleSetVersionAsync("A", Document, _t0, Ct), await _scores.AddRuleSetVersionAsync("B", Document, _t0, Ct));
        await _scores.ActivateRuleSetVersionAsync(first, Ct);
        await _scores.ActivateRuleSetVersionAsync(second, Ct);
        Assert.Equal(("B", 1L), (_scores.GetActiveRuleSet()?.Name, _reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM rule_set_version WHERE active = 1;"))));

        // An unknown version fails after the old flag was cleared in the same transaction, so nothing changes.
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _scores.ActivateRuleSetVersionAsync(99, Ct));
        Assert.Equal(second, _scores.GetActiveRuleSet()?.Version);
    }

    [Fact]
    public async Task AddingAnActiveVersionReplacesTheActiveOneOrChangesNothing()
    {
        var first = await _scores.AddActiveRuleSetVersionAsync("A", Document, _t0, Ct);
        var second = await _scores.AddActiveRuleSetVersionAsync("B", Document, _t0, Ct);
        Assert.Equal((new RuleSetVersion(second, "B", Document), 1L), (_scores.GetActiveRuleSet(), _reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM rule_set_version WHERE active = 1;"))));

        // Not JSON, so the insert fails after the old flag was cleared in the same transaction.
        await Assert.ThrowsAsync<SqliteException>(() => _scores.AddActiveRuleSetVersionAsync("C", "nope", _t0, Ct));
        Assert.Equal((1L, 2L, second), (first, second, _scores.GetActiveRuleSet()?.Version));
    }

    [Fact]
    public async Task OldScoresAreDeletedInBatchesAndTheActiveVersionsAreKept()
    {
        var (version, posting) = await VersionAndPosting();
        var versions = new List<long> { version };
        for (var i = 0; i < 4; i++)
        {
            versions.Add(await _scores.AddRuleSetVersionAsync("More", Document, _t0, Ct));
        }

        foreach (var v in versions)
        {
            await _scores.SaveScoresAsync(v, [new PostingScore(posting, 50, true, false, 50, _t0, [0x7B, 0x7D])], Ct);
        }

        Assert.Equal(0, await _scores.DeleteOldScoresAsync(cancellationToken: Ct));

        // The active version is in the middle: older and newer ones both go, two rows at a time.
        await _scores.ActivateRuleSetVersionAsync(versions[2], Ct);
        Assert.Equal(4, await _scores.DeleteOldScoresAsync(batchSize: 2, Ct));
        Assert.Equal([versions[2]], _reader.Read(c => Db.Query(c, $"SELECT rule_set_version FROM posting_score;", r => r.GetInt64(0))));
    }

    [Fact]
    public async Task ScoresRoundTripAndUpsert()
    {
        var (version, posting) = await VersionAndPosting();
        var score = new PostingScore(posting, 64.5, true, false, 57, _t0, [0x7B, 0x7D]);
        await _scores.SaveScoresAsync(version, [score], Ct);
        Assert.Equivalent(score, _scores.GetScore(posting, version), strict: true);

        var rescored = new PostingScore(posting, 12.25, false, true, 10, _t0.AddDays(1), [0x5B, 0x5D]);
        await _scores.SaveScoresAsync(version, [rescored], Ct);
        Assert.Equivalent(rescored, _scores.GetScore(posting, version), strict: true);
        Assert.Equal(1, _reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM posting_score;")));
        Assert.Null(_scores.GetScore(posting, version + 1));
    }

    [Fact]
    public async Task AFailedBatchSavesNothing()
    {
        var (version, posting) = await VersionAndPosting();

        // The second score names no posting, so its foreign key fails after the first was written.
        await Assert.ThrowsAsync<SqliteException>(() => _scores.SaveScoresAsync(
            version, [new PostingScore(posting, 50, true, false, 50, _t0, [0x7B, 0x7D]), new PostingScore(posting + 100, 50, true, false, 50, _t0, [0x7B, 0x7D])], Ct));
        Assert.Null(_scores.GetScore(posting, version));
    }

    [Fact]
    public async Task PruningAPostingRemovesItsScores()
    {
        var (version, posting) = await VersionAndPosting();
        await _scores.SaveScoresAsync(version, [new PostingScore(posting, 50, true, false, 50, _t0, [0x7B, 0x7D])], Ct);

        var pruned = await new Pruner(_writer).PruneAsync(_t0.AddDays(Pruner.DefaultWindowDays + 1), cancellationToken: Ct);

        Assert.Equal(1, pruned.Postings);
        Assert.Null(_scores.GetScore(posting, version));
    }

    private async Task<(long Version, long Posting)> VersionAndPosting()
    {
        var version = await _scores.AddRuleSetVersionAsync("Mine", Document, _t0, Ct);
        var source = await _sources.AddSourceAsync("example-ats", "a", null, Ct);
        await _postings.IngestAsync(source, [new(SeenKey.Compute("example-ats", "a", "1"), "1", "Widget Engineer", "https://jobs.example.com/1", null, null)], false, _t0, cancellationToken: Ct);
        return (version, _postings.ListBySource(source).Single().Id);
    }
}
