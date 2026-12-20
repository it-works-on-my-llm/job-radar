using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using JobRadar.Rating;

namespace JobRadar.Rating.Tests;

public sealed class RuleSetTests
{
    // Synthetic and complete: both knock-out types, all five factor types and all five value functions. 40+20+20+15+5 = 100.
    private const string Valid = """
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
    public void ACompleteDocumentLoads()
    {
        var rules = RuleSet.Load(Bytes(Valid));
        Assert.Equal(["blocked", "no-crypto"], rules.Knockouts!.Select(k => k!.Id));
        Assert.Collection(
            rules.Factors!,
            f => Assert.IsType<SaturationFunction>(Assert.IsType<TextConceptsFactor>(f).Value),
            f => Assert.Equal(0.6, Assert.IsType<TableFunction>(Assert.IsType<WorkModeFactor>(f).Value).Values!["hybrid"]),
            f => Assert.Equal(SalaryBound.Max, Assert.IsType<SalaryFactor>(f).Bound),
            f => Assert.Equal(DecayShape.Exp, Assert.IsType<DecayFunction>(Assert.IsType<AgeFactor>(f).Value).Shape),
            f => Assert.IsType<BooleanFunction>(Assert.IsType<CompanyListFactor>(f).Value));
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
