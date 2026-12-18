using System.Net;
using System.Text;
using JobRadar.Data;
using JobRadar.Sources.Http;
using JobRadar.Sources.RichText;
using Microsoft.Data.Sqlite;

namespace JobRadar.Sources.Tests;

public sealed class PostingIngestTests : IAsyncDisposable
{
    private const string Jobs = "https://api.example.com/v1/boards/acme/jobs";

    // A made-up single-page ATS on example.com that maps a description.
    private const string Definition = """
        {
          "formatVersion": 1, "id": "example-ats", "name": "Example ATS", "definitionVersion": "2026.12.1",
          "minEngineVersion": "0.1.0", "credit": "Job data from Example ATS", "hosts": ["api.example.com"],
          "politeness": { "initialRps": 1, "maxRps": 2 },
          "limits": { "maxPages": 5, "maxRecords": 100, "maxBytes": 100000, "timeoutSeconds": 30 },
          "board": { "keyFormat": "slug" },
          "discovery": { "urlPatterns": ["https://api.example.com/{board}"] },
          "list": {
            "request": { "method": "GET", "urlTemplate": "https://api.example.com/v1/boards/{board}/jobs" },
            "format": "json", "records": "$.jobs", "pagination": { "style": "none" }
          },
          "fields": {
            "sourceJobId": { "path": "$.id" }, "title": { "path": "$.title" },
            "listingUrl": { "path": "$.url", "transforms": [{ "op": "absoluteUrl" }] }, "descriptionHtml": { "path": "$.content" }
          },
          "health": { "expectNonEmpty": true }
        }
        """;

    // 12:00 UTC on day 20802.
    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-ingest-tests-").FullName;
    private readonly Clock _clock = new() { Now = _t0 };
    private readonly StubHandler _stub = new();
    private readonly WriterService _writer;
    private readonly DatabaseReader _reader;
    private readonly SourceStore _sources;
    private readonly PostingStore _postings;
    private readonly PostingIngest _ingest;
    private readonly HttpFetcher _fetcher;
    private readonly SourceRunner _runner;
    private (string Id, string? Content)[] _listed = [];

    public PostingIngestTests()
    {
        var database = Path.Combine(_folder, "test.db");
        Migrator.Migrate(database, Path.Combine(_folder, "backups"), _t0);
        _writer = new WriterService(database);
        _reader = new DatabaseReader(database);
        _sources = new SourceStore(_writer, _reader, _clock);
        _postings = new PostingStore(_writer, _reader);
        _ingest = new PostingIngest(_postings, _clock);
        _fetcher = new HttpFetcher(_stub);
        _runner = new SourceRunner(_sources, _fetcher, new Dictionary<string, CompiledDefinition> { ["example-ats"] = Compile() }, _ingest.OnRunAsync, _clock);
        _stub.On(Jobs, r => r.Headers.IfNoneMatch.Any(e => e.Tag == "\"v1\"") ? new HttpResponseMessage(HttpStatusCode.NotModified) : Page());
    }

    public async ValueTask DisposeAsync()
    {
        _fetcher.Dispose();
        await _writer.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task ARunStoresItsPostingsAndOneSanitizedDescription()
    {
        var id = await Board();
        _listed = [("a", "<p>Write to jobs@example.com</p><script>steal()</script>"), ("b", null)];

        await Run(id);

        var rows = _postings.ListBySource(id);
        Assert.Equal(["a", "b"], rows.Select(p => p.SourceJobId));
        Assert.Null(rows[1].DescriptionHash);
        var data = Assert.Single(_reader.Read(c => Db.Query(c, $"SELECT data FROM description;", r => (byte[])r.GetValue(0))));
        Assert.True(RichDocumentCodec.TryDecode(data, out var document));
        Assert.True(document.Blocks is [Paragraph { Inlines: [Text { Value: "Write to [email removed]" }] }]);
        Assert.Equal(rows[0].DescriptionHash, RichDocumentCodec.ContentHash(document));
    }

    [Fact]
    public async Task NoDescriptionOrOneThatSanitizesToNothingStoresNone()
    {
        var id = await Board();
        _listed = [("a", null), ("b", "<script>steal()</script><style>p{}</style>")];

        await Run(id);

        Assert.Equal([null, null], _postings.ListBySource(id).Select(p => p.DescriptionHash));
        Assert.Equal(0, _reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM description;")));
    }

    [Fact]
    public async Task ANotModifiedRunClosesNothingAndTouchesOpenPostingsOncePerDay()
    {
        var id = await Board();
        await _ingest.OnRunAsync(Row(id), Listed(true, "a"), Ct);

        _clock.Now = _t0.AddDays(1);
        await _ingest.OnRunAsync(Row(id), NotModified(), Ct);
        _clock.Now = _t0.AddDays(1).AddHours(6);
        await _ingest.OnRunAsync(Row(id), NotModified(), Ct);

        var row = Assert.Single(_postings.ListBySource(id));
        Assert.Equal(((DateTimeOffset?)null, _t0.AddDays(1)), (row.ClosedAt, row.LastSeenAt));
        Assert.Equal(20803, LastSeenDay("a"));
    }

    [Fact]
    public async Task OnlyACompleteRunClosesWhatIsMissing()
    {
        var id = await Board();
        await _ingest.OnRunAsync(Row(id), Listed(true, "a", "b"), Ct);

        await _ingest.OnRunAsync(Row(id), Listed(false, "a"), Ct);
        Assert.Null(_postings.ListBySource(id).Single(p => p.SourceJobId == "b").ClosedAt);

        await _ingest.OnRunAsync(Row(id), Listed(true, "a"), Ct);
        Assert.Equal(_t0, _postings.ListBySource(id).Single(p => p.SourceJobId == "b").ClosedAt);
    }

    [Fact]
    public async Task EachDaysFirstRunSendsNoValidators()
    {
        var id = await Board();
        _listed = [("a", null)];

        foreach (var at in new[] { _t0, _t0.AddHours(1), _t0.AddDays(1), _t0.AddDays(1).AddHours(1) })
        {
            _clock.Now = at;
            await Run(id);
        }

        Assert.Equal([false, true, false, true], _stub.Requests.Select(r => r.Request.Headers.IfNoneMatch.Count > 0));
        Assert.Equal("\"v1\"", _sources.GetSource(id)!.ETag);
    }

    [Fact]
    public async Task APrunedPostingStillListedStaysFreshAndIsNeverAReposting()
    {
        var id = await Board();
        _listed = [("a", null)];
        await Run(id);
        await _writer.WriteAsync(c => Db.Execute(c, $"DELETE FROM posting;"), Ct);

        for (var day = 1; day <= 61; day++)
        {
            _clock.Now = _t0.AddDays(day);
            await Run(id);
        }

        Assert.Empty(_postings.ListBySource(id));
        Assert.Equal(20863, LastSeenDay("a"));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CompiledDefinition Compile()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Definition));
        var loaded = DefinitionLoader.Load(stream);
        Assert.Empty(loaded.Errors);
        return CompiledDefinition.Compile(loaded.Definition ?? throw new InvalidOperationException("No definition."));
    }

    private static ListRun Listed(bool complete, params string[] ids) =>
        new([.. ids.Select(i => new MappedPosting(i, "T", "https://api.example.com/jobs/" + i, new Dictionary<FieldTarget, MappedField>()))],
            0, 1, complete, StopReason.SinglePage, null, false, null, null);

    private static ListRun NotModified() => new([], 0, 1, true, StopReason.NotModified, null, true, "\"v1\"", null);

    private HttpResponseMessage Page()
    {
        var jobs = string.Join(',', _listed.Select(j => $$"""{ "id": "{{j.Id}}", "title": "T", "url": "/jobs/{{j.Id}}"{{(j.Content is null ? "" : $", \"content\": \"{j.Content}\"")}} }"""));
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{ "jobs": [{{jobs}}] }""", Encoding.UTF8, "application/json") };
        response.Headers.ETag = new("\"v1\"");
        return response;
    }

    private Task<long> Board() => _sources.AddSourceAsync("example-ats", "acme", null, Ct);

    private SourceRow Row(long id) => _sources.GetSource(id)!;

    private Task Run(long id) => _runner.RunAsync(Row(id), Ct);

    private long LastSeenDay(string job)
    {
        var key = SeenKey.Compute("example-ats", "acme", job);
        return _reader.Read(c => Db.ScalarInt64(c, $"SELECT last_seen_day FROM seen WHERE key = {key};")) ?? -1;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
