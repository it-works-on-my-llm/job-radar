using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using JobRadar.Sources.Http;

namespace JobRadar.Sources.Tests;

public sealed class ListFetcherTests
{
    private const string Jobs = "https://api.example.com/v1/boards/acme/jobs";

    // A made-up ATS on example.com.
    private const string Definition = """
        {
          "formatVersion": 1, "id": "example-ats", "name": "Example ATS", "definitionVersion": "2026.12.1",
          "minEngineVersion": "0.1.0", "credit": "Job data from Example ATS", "hosts": ["api.example.com", "cdn.example.com"],
          "politeness": { "initialRps": 1, "maxRps": 2 },
          "limits": { "maxPages": 5, "maxRecords": 100, "maxBytes": 100000, "timeoutSeconds": 30 },
          "board": { "keyFormat": "slug" },
          "discovery": { "urlPatterns": ["https://api.example.com/{board}"] },
          "list": {
            "request": { "method": "GET", "urlTemplate": "https://api.example.com/v1/boards/{board}/jobs" },
            "format": "json", "records": "$.jobs", "pagination": { "style": "none" }
          },
          "fields": { "sourceJobId": { "path": "$.id" }, "title": { "path": "$.title" }, "listingUrl": { "path": "$.url", "transforms": [{ "op": "absoluteUrl" }] } },
          "health": { "expectNonEmpty": true }
        }
        """;

    [Fact]
    public async Task NoPaginationIsOneCompletePage()
    {
        var run = await Run(new StubHandler().On(Jobs, _ => Page(["a", "b"])));

        Assert.Equal((true, StopReason.SinglePage, 1, "a,b"), Summary(run));
    }

    [Fact]
    public async Task OffsetWalksUntilAnEmptyPage()
    {
        var stub = new StubHandler()
            .On($"{Jobs}?limit=2&offset=0", _ => Page(["a", "b"], etag: "\"v1\""))
            .On($"{Jobs}?limit=2&offset=2", _ => Page(["c", "d"]))
            .On($"{Jobs}?limit=2&offset=4", _ => Page([]));

        var run = await Run(stub, Paginate("""{ "style": "offset", "param": "offset", "pageSize": 2 }""", query: """{ "limit": "{limit}" }"""), new("\"v0\"", null));

        Assert.Equal((true, StopReason.EmptyPage, 3, "a,b,c,d"), Summary(run));
        Assert.Equal("\"v1\"", run.ETag);
        Assert.Equal([true, false, false], stub.Requests.Select(r => r.Request.Headers.Contains("If-None-Match")));
    }

    [Fact]
    public async Task PageAndCursorStyles()
    {
        var pages = new StubHandler()
            .On($"{Jobs}?page=1", _ => Page(["a"]))
            .On($"{Jobs}?page=2", _ => Page([]));
        Assert.Equal((true, StopReason.EmptyPage, 2, "a"), Summary(await Run(pages, Paginate("""{ "style": "page", "param": "page" }"""))));

        var cursors = new StubHandler()
            .On(Jobs, _ => Page(["a"], "\"next\": \"c 2\""))
            .On($"{Jobs}?cursor=c%202", _ => Page(["b"], "\"next\": null"));
        Assert.Equal((true, StopReason.NoNext, 2, "a,b"), Summary(await Run(cursors, Paginate("""{ "style": "cursor", "param": "cursor", "nextPath": "$.next" }"""))));
    }

    [Fact]
    public async Task NextUrlsResolveAndMustStayOnListedHosts()
    {
        var nextUrl = Paginate("""{ "style": "nextUrl", "nextPath": "$.next" }""");
        var stub = new StubHandler()
            .On(Jobs, _ => Page(["a"], "\"next\": \"/v1/p2\""))
            .On("https://api.example.com/v1/p2", _ => Page(["b"], "\"next\": \"https://cdn.example.com/p3\""))
            .On("https://cdn.example.com/p3", _ => Page(["c"]));
        Assert.Equal((true, StopReason.NoNext, 3, "a,b,c"), Summary(await Run(stub, nextUrl)));

        var offHost = new StubHandler().On(Jobs, _ => Page(["a"], "\"next\": \"https://evil.example.net/p2\""));
        Assert.Equal((false, StopReason.OffHostNext, 1, "a"), Summary(await Run(offHost, nextUrl)));
    }

    [Fact]
    public async Task LinkHeaderFollowsRelNext()
    {
        var stub = new StubHandler()
            .On(Jobs, _ => Page(["a"], link: "<https://api.example.com/v1/p0>; rel=\"prev first\", <https://api.example.com/v1/p2>; title=\"more\"; rel=\"last next\""))
            .On("https://api.example.com/v1/p2", _ => Page(["b"], link: "<https://api.example.com/v1/p0>; rel=prev"));

        Assert.Equal((true, StopReason.NoNext, 2, "a,b"), Summary(await Run(stub, Paginate("""{ "style": "linkHeader" }"""))));
    }

    [Fact]
    public async Task PageAndRecordLimitsLeaveTheRunIncomplete()
    {
        var full = new StubHandler()
            .On($"{Jobs}?page=1", _ => Page(["a", "b"]))
            .On($"{Jobs}?page=2", _ => Page(["c", "d"]));

        Assert.Equal((false, StopReason.MaxPages, 2, "a,b,c,d"), Summary(await Run(full, Paginate("""{ "style": "page", "param": "page" }""", maxPages: 2))));
        Assert.Equal((false, StopReason.MaxRecords, 2, "a,b,c"), Summary(await Run(full, Paginate("""{ "style": "page", "param": "page" }""", maxRecords: 3))));
    }

    [Fact]
    public async Task RepeatedPagesFailuresAndDuplicates()
    {
        var page = Paginate("""{ "style": "page", "param": "page" }""");
        var repeated = new StubHandler().On($"{Jobs}?page=1", _ => Page(["a"])).On($"{Jobs}?page=2", _ => Page(["a"]));
        Assert.Equal((false, StopReason.RepeatedPage, 2, "a"), Summary(await Run(repeated, page)));

        var failing = new StubHandler().On($"{Jobs}?page=1", _ => Page(["a"])).On($"{Jobs}?page=2", _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var failed = await Run(failing, page);
        Assert.Equal((false, StopReason.FailedPage, 2, "a"), Summary(failed));
        Assert.Equal((FetchOutcome.ServerError, 500), (failed.Failure, failed.FailureStatusCode));

        var overlapping = new StubHandler()
            .On($"{Jobs}?page=1", _ => Page(["a", "b"]))
            .On($"{Jobs}?page=2", _ => Page(["b", "c"]))
            .On($"{Jobs}?page=3", _ => Page([]));
        Assert.Equal((true, StopReason.EmptyPage, 3, "a,b,c"), Summary(await Run(overlapping, page)));
    }

    [Fact]
    public async Task NotModifiedParseErrorsAndNextLink()
    {
        var notModified = await Run(new StubHandler().On(Jobs, _ => new HttpResponseMessage(HttpStatusCode.NotModified)), conditional: new("\"v1\"", null));
        Assert.Equal((true, StopReason.NotModified, 1, ""), Summary(notModified));
        Assert.True(notModified.NotModified);

        var garbage = new StubHandler().On(Jobs, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>not json") });
        Assert.Equal((false, StopReason.ParseError, 1, ""), Summary(await Run(garbage)));

        Assert.Equal((false, StopReason.UnsupportedPagination, 0, ""), Summary(await Run(new StubHandler(), Paginate("""{ "style": "nextLink", "nextPath": "$.next" }"""))));
    }

    [Fact]
    public async Task ALimiterSpacesPagesToOneHost()
    {
        var time = new ManualTime();
        var stub = new StubHandler()
            .On($"{Jobs}?page=1", _ => Page(["a"]))
            .On($"{Jobs}?page=2", _ => Page([]));

        // The definition's initialRps is 1, so page 2 starts a second after page 1.
        var run = Run(stub, Paginate("""{ "style": "page", "param": "page" }"""), limiter: new HostRateLimiter(time));
        await ManualTime.Until(() => time.PendingTimers == 1);
        Assert.Single(stub.Requests);
        time.Advance(TimeSpan.FromSeconds(0.99));
        Assert.Equal(1, time.PendingTimers);
        time.Advance(TimeSpan.FromSeconds(0.01));

        Assert.Equal((true, StopReason.EmptyPage, 2, "a"), Summary(await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)));
    }

    private static (bool, StopReason, int, string) Summary(ListRun run) =>
        (run.Complete, run.StopReason, run.Pages, string.Join(',', run.Postings.Select(p => p.SourceJobId)));

    private static Action<JsonNode> Paginate(string pagination, string? query = null, int? maxPages = null, int? maxRecords = null) => d =>
    {
        d["list"]!["pagination"] = JsonNode.Parse(pagination);
        if (query is not null)
        {
            d["list"]!["request"]!["query"] = JsonNode.Parse(query);
        }

        d["limits"]!["maxPages"] = maxPages ?? 5;
        d["limits"]!["maxRecords"] = maxRecords ?? 100;
    };

    private static HttpResponseMessage Page(string[] ids, string? extra = null, string? etag = null, string? link = null)
    {
        var jobs = string.Join(',', ids.Select(id => $$"""{ "id": "{{id}}", "title": "T", "url": "/jobs/{{id}}" }"""));
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""{ "jobs": [{{jobs}}]{{(extra is null ? "" : ", " + extra)}} }""", Encoding.UTF8, "application/json"),
        };
        if (etag is not null)
        {
            response.Headers.ETag = new(etag);
        }

        if (link is not null)
        {
            response.Headers.TryAddWithoutValidation("Link", link);
        }

        return response;
    }

    private static async Task<ListRun> Run(StubHandler stub, Action<JsonNode>? tweak = null, ConditionalHeaders? conditional = null, HostRateLimiter? limiter = null)
    {
        var node = JsonNode.Parse(Definition)!;
        tweak?.Invoke(node);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(node.ToJsonString()));
        var loaded = DefinitionLoader.Load(stream);
        Assert.Empty(loaded.Errors);
        using var fetcher = new HttpFetcher(stub, limiter: limiter);
        var definition = CompiledDefinition.Compile(loaded.Definition ?? throw new InvalidOperationException("No definition."));
        return await ListFetcher.FetchAsync(definition, "acme", fetcher, conditional, TestContext.Current.CancellationToken);
    }
}
