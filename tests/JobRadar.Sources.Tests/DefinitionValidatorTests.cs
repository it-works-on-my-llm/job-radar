using System.Text;
using System.Text.Json.Nodes;

namespace JobRadar.Sources.Tests;

public sealed class DefinitionValidatorTests
{
    // A made-up ATS on example.com.
    private const string Valid = """
        {
          "formatVersion": 1,
          "id": "example-ats",
          "name": "Example ATS",
          "definitionVersion": "2026.12.1",
          "minEngineVersion": "0.1.0",
          "credit": "Job data from Example ATS",
          "hosts": ["boards.example.com", "api.example.com"],
          "politeness": { "initialRps": 1, "maxRps": 2 },
          "limits": { "maxPages": 20, "maxRecords": 2000, "maxBytes": 5242880, "timeoutSeconds": 30 },
          "board": { "keyFormat": "slug" },
          "discovery": { "urlPatterns": ["https://boards.example.com/{board}"] },
          "list": {
            "request": {
              "method": "GET",
              "urlTemplate": "https://api.example.com/v1/boards/{board}/jobs",
              "query": { "offset": "{offset}", "limit": "{limit}" },
              "headers": { "Accept": "application/json" }
            },
            "format": "json",
            "records": "$.jobs",
            "pagination": { "style": "offset", "param": "offset", "pageSize": 100, "stopWhen": ["emptyPage", "maxPages"] }
          },
          "detail": {
            "request": { "method": "GET", "urlTemplate": "https://api.example.com/v1/jobs/{id}" },
            "when": "newOrChanged"
          },
          "fields": {
            "sourceJobId": { "path": "$.id", "transforms": [{ "op": "toString" }] },
            "title": { "path": "$.title", "transforms": [{ "op": "trim" }] },
            "listingUrl": { "path": "$.url", "transforms": [{ "op": "absoluteUrl" }] },
            "postedAt": { "path": "$.published", "transforms": [{ "op": "parseIsoDate" }] },
            "salaryText": { "path": "$.pay", "transforms": [{ "op": "match", "arg": "\\d+" }] }
          },
          "health": { "requiredFields": ["sourceJobId"], "expectNonEmpty": true }
        }
        """;

    [Fact]
    public void ValidDefinitionHasNoErrors()
    {
        var result = Load(_ => { });

        Assert.Empty(result.Errors);
        Assert.True(result.IsValid);
        Assert.Equal(PaginationStyle.Offset, result.Definition!.List!.Pagination!.Style);
    }

    [Theory]
    [InlineData("http URL", "/list/request/urlTemplate", "Must be an absolute https URL.")]
    [InlineData("unlisted host", "/detail/request/urlTemplate", "Host other.example.net isn't in hosts.")]
    [InlineData("unknown placeholder", "/discovery/urlPatterns/0", "Unknown placeholder {tenant}.")]
    [InlineData("cookie header", "/list/request/headers/Cookie", "Credential headers are never allowed.")]
    [InlineData("api key header", "/list/request/headers/X-Api-Key", "Credential headers are never allowed.")]
    [InlineData("other header", "/list/request/headers/User-Agent", "Only Accept, Accept-Language and Content-Type are allowed.")]
    [InlineData("pages over ceiling", "/limits/maxPages", "Must be 1 to 50.")]
    [InlineData("bytes over ceiling", "/limits/maxBytes", "Must be 1 to 20971520.")]
    [InlineData("timeout over ceiling", "/limits/timeoutSeconds", "Must be 1 to 60.")]
    [InlineData("initialRps over maxRps", "/politeness", "Needs 0 < initialRps <= maxRps <= 5.")]
    [InlineData("offset without param", "/list/pagination/param", "Required for Offset.")]
    [InlineData("cursor without nextPath", "/list/pagination/nextPath", "Required for Cursor.")]
    [InlineData("detail without id", "/detail/request/urlTemplate", "Must contain {id}.")]
    [InlineData("unknown field target", "/fields/salary", "Not a known field.")]
    [InlineData("missing title", "/fields/title", "Required.")]
    [InlineData("long match pattern", "/fields/salaryText/transforms/0/arg", "At most 200 characters.")]
    [InlineData("map without table", "/fields/title/transforms/0/map", "Required.")]
    [InlineData("unmapped health field", "/health/requiredFields/0", "Not a mapped field.")]
    [InlineData("newer engine", "/minEngineVersion", "Needs engine 9.0.0; this is 0.1.0.")]
    [InlineData("user info", "/detail/request/urlTemplate", "Must not contain user info.")]
    [InlineData("localhost", "/hosts/2", "Must be a public hostname.")]
    [InlineData("single-label host", "/hosts/2", "Must be a public hostname.")]
    [InlineData("localhost subdomain", "/hosts/2", "Must be a public hostname.")]
    [InlineData("bad records path", "/list/records", "Recursive descent (..) isn't supported. Position 1.")]
    [InlineData("bad field path", "/fields/title/path", "Filters aren't supported. Position 2.")]
    [InlineData("path and paths", "/fields/title", "Set exactly one of path and paths.")]
    [InlineData("neither path nor paths", "/fields/title", "Set exactly one of path and paths.")]
    [InlineData("empty paths", "/fields/title/paths", "Required.")]
    [InlineData("bad paths entry", "/fields/title/paths/1", "Recursive descent (..) isn't supported. Position 1.")]
    [InlineData("bad next path", "/list/pagination/nextPath", "A path must start with $. Position 0.")]
    [InlineData("backreference in match", "/fields/salaryText/transforms/0/arg", @"RegexOptions.NonBacktracking is not supported in conjunction with expressions containing: 'backreference (\ number)'.")]
    [InlineData("control characters in header", "/list/request/headers/Accept", "Header values can't contain control characters.")]
    [InlineData("formatVersion 2", "/formatVersion", "Only format version 1 is supported.")]
    public void EachRuleRejectsItsBadCase(string rule, string location, string message)
    {
        var result = Load(_breakers[rule]);

        var error = Assert.Single(result.Errors);
        Assert.Equal((location, message), (error.Location, error.Message));
    }

    [Theory]
    [InlineData("unknown property", "/list/request/cookies")]
    [InlineData("unknown transform", "/fields/title/transforms/0/op")]
    public void LoadRejectsUnknownNames(string rule, string location)
    {
        var result = Load(_breakers[rule]);

        Assert.Null(result.Definition);
        Assert.StartsWith(location, Assert.Single(result.Errors).Location, StringComparison.Ordinal);
    }

    private static readonly Dictionary<string, Action<JsonNode>> _breakers = new()
    {
        ["http URL"] = d => d["list"]!["request"]!["urlTemplate"] = "http://api.example.com/v1/boards/{board}/jobs",
        ["unlisted host"] = d => d["detail"]!["request"]!["urlTemplate"] = "https://other.example.net/jobs/{id}",
        ["unknown placeholder"] = d => d["discovery"]!["urlPatterns"]![0] = "https://boards.example.com/{tenant}",
        ["cookie header"] = d => d["list"]!["request"]!["headers"]!["Cookie"] = "session=1",
        ["api key header"] = d => d["list"]!["request"]!["headers"]!["X-Api-Key"] = "k",
        ["other header"] = d => d["list"]!["request"]!["headers"]!["User-Agent"] = "x",
        ["pages over ceiling"] = d => d["limits"]!["maxPages"] = 51,
        ["bytes over ceiling"] = d => d["limits"]!["maxBytes"] = (20 * 1024 * 1024) + 1,
        ["timeout over ceiling"] = d => d["limits"]!["timeoutSeconds"] = 61,
        ["initialRps over maxRps"] = d => d["politeness"]!["initialRps"] = 3,
        ["offset without param"] = d => d["list"]!["pagination"]!.AsObject().Remove("param"),
        ["cursor without nextPath"] = d => d["list"]!["pagination"]!["style"] = "cursor",
        ["detail without id"] = d => d["detail"]!["request"]!["urlTemplate"] = "https://api.example.com/v1/jobs",
        ["unknown field target"] = d => d["fields"]!["salary"] = new JsonObject { ["path"] = "$.pay" },
        ["missing title"] = d => d["fields"]!.AsObject().Remove("title"),
        ["long match pattern"] = d => d["fields"]!["salaryText"]!["transforms"]![0]!["arg"] = new string('a', 201),
        ["map without table"] = d => d["fields"]!["title"]!["transforms"]![0]!["op"] = "map",
        ["unmapped health field"] = d => d["health"]!["requiredFields"]![0] = "salaryMin",
        ["newer engine"] = d => d["minEngineVersion"] = "9.0.0",
        ["user info"] = d => d["detail"]!["request"]!["urlTemplate"] = "https://user:pass@api.example.com/v1/jobs/{id}",
        ["localhost"] = d => d["hosts"]!.AsArray().Add("localhost"),
        ["single-label host"] = d => d["hosts"]!.AsArray().Add("intranet"),
        ["localhost subdomain"] = d => d["hosts"]!.AsArray().Add("api.localhost"),
        ["bad records path"] = d => d["list"]!["records"] = "$..jobs",
        ["bad field path"] = d => d["fields"]!["title"]!["path"] = "$[?@.title]",
        ["path and paths"] = d => d["fields"]!["title"]!["paths"] = new JsonArray("$.title"),
        ["neither path nor paths"] = d => d["fields"]!["title"]!.AsObject().Remove("path"),
        ["empty paths"] = d => Paths(d, []),
        ["bad paths entry"] = d => Paths(d, "$.title", "$..name"),
        ["bad next path"] = d => d["list"]!["pagination"]!["nextPath"] = "next",
        ["backreference in match"] = d => d["fields"]!["salaryText"]!["transforms"]![0]!["arg"] = @"(\d)\1",
        ["control characters in header"] = d => d["list"]!["request"]!["headers"]!["Accept"] = "application/json\r\nX-A: b",
        ["formatVersion 2"] = d => d["formatVersion"] = 2,
        ["unknown property"] = d => d["list"]!["request"]!["cookies"] = "a=b",
        ["unknown transform"] = d => d["fields"]!["title"]!["transforms"]![0]!["op"] = "eval",
    };

    private static void Paths(JsonNode d, params string[] paths)
    {
        var title = d["fields"]!["title"]!.AsObject();
        title.Remove("path");
        title["paths"] = new JsonArray([.. paths.Select(p => JsonValue.Create(p))]);
    }

    private static DefinitionLoadResult Load(Action<JsonNode> breaker)
    {
        var node = JsonNode.Parse(Valid)!;
        breaker(node);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(node.ToJsonString()));
        return DefinitionLoader.Load(stream);
    }
}
