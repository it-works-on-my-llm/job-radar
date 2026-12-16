using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using JobRadar.Sources.Http;

namespace JobRadar.Sources.Tests;

public sealed class HttpFetcherTests
{
    private const string Jobs = "https://api.example.com/v1/boards/acme/jobs";
    private static readonly DateTimeOffset _now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    // A made-up ATS on example.com.
    private const string Definition = """
        {
          "formatVersion": 1, "id": "example-ats", "name": "Example ATS", "definitionVersion": "2026.12.1",
          "minEngineVersion": "0.1.0", "credit": "Job data from Example ATS", "hosts": ["api.example.com", "cdn.example.com"],
          "politeness": { "initialRps": 1, "maxRps": 2 },
          "limits": { "maxPages": 5, "maxRecords": 100, "maxBytes": 1000, "timeoutSeconds": 30 },
          "board": { "keyFormat": "slug" },
          "discovery": { "urlPatterns": ["https://api.example.com/{board}"] },
          "list": {
            "request": { "method": "GET", "urlTemplate": "https://api.example.com/v1/boards/{board}/jobs", "headers": { "Accept": "application/json" } },
            "format": "json", "records": "$.jobs", "pagination": { "style": "none" }
          },
          "fields": { "sourceJobId": { "path": "$.id" }, "title": { "path": "$.title" }, "listingUrl": { "path": "$.url" } },
          "health": { "expectNonEmpty": true }
        }
        """;

    [Fact]
    public async Task OkKeepsBodyAndValidators()
    {
        var stub = new StubHandler().On(Jobs, _ => Response(200, "hello", r =>
        {
            r.Headers.ETag = new("\"v1\"");
            r.Content.Headers.LastModified = _now;
            r.Headers.Add("Link", "<https://api.example.com/next>; rel=\"next\"");
        }));

        var result = await Fetch(stub);

        Assert.Equal((FetchOutcome.Ok, 200, Jobs, "hello"), (result.Outcome, result.StatusCode, result.FinalUrl?.AbsoluteUri, Encoding.UTF8.GetString(result.Body!)));
        Assert.Equal(("text/plain; charset=utf-8", "\"v1\"", "Wed, 16 Dec 2026 12:00:00 GMT"), (result.ContentType, result.ETag, result.LastModified));
        Assert.Equal("<https://api.example.com/next>; rel=\"next\"", result.Link);
        Assert.Equal(["application/json", RequestBuilder.UserAgent], stub.Requests[0].Request.Headers.NonValidated.Select(h => h.Value.ToString()));
    }

    [Theory]
    [InlineData(204, FetchOutcome.Ok)]
    [InlineData(304, FetchOutcome.NotModified)]
    [InlineData(404, FetchOutcome.NotFound)]
    [InlineData(410, FetchOutcome.NotFound)]
    [InlineData(401, FetchOutcome.Blocked)]
    [InlineData(403, FetchOutcome.Blocked)]
    [InlineData(429, FetchOutcome.Blocked)]
    [InlineData(999, FetchOutcome.Blocked)]
    [InlineData(400, FetchOutcome.ClientError)]
    [InlineData(418, FetchOutcome.ClientError)]
    [InlineData(500, FetchOutcome.ServerError)]
    [InlineData(503, FetchOutcome.ServerError)]
    [InlineData(302, FetchOutcome.Redirect)]
    public async Task StatusCodesAreClassified(int status, FetchOutcome outcome)
    {
        var result = await Fetch(new StubHandler().On(Jobs, _ => Response(status, "x")));

        Assert.Equal((outcome, status), (result.Outcome, result.StatusCode));
        Assert.Equal(outcome == FetchOutcome.Ok, result.Body is not null);
    }

    [Fact]
    public async Task RedirectsAreNotFollowedYet()
    {
        var stub = new StubHandler().On(Jobs, _ => Redirect(302, "/elsewhere"));

        Assert.Equal(FetchOutcome.Redirect, (await Fetch(stub)).Outcome);
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task BuildErrorsAndNetworkErrorsAreClassified()
    {
        using var fetcher = new HttpFetcher(new StubHandler());
        Assert.Equal(FetchOutcome.BuildError, (await fetcher.SendAsync(Compile(), new(null, "bad"), null, Token)).Outcome);

        var failing = new StubHandler().On(Jobs, (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("refused")));
        Assert.Equal(FetchOutcome.NetworkError, (await Fetch(failing)).Outcome);
    }

    [Fact]
    public async Task ContentLengthOverTheLimitIsNotRead()
    {
        var body = new WatchedStream(new byte[2000]);
        var result = await Fetch(new StubHandler().On(Jobs, _ =>
        {
            var content = new StreamContent(body);
            content.Headers.ContentLength = 2000;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));

        Assert.Equal(FetchOutcome.TooLarge, result.Outcome);
        Assert.Null(result.Body);
        Assert.False(body.WasRead);
    }

    [Fact]
    public async Task ChunkedBodyOverTheLimitIsCut()
    {
        var result = await Fetch(new StubHandler().On(Jobs, _ =>
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new WatchedStream(new byte[1001])) };
        }));

        Assert.Equal(FetchOutcome.TooLarge, result.Outcome);
    }

    [Fact]
    public async Task SlowServerTimesOutButCallerCancellationThrows()
    {
        var slow = new StubHandler().On(Jobs, async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Response(200, "late");
        });
        Assert.Equal(FetchOutcome.Timeout, (await Fetch(slow, d => d["limits"]!["timeoutSeconds"] = 1)).Outcome);

        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
        caller.CancelAfter(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Fetch(slow, token: caller.Token));
    }

    [Theory]
    [InlineData("120", 120)]
    [InlineData("date+90", 90)]
    [InlineData("date-90", 0)]
    [InlineData("100000", 86_400)]
    public async Task RetryAfterIsReadAndClamped(string header, int seconds)
    {
        var value = header.StartsWith("date", StringComparison.Ordinal)
            ? _now.AddSeconds(int.Parse(header[4..], System.Globalization.CultureInfo.InvariantCulture)).ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            : header;

        var result = await Fetch(new StubHandler().On(Jobs, _ => Response(429, "", r => r.Headers.TryAddWithoutValidation("Retry-After", value))));

        Assert.Equal(TimeSpan.FromSeconds(seconds), result.RetryAfter);
    }

    [Fact]
    public async Task ConditionalHeadersAreSentAnd304IsNotModified()
    {
        var stub = new StubHandler().On(Jobs, r =>
            r.Headers.NonValidated["If-None-Match"].ToString() == "\"v1\"" && r.Headers.NonValidated["If-Modified-Since"].ToString() == "Wed, 16 Dec 2026 12:00:00 GMT"
                ? Response(304, "")
                : Response(200, "full"));

        var result = await Fetch(stub, conditional: new("\"v1\"", "Wed, 16 Dec 2026 12:00:00 GMT"));

        Assert.Equal((FetchOutcome.NotModified, null), (result.Outcome, result.Body));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<FetchResponse> Fetch(StubHandler stub, Action<JsonNode>? tweak = null, ConditionalHeaders? conditional = null, CancellationToken? token = null)
    {
        var definition = Compile(tweak);
        using var fetcher = new HttpFetcher(stub, new FakeTime(_now));
        var built = RequestBuilder.Build(definition, definition.Definition.List!.Request!, new(Board: "acme"));
        return await fetcher.SendAsync(definition, built, conditional, token ?? Token);
    }

    private static HttpResponseMessage Response(int status, string body, Action<HttpResponseMessage>? configure = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };
        configure?.Invoke(response);
        return response;
    }

    private static HttpResponseMessage Redirect(int status, string location)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        response.Headers.TryAddWithoutValidation("Location", location);
        return response;
    }

    private static CompiledDefinition Compile(Action<JsonNode>? tweak = null)
    {
        var node = JsonNode.Parse(Definition)!;
        tweak?.Invoke(node);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(node.ToJsonString()));
        var loaded = DefinitionLoader.Load(stream);
        Assert.Empty(loaded.Errors);
        return CompiledDefinition.Compile(loaded.Definition ?? throw new InvalidOperationException("No definition."));
    }

    /// <summary>A non-seekable body that remembers whether anyone read it.</summary>
    private sealed class WatchedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public bool WasRead { get; private set; }

        public override bool CanSeek => false;

        public override int Read(byte[] buffer, int offset, int count)
        {
            WasRead = true;
            return base.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WasRead = true;
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
