using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JobRadar.Sources.Transforms;

namespace JobRadar.Sources.Tests;

public sealed class RecordMapperTests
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
            "request": { "method": "GET", "urlTemplate": "https://api.example.com/{board}/jobs" },
            "format": "json", "records": "$.jobs", "pagination": { "style": "none" }
          },
          "fields": {
            "sourceJobId": { "path": "$.id" },
            "title": { "path": "$.title", "transforms": [{ "op": "trim" }] },
            "listingUrl": { "path": "$.url", "transforms": [{ "op": "absoluteUrl" }] },
            "applyUrl": { "path": "$.apply" },
            "location": { "path": "$.offices[*].name", "transforms": [{ "op": "join", "arg": "; " }] },
            "employmentType": { "path": "$.type", "transforms": [{ "op": "map", "map": { "FT": "Full time" } }] },
            "postedAt": { "path": "$.published", "transforms": [{ "op": "parseIsoDate" }] },
            "updatedAt": { "path": "$.updated", "transforms": [{ "op": "parseUnixSeconds" }] },
            "salaryMin": { "path": "$.pay.min" },
            "salaryMax": { "path": "$.pay.max" }
          },
          "health": { "requiredFields": ["title"], "expectNonEmpty": true }
        }
        """;

    private const string Job = """
        { "id": "a1", "title": " Engineer ", "url": "/jobs/a1", "apply": "https://apply.example.com/a1",
          "offices": [{ "name": "Austin" }, { "name": "Remote" }], "type": "FT",
          "published": "2026-12-15T09:30:00Z", "updated": 1765800000, "pay": { "min": 100000, "max": 150000.50 } }
        """;

    private static readonly TransformContext _context = new(new Uri("https://api.example.com/acme/jobs"));

    [Fact]
    public void NormalRecordMapsEveryFieldWithTypesAndProvenance()
    {
        var result = Map($$"""{ "jobs": [{{Job}}] }""");

        var posting = Assert.Single(result.Records);
        Assert.Empty(result.Skipped);
        Assert.False(result.Truncated);
        Assert.Equal(("a1", "Engineer", "https://api.example.com/jobs/a1"), (posting.SourceJobId, posting.Title, posting.ListingUrl));
        Assert.Equal(
            [
                "sourceJobId=text:a1 @$.id", "title=text:Engineer @$.title", "listingUrl=text:https://api.example.com/jobs/a1 @$.url",
                "applyUrl=text:https://apply.example.com/a1 @$.apply", "location=text:Austin; Remote @$.offices[*].name",
                "employmentType=text:Full time @$.type", "postedAt=date:2026-12-15T09:30:00Z @$.published",
                "updatedAt=date:2025-12-15T12:00:00Z @$.updated", "salaryMin=number:100000 @$.pay.min", "salaryMax=number:150000.50 @$.pay.max",
            ],
            posting.Fields.Select(f => $"{JsonNamingPolicy.CamelCase.ConvertName(f.Key.ToString())}={Show(f.Value.Value)} @{f.Value.Path}"));
        Assert.All(posting.Fields.Values, f => Assert.Empty(f.Notes));
    }

    [Fact]
    public void NumericIdBecomesTextAndBadRecordsAreSkippedWithReasons()
    {
        var result = Map("""
            { "jobs": [
              { "id": 7, "title": "A", "url": "/a" },
              { "id": "b", "url": "/b" },
              { "id": "c", "title": "C", "url": "javascript:alert(1)" },
              { "title": "  ", "url": "https://other.example.org/d" }
            ] }
            """);

        var posting = Assert.Single(result.Records);
        Assert.Equal("7", posting.SourceJobId);
        Assert.Equal(["sourceJobId converted from a number."], posting.Fields[FieldTarget.SourceJobId].Notes);
        Assert.Equal(
            [
                "1: title is missing.",
                "2: listingUrl is missing: Not an http or https URL.",
                "3: sourceJobId is missing. | title is missing.",
            ],
            result.Skipped.Select(s => $"{s.Index}: {string.Join(" | ", s.Reasons)}"));
    }

    [Fact]
    public void LaterDuplicatesOfAnIdAreSkipped()
    {
        var result = Map("""{ "jobs": [{ "id": "x", "title": "First", "url": "/1" }, { "id": "x", "title": "Second", "url": "/2" }] }""");

        Assert.Equal("First", Assert.Single(result.Records).Title);
        Assert.Equal((1, "Duplicate sourceJobId."), (Assert.Single(result.Skipped).Index, result.Skipped[0].Reasons.Single()));
    }

    [Fact]
    public void RecordsBeyondMaxRecordsAreTruncated()
    {
        var jobs = string.Join(',', Enumerable.Range(1, 5).Select(i => $$"""{ "id": "{{i}}", "title": "T", "url": "/{{i}}" }"""));

        var result = Map($$"""{ "jobs": [{{jobs}}] }""", d => d["limits"]!["maxRecords"] = 3);

        Assert.Equal(["1", "2", "3"], result.Records.Select(r => r.SourceJobId));
        Assert.True(result.Truncated);
    }

    [Fact]
    public void WrongTypesBecomeNullWithANote()
    {
        var result = Map($$"""{ "jobs": [{{Job.Replace("150000.50", "\"150k\"", StringComparison.Ordinal)}}] }""", d => d["fields"]!["postedAt"]!.AsObject().Remove("transforms"));

        var fields = Assert.Single(result.Records).Fields;
        Assert.Equal("null", Show(fields[FieldTarget.PostedAt].Value));
        Assert.Equal(["postedAt needs a date; add parseIsoDate or parseUnix*."], fields[FieldTarget.PostedAt].Notes);
        Assert.Equal("null", Show(fields[FieldTarget.SalaryMax].Value));
        Assert.Equal(["salaryMax needs a number."], fields[FieldTarget.SalaryMax].Notes);
    }

    [Fact]
    public void PathsAreReadInOrderAndJoined()
    {
        const string SplitJob = """
            { "id": "a1", "title": "T", "url": "/a1", "intro": "&lt;p&gt;Intro&lt;/p&gt;",
              "lists": [{ "content": "&lt;ul&gt;A&lt;/ul&gt;" }, { "content": "&lt;ul&gt;B&lt;/ul&gt;" }], "outro": "&lt;p&gt;End&lt;/p&gt;" }
            """;

        var result = Map($$"""{ "jobs": [{{SplitJob}}] }""", d => d["fields"]!["descriptionHtml"] = JsonNode.Parse("""
            { "paths": ["$.intro", "$.missing", "$.lists[*].content", "$.outro"], "transforms": [{ "op": "join", "arg": "\n" }, { "op": "htmlDecode" }] }
            """));

        var field = Assert.Single(result.Records).Fields[FieldTarget.DescriptionHtml];
        Assert.Equal("text:<p>Intro</p>\n<ul>A</ul>\n<ul>B</ul>\n<p>End</p>", Show(field.Value));
        Assert.Equal("$.intro, $.missing, $.lists[*].content, $.outro", field.Path);
    }

    [Theory]
    [InlineData("""{ "jobs": { "id": "one", "title": "T", "url": "/one" } }""", "one")]
    [InlineData("""{ "jobs": [{ "id": "a", "title": "T", "url": "/a" }, { "id": "b", "title": "T", "url": "/b" }] }""", "a,b")]
    [InlineData("""{ "jobs": "nope" }""", "")]
    [InlineData("""[1, 2]""", "")]
    public void RecordsRuleHandlesObjectsArraysAndJunk(string response, string ids) =>
        Assert.Equal(ids, string.Join(',', Map(response).Records.Select(r => r.SourceJobId)));

    private static MapResult Map(string response, Action<JsonNode>? tweak = null)
    {
        var node = JsonNode.Parse(Definition)!;
        tweak?.Invoke(node);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(node.ToJsonString()));
        var loaded = DefinitionLoader.Load(stream);
        Assert.Empty(loaded.Errors);
        using var doc = JsonDocument.Parse(response);
        return RecordMapper.Map(CompiledDefinition.Compile(loaded.Definition ?? throw new InvalidOperationException("No definition.")), doc.RootElement, _context);
    }

    private static string Show(Value value) => value switch
    {
        TextValue t => $"text:{t.Text}",
        NumberValue n => $"number:{n.Number.ToString(CultureInfo.InvariantCulture)}",
        DateValue d => $"date:{d.Date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}",
        _ => "null",
    };
}
