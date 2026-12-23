using System.Net;
using System.Text;
using JobRadar.Data;
using JobRadar.Sources.Http;
using Microsoft.Data.Sqlite;

namespace JobRadar.Sources.Tests;

public sealed class SourceRunnerTests : IAsyncDisposable
{
    private const string Jobs = "https://api.example.com/v1/boards/acme/jobs";

    // Made-up ATSs on example.com: one single-page list, one paged list.
    private const string Definition = """
        {
          "formatVersion": 1, "id": "{ID}", "name": "Example ATS", "definitionVersion": "2026.12.1",
          "minEngineVersion": "0.1.0", "credit": "Job data from Example ATS", "hosts": ["api.example.com"],
          "politeness": { "initialRps": 1, "maxRps": 2 },
          "limits": { "maxPages": 5, "maxRecords": 100, "maxBytes": 100000, "timeoutSeconds": 30 },
          "board": { "keyFormat": "slug" },
          "discovery": { "urlPatterns": ["https://api.example.com/{board}"] },
          "list": {
            "request": { "method": "GET", "urlTemplate": "https://api.example.com/v1/boards/{board}/jobs" },
            "format": "json", "records": "$.jobs", "pagination": {PAGINATION}
          },
          "fields": { "sourceJobId": { "path": "$.id" }, "title": { "path": "$.title" }, "listingUrl": { "path": "$.url", "transforms": [{ "op": "absoluteUrl" }] } },
          "health": { "expectNonEmpty": true }
        }
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-runner-tests-").FullName;
    private readonly ManualTime _time = new();
    private readonly StubHandler _stub = new();
    private readonly List<(string Board, ListRun Run)> _handedOn = [];
    private readonly WriterService _writer;
    private readonly SourceStore _store;
    private readonly HttpFetcher _fetcher;

    public SourceRunnerTests()
    {
        Migrator.Migrate(DatabasePath, Path.Combine(_folder, "backups"), DateTimeOffset.UnixEpoch);
        _writer = new WriterService(DatabasePath);
        _store = new SourceStore(_writer, new DatabaseReader(DatabasePath), _time);
        _fetcher = new HttpFetcher(_stub);
    }

    private string DatabasePath => Path.Combine(_folder, "test.db");

    public async ValueTask DisposeAsync()
    {
        _fetcher.Dispose();
        await _writer.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task RunsAreSavedAndANotModifiedRunKeepsTheETag()
    {
        _stub.On(Jobs, r => r.Headers.IfNoneMatch.Any(e => e.Tag == "\"v1\"") ? new HttpResponseMessage(HttpStatusCode.NotModified) : Page(["a", "b"], "\"v1\""));
        var id = await Add("example-ats", "acme");
        await using var scheduler = await Started();

        Assert.Equal(("acme", 2), (_handedOn[0].Board, _handedOn[0].Run.Postings.Count));
        Assert.Equal("\"v1\"", _store.GetSource(id)!.ETag);
        Assert.Equal([(1, 0, null, null)], SavedRuns());

        await Step(scheduler, 6);
        Assert.Equal(2, _stub.Requests.Count);
        Assert.True(_handedOn[1].Run.NotModified);
        Assert.Equal((1, 3, null, 304), SavedRuns()[1]);
        Assert.Equal("\"v1\"", _store.GetSource(id)!.ETag);
    }

    [Fact]
    public async Task AFailedPageSavesItsStatusCode()
    {
        _stub.On(Jobs, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        await Add("example-ats", "acme");
        await using var scheduler = await Started();

        Assert.Equal([(0, (int)StopReason.FailedPage, (int)FetchOutcome.NotFound, 404)], SavedRuns());
    }

    [Fact]
    public async Task AnUnknownDefinitionSavesABuildErrorRun()
    {
        await Add("missing-ats", "acme");
        await using var scheduler = await Started();

        Assert.Equal([(0, (int)StopReason.FailedPage, (int)FetchOutcome.BuildError, null)], SavedRuns());
        Assert.Empty(_handedOn);
        Assert.Empty(_stub.Requests);
    }

    [Fact]
    public async Task ACompleteMultiPageRunLeavesNoValidators()
    {
        _stub.On($"{Jobs}?page=1", _ => Page(["a"], "\"v1\"")).On($"{Jobs}?page=2", _ => Page(["b"], null)).On($"{Jobs}?page=3", _ => Page([], null));
        var id = await Add("example-pages", "acme");
        await using var scheduler = await Started();

        Assert.Equal((3, true), (_store.LastCompleteRun(id)!.Pages, _handedOn[0].Run.Complete));
        Assert.Null(_store.GetSource(id)!.ETag);
    }

    [Fact]
    public async Task ACancelledRunIsNotSaved()
    {
        _stub.On(Jobs, async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await Add("example-ats", "acme");
        var scheduler = Scheduler();
        scheduler.Start();
        await ManualTime.Until(() => _stub.Requests.Count == 1);

        await scheduler.DisposeAsync();
        Assert.Empty(SavedRuns());
        Assert.Empty(_handedOn);
    }

    private static CompiledDefinition Compile(string id, string pagination)
    {
        var json = Definition.Replace("{ID}", id, StringComparison.Ordinal).Replace("{PAGINATION}", pagination, StringComparison.Ordinal);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var loaded = DefinitionLoader.Load(stream);
        Assert.Empty(loaded.Errors);
        return CompiledDefinition.Compile(loaded.Definition ?? throw new InvalidOperationException("No definition."));
    }

    private static HttpResponseMessage Page(string[] ids, string? etag)
    {
        var jobs = string.Join(',', ids.Select(id => $$"""{ "id": "{{id}}", "title": "T", "url": "/jobs/{{id}}" }"""));
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{ "jobs": [{{jobs}}] }""", Encoding.UTF8, "application/json") };
        if (etag is not null)
        {
            response.Headers.ETag = new(etag);
        }

        return response;
    }

    private FetchScheduler Scheduler()
    {
        var definitions = new Dictionary<string, CompiledDefinition>
        {
            ["example-ats"] = Compile("example-ats", """{ "style": "none" }"""),
            ["example-pages"] = Compile("example-pages", """{ "style": "page", "param": "page" }"""),
        };
        var runner = new SourceRunner(_store, _fetcher, definitions, (row, run, _) =>
        {
            lock (_handedOn)
            {
                _handedOn.Add((row.BoardKey, run));
            }

            return Task.CompletedTask;
        }, _time);
        return new FetchScheduler(_store, runner.RunAsync, _time, new Random(7));
    }

    private async Task<FetchScheduler> Started()
    {
        var scheduler = Scheduler();
        scheduler.Start();
        await ManualTime.Until(() => scheduler.IsIdle);
        return scheduler;
    }

    private async Task<long> Add(string definitionId, string board)
    {
        var id = await _store.AddSourceAsync(definitionId, board, null, TestContext.Current.CancellationToken);
        await _store.SetStarredAsync(id, true, TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>Moves the clock a minute at a time, letting the scheduler settle after each.</summary>
    private async Task Step(FetchScheduler scheduler, int minutes)
    {
        for (var i = 0; i < minutes; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            await ManualTime.Until(() => scheduler.IsIdle);
        }
    }

    /// <summary>(complete, stop_reason, failure, status_code) of every saved run, oldest first.</summary>
    private List<(long, long, long?, long?)> SavedRuns()
    {
        using var connection = new SqliteConnection($"Data Source={DatabasePath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT complete, stop_reason, failure, status_code FROM fetch_run ORDER BY id;";
        using var reader = command.ExecuteReader();
        var rows = new List<(long, long, long?, long?)>();
        while (reader.Read())
        {
            rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetInt64(3)));
        }

        return rows;
    }
}
