using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JobRadar.Sources.Http;

namespace JobRadar.Sources.Tests;

public sealed class RequestBuilderTests
{
    // A made-up ATS on example.com.
    private const string Definition = """
        {
          "formatVersion": 1, "id": "example-ats", "name": "Example ATS", "definitionVersion": "2026.12.1",
          "minEngineVersion": "0.1.0", "credit": "Job data from Example ATS", "hosts": ["api.example.com"],
          "politeness": { "initialRps": 1, "maxRps": 2 },
          "limits": { "maxPages": 5, "maxRecords": 100, "maxBytes": 1048576, "timeoutSeconds": 30 },
          "board": { "keyFormat": "slug" },
          "discovery": { "urlPatterns": ["https://api.example.com/{board}"] },
          "list": {
            "request": {
              "method": "GET", "urlTemplate": "https://api.example.com/v1/boards/{board}/jobs",
              "query": { "limit": "{limit}", "q": "a b&c" },
              "headers": { "Accept": "application/json", "Accept-Language": "en", "Content-Type": "text/plain" }
            },
            "format": "json", "records": "$.jobs", "pagination": { "style": "none" }
          },
          "detail": { "request": { "method": "GET", "urlTemplate": "https://api.example.com/v1/jobs/{id}/detail" }, "when": "newOrChanged" },
          "fields": { "sourceJobId": { "path": "$.id" }, "title": { "path": "$.title" }, "listingUrl": { "path": "$.url" } },
          "health": { "expectNonEmpty": true }
        }
        """;

    [Fact]
    public void NormalGetHasTheExactUrlAndHeaders()
    {
        var definition = Compile();
        using var request = Built(definition, definition.Definition.List!.Request!, new(Board: "acme", Limit: 50));

        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.example.com/v1/boards/acme/jobs?limit=50&q=a%20b%26c", request.RequestUri!.AbsoluteUri);
        Assert.Equal(
            ["Accept: application/json", "Accept-Language: en", $"User-Agent: {RequestBuilder.UserAgent}"],
            request.Headers.NonValidated.Select(h => $"{h.Key}: {h.Value}"));
        Assert.Null(request.Content);
    }

    [Theory]
    [InlineData("acme", true)]
    [InlineData("acme-co", true)]
    [InlineData("a1", true)]
    [InlineData("Acme", false)]
    [InlineData("acme--co", false)]
    [InlineData("-acme", false)]
    [InlineData("acme/../x", false)]
    [InlineData("evil.com", false)]
    [InlineData("acme\n", false)]
    [InlineData("", false)]
    public void BoardKeysMustMatchTheSlugFormat(string board, bool ok) =>
        Assert.Equal(ok ? null : "The board key doesn't match the Slug format.", ListResult(new(Board: board, Limit: 1)).Error);

    [Fact]
    public void BoardKeysHaveLengthLimits()
    {
        Assert.Null(ListResult(new(Board: new string('a', 64), Limit: 1)).Error);
        Assert.NotNull(ListResult(new(Board: new string('a', 65), Limit: 1)).Error);
        Assert.Null(ListResult(new(Board: "12345678901234567890", Limit: 1), d => d["board"]!["keyFormat"] = "numeric").Error);
        Assert.NotNull(ListResult(new(Board: "123456789012345678901", Limit: 1), d => d["board"]!["keyFormat"] = "numeric").Error);
        Assert.NotNull(ListResult(new(Board: "acme", Limit: 1), d => d["board"]!["keyFormat"] = "numeric").Error);
    }

    [Fact]
    public void PlaceholderValuesStayInsideOneSegment()
    {
        var definition = Compile();
        using var request = Built(definition, definition.Definition.Detail!.Request!, new(Id: "a/b?c#d%2Fzoë"));

        Assert.Equal("/v1/jobs/a%2Fb%3Fc%23d%252Fzo%C3%AB/detail", request.RequestUri!.AbsolutePath);
        Assert.Equal(5, request.RequestUri.Segments.Length);
        Assert.Equal("", request.RequestUri.Query);
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    public void DotSegmentsAreRejected(string id)
    {
        var definition = Compile();

        Assert.Equal("The URL can't contain . or .. path segments.", RequestBuilder.Build(definition, definition.Definition.Detail!.Request!, new(Id: id)).Error);
    }

    [Fact]
    public void MissingPlaceholderValuesAreErrors() =>
        Assert.Equal("No value for {board}, {limit}.", ListResult(new()).Error);

    [Theory]
    [InlineData("https://evil.example.net/{board}", "Host evil.example.net isn't in hosts.")]
    [InlineData("http://api.example.com/{board}", "The URL must be absolute https with no user info.")]
    [InlineData("https://user@api.example.com/{board}", "The URL must be absolute https with no user info.")]
    public void FinalUrlIsRechecked(string template, string error) =>
        Assert.Equal(error, RequestBuilder.Build(Compile(), new(RequestMethod.Get, template, null, null, null), new(Board: "acme")).Error);

    [Fact]
    public void UserAgentIsHonestAndCredentialsNeverAppear()
    {
        var version = typeof(RequestBuilder).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
        Assert.Equal($"JobRadar/{version} (+https://github.com/it-works-on-my-llm/job-radar)", RequestBuilder.UserAgent);
        Assert.DoesNotContain('+', version);

        var headers = new Dictionary<string, string> { ["Cookie"] = "s=1", ["Authorization"] = "Bearer x", ["X-Api-Key"] = "k", ["Accept"] = "*/*" };
        using var request = Built(Compile(), new(RequestMethod.Get, "https://api.example.com/{board}", null, headers, null), new(Board: "acme"));

        Assert.Equal(["Accept", "User-Agent"], request.Headers.Select(h => h.Key));
    }

    [Fact]
    public void UserAgentCarriesTheDevelopmentVersion() =>
        Assert.StartsWith("JobRadar/0.1.0-dev (+https://", RequestBuilder.UserAgent, StringComparison.Ordinal);

    [Fact]
    public async Task PostSendsTheBodyAsJson()
    {
        var definition = Compile(d =>
        {
            d["list"]!["request"]!["method"] = "POST";
            d["list"]!["request"]!["body"] = JsonNode.Parse("""{"board":"{board}","n":1}""");
        });
        using var request = Built(definition, definition.Definition.List!.Request!, new(Board: "acme", Limit: 1));

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("""{"board":"{board}","n":1}""", await request.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static BuildResult ListResult(PlaceholderValues values, Action<JsonNode>? tweak = null)
    {
        var definition = Compile(tweak);
        var result = RequestBuilder.Build(definition, definition.Definition.List!.Request!, values);
        result.Request?.Dispose();
        return result;
    }

    private static HttpRequestMessage Built(CompiledDefinition definition, RequestSpec spec, PlaceholderValues values)
    {
        var result = RequestBuilder.Build(definition, spec, values);
        Assert.Null(result.Error);
        return result.Request!;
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
}
