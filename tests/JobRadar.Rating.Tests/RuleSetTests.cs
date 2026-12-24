using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JobRadar.Rating;

namespace JobRadar.Rating.Tests;

public sealed class RuleSetTests
{
    // Synthetic and complete: both knock-out types, all five factor types and all five value functions. 40+20+20+15+5 = 100.
    internal const string Valid = """
        { "schemaVersion": 1, "name": "Test rules", "threshold": 60,
          "concepts": [{ "id": "backend", "terms": ["backend", "server side", "c#"] }, { "id": "crypto", "terms": ["blockchain"] }],
          "knockouts": [
            { "type": "companyList", "id": "blocked", "companies": ["Example Corp"], "reason": "Not interested" },
            { "type": "textConcept", "id": "no-crypto", "concept": "crypto", "fields": ["title", "description"], "reason": "Crypto" }],
          "factors": [
            { "type": "textConcepts", "id": "skills", "maxPoints": 40, "concepts": ["backend"], "fieldWeights": { "title": 2, "description": 1 },
              "value": { "fn": "saturation", "k": 2 }, "missing": { "policy": "neutral" } },
            { "type": "workMode", "id": "mode", "maxPoints": 20, "value": { "fn": "table", "values": { "remote": 1, "hybrid": 0.6, "onsite": 0.2 }, "default": 0.5 },
              "missing": { "policy": "neutral", "value": 0.5 } },
            { "type": "salary", "id": "pay", "maxPoints": 20, "currency": "USD", "bound": "max",
              "value": { "fn": "piecewiseLinear", "points": [[80000, 0], [150000, 1]] }, "missing": { "policy": "penalize" } },
            { "type": "age", "id": "fresh", "maxPoints": 15, "value": { "fn": "decay", "shape": "exp", "origin": 0, "offset": 24, "scale": 72, "decay": 0.5 },
              "missing": { "policy": "neutral" } },
            { "type": "companyList", "id": "favorites", "maxPoints": 5, "companies": ["Acme"], "value": { "fn": "boolean" },
              "missing": { "policy": "neutral", "value": 0 } }] }
        """;

    [Fact]
    public void ACompleteDocumentLoadsAndValidates()
    {
        var rules = RuleSet.Load(Bytes(Valid));
        Assert.Empty(RuleSet.Validate(rules));
        Assert.Equal(["blocked", "no-crypto"], rules.Knockouts!.Select(k => k!.Id));
        Assert.Collection(
            rules.Factors!,
            f => Assert.IsType<SaturationFunction>(Assert.IsType<TextConceptsFactor>(f).Value),
            f => Assert.Equal(0.6, Assert.IsType<TableFunction>(Assert.IsType<WorkModeFactor>(f).Value).Values!["hybrid"]),
            f => Assert.Equal(SalaryBound.Max, Assert.IsType<SalaryFactor>(f).Bound),
            f => Assert.Equal(DecayShape.Exp, Assert.IsType<DecayFunction>(Assert.IsType<AgeFactor>(f).Value).Shape),
            f => Assert.IsType<BooleanFunction>(Assert.IsType<CompanyListFactor>(f).Value));
    }

    public static TheoryData<string, string, string> Invalid => new()
    {
        { "/schemaVersion", "2", "/schemaVersion" },
        { "/name", "null", "/name" },
        { "/threshold", "101", "/threshold" },
        { "/threshold", "-1", "/threshold" },
        { "/factors/0/id", "\"blocked\"", "/factors/0/id" },
        { "/factors/1/id", "\"skills\"", "/factors/1/id" },
        { "/concepts/1/id", "\"backend\"", "/concepts/1/id" },
        { "/factors/0/concepts/0", "\"nope\"", "/factors/0/concepts/0" },
        { "/knockouts/1/concept", "\"nope\"", "/knockouts/1/concept" },
        { "/factors", Repeat(65, i => $$"""{ "type": "age", "id": "f{{i}}", "maxPoints": 1, "value": { "fn": "decay", "shape": "linear", "origin": 0, "offset": 0, "scale": 1, "decay": 0.5 }, "missing": { "policy": "penalize" } }"""), "/factors" },
        { "/knockouts", Repeat(33, i => $$"""{ "type": "companyList", "id": "k{{i}}", "companies": ["A"], "reason": "r" }"""), "/knockouts" },
        { "/concepts", Repeat(201, i => $$"""{ "id": "c{{i}}", "terms": ["t"] }"""), "/concepts" },
        { "/concepts/0/terms", Repeat(51, i => $"\"t{i}\""), "/concepts/0/terms" },
        { "/concepts/0/terms/0", "\"one two three four five six seven eight nine\"", "/concepts/0/terms/0" },
        { "/concepts/0/terms/0", "\" \"", "/concepts/0/terms/0" },
        { "/concepts/0/terms", "[]", "/concepts/0/terms" },
        { "/factors/4/maxPoints", "6", "/factors" },
        { "/factors/4/maxPoints", "0", "/factors/4/maxPoints" },
        { "/factors/0/value", """{ "fn": "boolean" }""", "/factors/0/value" },
        { "/factors/2/value", """{ "fn": "decay", "shape": "exp", "origin": 0, "offset": 0, "scale": 1, "decay": 0.5 }""", "/factors/2/value" },
        { "/factors/4/value", """{ "fn": "saturation", "k": 1 }""", "/factors/4/value" },
        { "/factors/2/value/points", "[[1, 0]]", "/factors/2/value/points" },
        { "/factors/2/value/points", Repeat(33, i => $"[{i}, 0]"), "/factors/2/value/points" },
        { "/factors/2/value/points", "[[150000, 0], [80000, 1]]", "/factors/2/value/points/1" },
        { "/factors/2/value/points", "[[80000, 0], [80000, 1]]", "/factors/2/value/points/1" },
        { "/factors/2/value/points/1", "[150000, 1.5]", "/factors/2/value/points/1" },
        { "/factors/2/value/points/0", "[80000]", "/factors/2/value/points/0" },
        { "/factors/3/value/scale", "0", "/factors/3/value/scale" },
        { "/knockouts/0", """{ "type": "titleMatch", "id": "t", "atLeast": "none", "reason": "r" }""", "/knockouts/0/atLeast" },
        { "/knockouts/0", """{ "type": "titleMatch", "id": "t", "reason": "r" }""", "/knockouts/0/atLeast" },
        { "/knockouts/0", """{ "type": "levelRange", "id": "l", "stepsAbove": -1, "stepsBelow": 0, "reason": "r" }""", "/knockouts/0/stepsAbove" },
        { "/knockouts/0", """{ "type": "levelRange", "id": "l", "stepsAbove": 7, "stepsBelow": 8, "reason": "r" }""", "/knockouts/0/stepsBelow" },
        { "/knockouts/0", """{ "type": "places", "id": "p" }""", "/knockouts/0/reason" },
        { "/factors/4", """{ "type": "titleMatch", "id": "t", "maxPoints": 5, "value": { "fn": "boolean" }, "missing": { "policy": "neutral" } }""", "/factors/4/value" },
        { "/factors/4", """{ "type": "titleMatch", "id": "t", "maxPoints": 5, "value": { "fn": "table", "values": { "good": 1 }, "default": 0 }, "missing": { "policy": "neutral" } }""", "/factors/4/value/values/good" },
        { "/factors/4", """{ "type": "wantedWorkMode", "id": "w", "maxPoints": 5, "value": { "fn": "table", "values": { "remote": 1 }, "default": 0 }, "missing": { "policy": "neutral" } }""", "/factors/4/value/values/remote" },
        { "/factors/4", """{ "type": "levelFit", "id": "l", "maxPoints": 5, "value": { "fn": "saturation", "k": 1 }, "missing": { "policy": "neutral" } }""", "/factors/4/value" },
        { "/factors/4", """{ "type": "payAgainstMinimum", "id": "p", "maxPoints": 5, "value": { "fn": "piecewiseLinear", "points": [[0, 0], [1, 1]] }, "missing": { "policy": "neutral" } }""", "/factors/4/bound" },
        { "/factors/3/value/offset", "-1", "/factors/3/value/offset" },
        { "/factors/3/value/decay", "1", "/factors/3/value/decay" },
        { "/factors/3/value/decay", "0", "/factors/3/value/decay" },
        { "/factors/1/value/values/remote", "1.5", "/factors/1/value/values/remote" },
        { "/factors/1/value/values/office", "1", "/factors/1/value/values/office" },
        { "/factors/1/value/default", "-0.1", "/factors/1/value/default" },
        { "/factors/0/value/k", "0", "/factors/0/value/k" },
        { "/factors/1/missing/value", "2", "/factors/1/missing/value" },
        { "/factors/2/missing/value", "0.5", "/factors/2/missing/value" },
        { "/factors/0/missing", "null", "/factors/0/missing" },
        { "/factors/2/currency", "\"usd\"", "/factors/2/currency" },
        { "/factors/2/currency", "\"US\"", "/factors/2/currency" },
        { "/knockouts/1/fields", "[]", "/knockouts/1/fields" },
        { "/knockouts/1/fields", """["title", "title"]""", "/knockouts/1/fields" },
        { "/factors/0/fieldWeights/title", "-1", "/factors/0/fieldWeights/title" },
        { "/factors/0/fieldWeights", """{ "title": 0, "description": 0 }""", "/factors/0/fieldWeights" },
        { "/knockouts/0/companies", "[]", "/knockouts/0/companies" },
        { "/factors/4/companies/0", "\" \"", "/factors/4/companies/0" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void EachRuleReportsItsLocation(string path, string json, string location)
    {
        var exception = Assert.Throws<InvalidDataException>(() => RuleSet.Load(Bytes(With(path, json))));
        Assert.Contains($"{location}: ", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/factors/0/extra", "1", "extra")]
    [InlineData("/factors/0/type", "\"location\"", "/factors/0/type: \"location\" isn't a factor type this version knows; the rule set needs a newer Job Radar.")]
    [InlineData("/knockouts/0/type", "\"titleRegex\"", "/knockouts/0/type: \"titleRegex\" isn't a knock-out type this version knows; the rule set needs a newer Job Radar.")]
    [InlineData("/factors/3/value/fn", "\"logistic\"", "/factors/3/value/fn: \"logistic\" isn't a value function this version knows; the rule set needs a newer Job Radar.")]
    [InlineData("/factors/2/bound", "1", "bound")]
    [InlineData("/knockouts/1/fields/0", "0", "fields")]
    public void LoadingRejects(string path, string json, string message)
    {
        var exception = Assert.Throws<InvalidDataException>(() => RuleSet.Load(Bytes(With(path, json))));
        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EachProblemIsItsOwnErrorAndLoadsMessageJoinsThem()
    {
        var root = JsonNode.Parse(With("/threshold", "101"))!;
        root["name"] = "";
        root["factors"]![2]!["currency"] = "usd";
        var json = Bytes(root.ToJsonString());

        Assert.False(RuleSet.TryLoad(json, out var document, out var errors));
        Assert.Null(document);
        Assert.Equal(
            ["/name: is missing.", "/threshold: must be from 0 to 100.", "/factors/2/currency: must be a 3-letter uppercase currency code such as USD."], errors);
        Assert.Equal(
            "The rule set isn't valid: /name: is missing. /threshold: must be from 0 to 100. /factors/2/currency: must be a 3-letter uppercase currency code such as USD.",
            Assert.Throws<InvalidDataException>(() => RuleSet.Load(json)).Message);
        Assert.True(RuleSet.TryLoad(Bytes(Valid), out document, out errors));
        Assert.Equal(("Test rules", 0), (document.Name, errors.Count));
    }

    [Fact]
    public void ADocumentThatDoesNotParseHasTheParsersErrorAndLoadKeepsItAsTheCause()
    {
        Assert.False(RuleSet.TryLoad(Bytes("{ nope"), out _, out var errors));

        var exception = Assert.Throws<InvalidDataException>(() => RuleSet.Load(Bytes("{ nope")));
        var cause = Assert.IsAssignableFrom<JsonException>(exception.InnerException);
        Assert.Equal((cause.Message, $"The rule set isn't valid: {cause.Message}"), (Assert.Single(errors), exception.Message));
        Assert.False(RuleSet.TryLoad(Bytes("null"), out _, out errors));
        Assert.Equal(["The rule set is empty."], errors);
    }

    [Fact]
    public void ADocumentOverOneMegabyteIsRejectedBeforeParsing()
    {
        Assert.True(RuleSet.TryLoad(Bytes(Valid.PadRight(1024 * 1024)), out _, out _));

        // Not JSON, so a parser's error here would mean it was parsed first.
        Assert.False(RuleSet.TryLoad(Bytes(new string('x', (1024 * 1024) + 1)), out _, out var errors));
        Assert.Equal(["The rule set is larger than 1 MB."], errors);
    }

    [Theory]
    [InlineData("""{ "note": { "threshold": 1 }, "threshold" : 60.0 , "name": "\u00e9 é" }""", 72.5, """{ "note": { "threshold": 1 }, "threshold" : 72.5 , "name": "\u00e9 é" }""")]
    [InlineData("""{"threshold":1,"threshold":2}""", 3, """{"threshold":1,"threshold":3}""")]
    public void OnlyTheThresholdsValueIsReplaced(string json, double threshold, string expected) =>
        Assert.Equal(expected, RuleSet.WithThreshold(json, threshold));

    [Fact]
    public void TheDiscriminatorNeedNotComeFirst()
    {
        var root = JsonNode.Parse(Valid)!;
        foreach (var item in root["knockouts"]!.AsArray().Concat(root["factors"]!.AsArray()))
        {
            MoveLast(item!.AsObject(), "type");
            MoveLast(item["value"]?.AsObject(), "fn");
        }

        var rules = RuleSet.Load(Bytes(root.ToJsonString()));
        Assert.Equal(5, rules.Factors!.Count);
        Assert.StartsWith("{\"schemaVersion\"", root.ToJsonString(), StringComparison.Ordinal);
        Assert.EndsWith("\"type\":\"companyList\"}]}", root.ToJsonString(), StringComparison.Ordinal);
    }

    private static void MoveLast(JsonObject? item, string key)
    {
        if (item?[key] is { } value)
        {
            item.Remove(key);
            item[key] = value;
        }
    }

    private static string Repeat(int count, Func<int, string> item) => $"[{string.Join(", ", Enumerable.Range(0, count).Select(item))}]";

    // The valid document with the member at a JSON Pointer replaced (or added) by a JSON value.
    private static string With(string path, string json)
    {
        var root = JsonNode.Parse(Valid)!;
        var segments = path.Split('/')[1..];
        var parent = segments[..^1].Aggregate(root, (node, segment) => node is JsonArray array ? array[int.Parse(segment, CultureInfo.InvariantCulture)]! : node[segment]!);
        var value = JsonNode.Parse(json);
        if (parent is JsonArray items)
        {
            items[int.Parse(segments[^1], CultureInfo.InvariantCulture)] = value;
        }
        else
        {
            parent[segments[^1]] = value;
        }

        return root.ToJsonString();
    }

    private static byte[] Bytes(string json) => Encoding.UTF8.GetBytes(json);
}
