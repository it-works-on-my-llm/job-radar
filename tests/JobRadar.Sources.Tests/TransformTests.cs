using System.Globalization;
using System.Text.Json;
using JobRadar.Sources.Transforms;

namespace JobRadar.Sources.Tests;

public sealed class TransformTests
{
    private static readonly TransformContext _context = new(new Uri("https://jobs.example.com/board/list"));

    [Theory]
    [InlineData("$.none", "null")]
    [InlineData("$.text", "text:a")]
    [InlineData("$.int", "number:42")]
    [InlineData("$.huge", "text:1e400")]
    [InlineData("$.yes", "bool:True")]
    [InlineData("$.no", "bool:False")]
    [InlineData("$.nil", "null")]
    [InlineData("$.obj", "null")]
    [InlineData("$.arr", "null")]
    [InlineData("$.many[*]", "[text:x,number:1.5,null,bool:True]")]
    public void InitialValueFollowsTheJsonKind(string path, string expected)
    {
        using var doc = JsonDocument.Parse("""
            { "text": "a", "int": 42, "huge": 1e400, "yes": true, "no": false, "nil": null,
              "obj": {}, "arr": [1], "many": ["x", 1.5, null, true] }
            """);
        Assert.True(JsonPath.TryParse(path, out var parsed, out _));

        var (value, note) = Value.FromNodes(parsed is null ? [] : parsed.Evaluate(doc.RootElement));

        Assert.Equal(expected, Show(value));
        Assert.Equal(path is "$.obj" or "$.arr", note is not null);
    }

    [Fact]
    public void TextAndListSteps()
    {
        Assert.Equal("text:12.50", Run(new NumberValue(12.50m), T(TransformName.ToText)));
        Assert.Equal("text:true", Run(new BoolValue(true), T(TransformName.ToText)));
        Assert.Equal("text:2026-12-15T04:00:00.0000000+00:00", Run(new DateValue(new(2026, 12, 15, 4, 0, 0, TimeSpan.Zero)), T(TransformName.ToText)));
        Assert.Equal("text:a b", Run(new TextValue(" \t a b  \n"), T(TransformName.Trim)));
        Assert.Equal("text:straße", Run(new TextValue("STRAßE"), T(TransformName.Lower)));
        Assert.Equal("null", Run(new NumberValue(1), T(TransformName.Trim)));
        Assert.Equal("text:x", Run(List(new TextValue("x"), new TextValue("y")), T(TransformName.First)));
        Assert.Equal("null", Run(List(), T(TransformName.First)));
        Assert.Equal("text:s", Run(new TextValue("s"), T(TransformName.First)));
        Assert.Equal("text:a, 2", Run(List(new TextValue("a"), Value.Null, new NumberValue(2)), T(TransformName.Join, ", ")));
        Assert.Equal("null", Run(List(new BoolValue(true)), T(TransformName.Join, ", ")));
        Assert.Equal("text:Full time", Run(new TextValue("FT"), Map()));
        Assert.Equal("text:ft", Run(new TextValue("ft"), Map()));
        Assert.Equal("number:3", Run(new NumberValue(3), Map()));
        Assert.Equal("text:REQ-7", Run(new TextValue("7"), T(TransformName.Prefix, "REQ-")));
    }

    [Theory]
    [InlineData("&lt;p&gt;Fish &amp;amp; chips&lt;/p&gt;", "text:<p>Fish &amp; chips</p>")]
    [InlineData("&amp;lt;", "text:&lt;")]
    [InlineData("Fish & chips < 5", "text:Fish & chips < 5")]
    public void HtmlDecodeDecodesOnce(string input, string expected) =>
        Assert.Equal(expected, Run(new TextValue(input), T(TransformName.HtmlDecode)));

    [Fact]
    public void HtmlDecodeOfNonTextIsNullWithANote()
    {
        var output = TransformPipeline.Compile([T(TransformName.HtmlDecode)]).Run(new NumberValue(1), _context);

        Assert.Equal("null", Show(output.Value));
        Assert.Equal(["htmlDecode expects text."], output.Notes);
    }

    [Fact]
    public void NullPassesThroughAndProblemsBecomeNotes()
    {
        var output = TransformPipeline.Compile([T(TransformName.ParseIsoDate), T(TransformName.ToText), T(TransformName.Prefix, "x")])
            .Run(new TextValue("soon"), _context);

        Assert.Equal("null", Show(output.Value));
        Assert.Equal(["Not an ISO 8601 date."], output.Notes);
        Assert.Equal("null", Run(Value.Null, T(TransformName.ToText), T(TransformName.Prefix, "x")));
    }

    [Theory]
    [InlineData("2026-12-15", "2026-12-15T00:00:00.0000000+00:00")]
    [InlineData("2026-12-15T09:30:00Z", "2026-12-15T09:30:00.0000000+00:00")]
    [InlineData("2026-12-15T09:30:00.123+05:30", "2026-12-15T04:00:00.1230000+00:00")]
    [InlineData("2026-12-15T09:30:00-06:00", "2026-12-15T15:30:00.0000000+00:00")]
    [InlineData("12/15/2026", "null")]
    [InlineData("2026-02-30", "null")]
    [InlineData("2026-12-15T09:30:00", "null")]
    [InlineData("15 Dec 2026", "null")]
    [InlineData(" 2026-12-15", "null")]
    public void IsoDatesAreStrictAndUtc(string input, string expected) =>
        Assert.Equal(expected == "null" ? "null" : $"date:{expected}", Run(new TextValue(input), T(TransformName.ParseIsoDate)));

    [Fact]
    public void UnixDatesStayWithin1970To2100()
    {
        Assert.Equal("date:1970-01-01T00:00:00.0000000+00:00", Run(new NumberValue(0), T(TransformName.ParseUnixSeconds)));
        Assert.Equal("date:2025-12-15T12:00:00.0000000+00:00", Run(new NumberValue(1_765_800_000), T(TransformName.ParseUnixSeconds)));
        Assert.Equal("date:2025-12-15T12:00:00.0000000+00:00", Run(new TextValue("1765800000"), T(TransformName.ParseUnixSeconds)));
        Assert.Equal("date:2025-12-15T12:00:00.1230000+00:00", Run(new NumberValue(1_765_800_000_123), T(TransformName.ParseUnixMillis)));
        Assert.Equal("date:2100-12-31T23:59:59.0000000+00:00", Run(new NumberValue(4_133_980_799), T(TransformName.ParseUnixSeconds)));
        Assert.Equal("null", Run(new NumberValue(4_133_980_800), T(TransformName.ParseUnixSeconds)));
        Assert.Equal("null", Run(new NumberValue(-1), T(TransformName.ParseUnixSeconds)));
        Assert.Equal("null", Run(new NumberValue(4_133_980_800_000), T(TransformName.ParseUnixMillis)));
        Assert.Equal("null", Run(new NumberValue(decimal.MaxValue), T(TransformName.ParseUnixSeconds)));
        Assert.Equal("null", Run(new TextValue("soon"), T(TransformName.ParseUnixSeconds)));
    }

    [Theory]
    [InlineData("/jobs/7", "text:https://jobs.example.com/jobs/7")]
    [InlineData("7?ref=a", "text:https://jobs.example.com/board/7?ref=a")]
    [InlineData("//cdn.example.com/x", "text:https://cdn.example.com/x")]
    [InlineData("http://other.example.org/", "text:http://other.example.org/")]
    [InlineData("javascript:alert(1)", "null")]
    [InlineData("JavaScript:alert(1)", "null")]
    [InlineData("data:text/html,hi", "null")]
    [InlineData("mailto:a@example.com", "null")]
    public void AbsoluteUrlsAreHttpOnly(string input, string expected) =>
        Assert.Equal(expected, Run(new TextValue(input), T(TransformName.AbsoluteUrl)));

    [Fact]
    public void MatchReturnsGroupOneOrTheWholeMatch()
    {
        Assert.Equal("text:120000", Run(new TextValue("Pay: $120000 a year"), T(TransformName.Match, @"\$(\d+)")));
        Assert.Equal("text:$120000", Run(new TextValue("Pay: $120000 a year"), T(TransformName.Match, @"\$\d+")));
        Assert.Equal("null", Run(new TextValue("Pay: competitive"), T(TransformName.Match, @"\$(\d+)")));
        Assert.Equal("null", Run(new TextValue(new string('a', 65_536) + "MARK"), T(TransformName.Match, "MARK")));
        Assert.Equal("text:MARK", Run(new TextValue(new string('a', 65_532) + "MARK" + new string('a', 4_464)), T(TransformName.Match, "MARK")));
    }

    [Fact]
    public void StepsChain() =>
        Assert.Equal("text:senior engineer", Run(new TextValue("Title:  Senior Engineer  | Remote"), T(TransformName.Match, @"Title:([^|]+)"), T(TransformName.Trim), T(TransformName.Lower)));

    private static Transform T(TransformName op, string? arg = null) => new(op, arg, null);

    private static Transform Map() => new(TransformName.Map, null, new Dictionary<string, string> { ["FT"] = "Full time" });

    private static ListValue List(params Value[] items) => new([.. items]);

    private static string Run(Value input, params Transform[] steps) => Show(TransformPipeline.Compile(steps).Run(input, _context).Value);

    private static string Show(Value value) => value switch
    {
        TextValue t => $"text:{t.Text}",
        NumberValue n => $"number:{n.Number.ToString(CultureInfo.InvariantCulture)}",
        BoolValue b => $"bool:{b.Bool}",
        DateValue d => $"date:{d.Date.ToString("O", CultureInfo.InvariantCulture)}",
        ListValue l => $"[{string.Join(',', l.Items.Select(Show))}]",
        _ => "null",
    };
}
