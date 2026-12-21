using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

public sealed class SourceStoreTests : IAsyncDisposable
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDatabase _database = new();
    private readonly WriterService _writer;
    private readonly SourceStore _store;

    public SourceStoreTests()
    {
        Migrator.Migrate(_database.Path, _database.BackupsFolder, _t0);
        _writer = new WriterService(_database.Path);
        _store = new SourceStore(_writer, new DatabaseReader(_database.Path), new FixedTime(_t0));
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        _database.Dispose();
    }

    [Fact]
    public void VersionOneDatabaseUpgradesWithABackup()
    {
        using var old = new TempDatabase();
        new Migrator(MigrationScript.LoadEmbedded().Take(1).ToList()).Apply(old.Path, old.BackupsFolder, _t0);
        Migrator.Migrate(old.Path, old.BackupsFolder, _t0.AddMinutes(1));

        Assert.Equal("jobradar-v1-20261215T120100Z.db", Path.GetFileName(Assert.Single(Directory.GetFiles(old.BackupsFolder))));
        using var c = DbConnections.OpenWriter(old.Path);
        Assert.Equal(MigrationScript.LoadEmbedded().Count, Db.ScalarInt64(c, $"PRAGMA user_version;"));
        Assert.Equal(3, Db.ScalarInt64(c, $"SELECT count(*) FROM sqlite_schema WHERE name IN ('source', 'fetch_run', 'fetch_run_source_finished');"));
    }

    [Fact]
    public async Task AddingIsIdempotentAndActiveBoardsListStarredFirst()
    {
        var a = await Add("a");
        var b = await Add("b", "Board B");
        var c = await Add("c");
        Assert.Equal(a, await Add("a", "ignored"));

        await _store.SetStarredAsync(c, true, Ct);
        await _store.SetStatusAsync(b, SourceStatus.Disabled, Ct);

        Assert.Equal([c, a], _store.ListActive().Select(s => s.Id));
        Assert.Equal(new SourceRow(b, "example-ats", "b", "Board B", SourceStatus.Disabled, false, null, null, _t0), _store.GetSource(b));
        Assert.Null(_store.GetSource(999));
    }

    [Fact]
    public async Task StatusAndStarredChecksRejectBadValues()
    {
        var id = await Add("a");

        await Assert.ThrowsAsync<SqliteException>(() => _store.SetStatusAsync(id, (SourceStatus)3, Ct));
        await Assert.ThrowsAsync<SqliteException>(() => _writer.WriteAsync(c => Db.Execute(c, $"UPDATE source SET starred = 2;"), Ct));
        Assert.Equal((SourceStatus.Active, false), (_store.GetSource(id)!.Status, _store.GetSource(id)!.Starred));
    }

    [Fact]
    public async Task ValidatorsAreKeptOnlyForCompleteSinglePageRuns()
    {
        var id = await Add("a");

        var complete = Run(id, complete: true, pages: 1);
        await _store.SaveRunAsync(complete, "\"v1\"", "Tue, 15 Dec 2026 12:00:00 GMT", Ct);
        Assert.Equal(("\"v1\"", "Tue, 15 Dec 2026 12:00:00 GMT"), Validators(id));
        Assert.Equal(complete, _store.LastCompleteRun(id));

        await _store.SaveRunAsync(Run(id, complete: false, failure: 5, statusCode: 500, pages: 1), "\"v2\"", null, Ct);
        Assert.Equal(("\"v1\"", "Tue, 15 Dec 2026 12:00:00 GMT"), Validators(id));

        await _store.SaveRunAsync(Run(id, complete: true, statusCode: 304, pages: 1), "\"v3\"", null, Ct);
        Assert.Equal(("\"v1\"", "Tue, 15 Dec 2026 12:00:00 GMT"), Validators(id));

        // A first-page 304 can't vouch for later pages, so a multi-page run clears them.
        await _store.SaveRunAsync(Run(id, complete: true, pages: 3), "\"v4\"", "Wed, 16 Dec 2026 12:00:00 GMT", Ct);
        Assert.Equal((null, null), Validators(id));
    }

    [Fact]
    public async Task LastCompleteRunSkipsIncompleteRunsAndDeletingASourceDeletesItsRuns()
    {
        var id = await Add("a");
        Assert.Null(_store.LastCompleteRun(id));

        var complete = Run(id, complete: true, minutes: 1);
        await _store.SaveRunAsync(complete, null, null, Ct);
        await _store.SaveRunAsync(Run(id, complete: false, minutes: 2), null, null, Ct);
        Assert.Equal(complete, _store.LastCompleteRun(id));

        await _writer.WriteAsync(c => Db.Execute(c, $"DELETE FROM source WHERE id = {id};"), Ct);
        using var c = DbConnections.OpenWriter(_database.Path);
        Assert.Equal(0, Db.ScalarInt64(c, $"SELECT count(*) FROM fetch_run;"));
    }

    [Fact]
    public async Task FindingABoardMatchesItsDefinitionAndKeyExactly()
    {
        var id = await Add("acme");

        Assert.Equal(id, _store.FindSource("example-ats", "acme")?.Id);
        Assert.Null(_store.FindSource("example-ats", "Acme"));
        Assert.Null(_store.FindSource("other-ats", "acme"));
    }

    [Fact]
    public async Task EachBoardListsWithItsNewestRunWhateverItsStatus()
    {
        var complete = await Add("complete");
        var failed = await Add("failed", "Failed Board");
        var never = await Add("never");
        await _store.SetStarredAsync(never, true, Ct);
        await _store.SetStatusAsync(failed, SourceStatus.Disabled, Ct);
        var newest = Run(complete, complete: true, minutes: 5);
        await _store.SaveRunAsync(newest, null, null, Ct);
        await _store.SaveRunAsync(Run(complete, complete: false, failure: 11, statusCode: null, minutes: 1), null, null, Ct);
        await _store.SaveRunAsync(Run(failed, complete: true, minutes: 1), null, null, Ct);
        var failure = Run(failed, complete: false, failure: 5, statusCode: 500, minutes: 2);
        await _store.SaveRunAsync(failure, null, null, Ct);

        var boards = _store.ListWithLastRun();

        Assert.Equal([never, complete, failed], boards.Select(b => b.Source.Id));
        Assert.Equal([null, newest, failure], boards.Select(b => b.LastRun));
        Assert.Equal(_store.GetSource(failed), boards[2].Source);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<long> Add(string board, string? name = null) => _store.AddSourceAsync("example-ats", board, name, Ct);

    private (string?, string?) Validators(long id) => _store.GetSource(id) is { } s ? (s.ETag, s.LastModified) : default;

    private static FetchRunRecord Run(long sourceId, bool complete, int? failure = null, int? statusCode = 200, int minutes = 0, int pages = 2) =>
        new(sourceId, _t0.AddMinutes(minutes), _t0.AddMinutes(minutes).AddSeconds(30), pages, 40, 1, complete, complete ? 1 : 9, failure, statusCode);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
