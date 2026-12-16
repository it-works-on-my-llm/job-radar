using System.Text.Json;

namespace JobRadar.Sources.Tests;

public sealed class JsonPathTests
{
    private const string Doc = """
        {
          "jobs": [
            { "id": 1, "title": "A", "tags": ["x", "y"] },
            { "id": 2, "title": "B", "tags": [] }
          ],
          "meta": { "a.b": "dotted", "it's": "quoted", "back\\slash": "escaped", "with space": "spaced", "zoë": "unicode", "next-page": "n" },
          "teams": { "red": { "lead": "R" }, "blue": { "lead": "U" } },
          "one": { "id": 9 }
        }
        """;

    [Theory]
    [InlineData("$", "[{...}]")]
    [InlineData("$.jobs[0].title", """["A"]""")]
    [InlineData("$['jobs'][1]['id']", "[2]")]
    [InlineData("$.jobs[*].id", "[1,2]")]
    [InlineData("$.jobs[*].tags[*]", """["x","y"]""")]
    [InlineData("$.teams[*].lead", """["R","U"]""")]
    [InlineData("$.meta['a.b']", """["dotted"]""")]
    [InlineData(@"$.meta['it\'s']", """["quoted"]""")]
    [InlineData(@"$.meta['back\\slash']", """["escaped"]""")]
    [InlineData("$.meta['with space']", """["spaced"]""")]
    [InlineData("$.meta.zoë", """["unicode"]""")]
    [InlineData("$.meta['zoë']", """["unicode"]""")]
    [InlineData("$.meta.next-page", """["n"]""")]
    [InlineData("$.jobs[0].tags[0]", """["x"]""")]
    public void SupportedFormsSelectInDocumentOrder(string path, string expected) =>
        Assert.Equal(expected, Show(Eval(path, Doc)));

    [Theory]
    [InlineData("$.missing")]
    [InlineData("$.jobs[2]")]
    [InlineData("$.jobs.title")]
    [InlineData("$.one[0]")]
    [InlineData("$.one.id.deeper")]
    [InlineData("$.jobs[1].tags[*]")]
    [InlineData("$.jobs[0].title[*]")]
    public void MissingOrMismatchedGivesNoNodes(string path) => Assert.Empty(Eval(path, Doc));

    [Theory]
    [InlineData("", 0, "A path must start with $.")]
    [InlineData("jobs", 0, "A path must start with $.")]
    [InlineData("$..id", 1, "Recursive descent (..) isn't supported.")]
    [InlineData("$.jobs[?@.id]", 7, "Filters aren't supported.")]
    [InlineData("$.jobs[0:2]", 8, "Slices aren't supported.")]
    [InlineData("$.jobs[:2]", 7, "Slices aren't supported.")]
    [InlineData("$.jobs[-1]", 7, "Negative indexes aren't supported.")]
    [InlineData("$.jobs[0,1]", 8, "Unions aren't supported.")]
    [InlineData("$['a','b']", 5, "Unions aren't supported.")]
    [InlineData("$[\"jobs\"]", 2, "Use single quotes for names.")]
    [InlineData("$.jobs [0]", 6, "Whitespace isn't allowed.")]
    [InlineData("$[ 0]", 2, "Whitespace isn't allowed.")]
    [InlineData("$.", 2, "Expected a member name after '.'.")]
    [InlineData("$.*", 2, "Expected a member name after '.'.")]
    [InlineData("$['']", 2, "Names can't be empty.")]
    [InlineData("$[]", 2, "Expected a name, index or * inside [ ].")]
    [InlineData("$.1st", 2, "A name after '.' can't start with a digit; use ['name'].")]
    [InlineData("$[01]", 2, "Indexes can't have leading zeros.")]
    [InlineData("$[99999999999]", 2, "Index is too large.")]
    [InlineData(@"$['a\n']", 4, @"Only \' and \\ escapes are allowed.")]
    [InlineData("$['abc", 1, "Unterminated name.")]
    [InlineData("$[0", 3, "Unclosed '['.")]
    [InlineData("$x", 1, "Expected '.' or '['.")]
    public void RejectedFormsReportTheirPosition(string path, int position, string message)
    {
        Assert.False(JsonPath.TryParse(path, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal((position, message), (error!.Position, error.Message));
    }

    [Fact]
    public void LengthAndSegmentCapsAreEnforced()
    {
        Assert.True(JsonPath.TryParse("$" + string.Concat(Enumerable.Repeat("[0]", 32)), out _, out _));
        Assert.False(JsonPath.TryParse("$" + string.Concat(Enumerable.Repeat("[0]", 33)), out _, out var segments));
        Assert.Equal((97, "Paths have at most 32 segments."), (segments!.Position, segments.Message));

        Assert.True(JsonPath.TryParse("$." + new string('a', 254), out _, out _));
        Assert.False(JsonPath.TryParse("$." + new string('a', 255), out _, out var length));
        Assert.Equal((256, "Paths are at most 256 characters."), (length!.Position, length.Message));
    }

    [Theory]
    [InlineData("$.jobs", "[1,2]")]
    [InlineData("$.one", "[9]")]
    [InlineData("$.jobs[*]", "[1,2]")]
    [InlineData("$.teams[*]", "[null,null]")]
    [InlineData("$.missing", "[]")]
    public void RecordsRuleUnwrapsASingleArray(string path, string expectedIds)
    {
        using var doc = JsonDocument.Parse(Doc);
        Assert.True(JsonPath.TryParse(path, out var records, out _));
        Assert.True(JsonPath.TryParse("$.id", out var id, out _));

        var ids = records!.Records(doc.RootElement).Select(r => id!.Evaluate(r) is [var v] ? v.GetRawText() : "null");

        Assert.Equal(expectedIds, $"[{string.Join(',', ids)}]");
    }

    [Fact]
    public void RecordsRuleKeepsNestedArraysWhenSeveralNodesMatch()
    {
        using var doc = JsonDocument.Parse("""{ "pages": [[1, 2], [3]] }""");
        Assert.True(JsonPath.TryParse("$.pages[*]", out var path, out _));

        Assert.Equal("[[1, 2],[3]]", Show(path!.Records(doc.RootElement)));
    }

    private static IReadOnlyList<JsonElement> Eval(string path, string json)
    {
        Assert.True(JsonPath.TryParse(path, out var parsed, out var error), error?.Message);
        return parsed!.Evaluate(JsonDocument.Parse(json).RootElement);
    }

    private static string Show(IReadOnlyList<JsonElement> nodes) =>
        $"[{string.Join(',', nodes.Select(n => n.ValueKind == JsonValueKind.Object ? "{...}" : n.GetRawText()))}]";
}
