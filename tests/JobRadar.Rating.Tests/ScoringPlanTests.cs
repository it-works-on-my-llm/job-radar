using System.Collections.Frozen;
using System.Text;
using JobRadar.Rating;

namespace JobRadar.Rating.Tests;

public sealed class ScoringPlanTests
{
    [Fact]
    public void CompileRefusesAnInvalidDocument()
    {
        var valid = RuleSet.Load(Encoding.UTF8.GetBytes(RuleSetTests.Valid));
        var exception = Assert.Throws<InvalidDataException>(() => ScoringPlan.Compile(valid with { Threshold = 101 }));
        Assert.Contains("/threshold: ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CompilesEveryFactorAndCompanyList()
    {
        var plan = ScoringPlan.Compile(RuleSet.Load(Encoding.UTF8.GetBytes(RuleSetTests.Valid)));
        Assert.Equal([typeof(SaturationEvaluator), typeof(TableEvaluator), typeof(PiecewiseLinearEvaluator), typeof(DecayEvaluator), typeof(BooleanEvaluator)],
            plan.Factors.Select(f => f.Value.GetType()));
        Assert.Equal(["example corp"], plan.Knockouts[0].Companies);
        Assert.Empty(plan.Knockouts[1].Companies);
        Assert.Equal(["acme"], plan.Factors[4].Companies);
        Assert.Equal(["server", "side"], Assert.Single(plan.Matcher.Index["server"]).Tokens);
        Assert.Equal(60, plan.Threshold);
    }

    [Fact]
    public void MatchesASymbolTermAtItsPosition() =>
        Assert.Equal([new ConceptMatch("net", "c#", TextField.Title, 7, 2)], Match("Senior C# Developer", TextField.Title, new Concept("net", ["c#", ".net"])));

    [Theory]
    [InlineData("JavaScript Developer", "java")]
    [InlineData("Machine Learnings", "machine learning")]
    [InlineData("machine, learning", "machine learning")]
    public void MatchesWholeTokensOnly(string text, string term) => Assert.Empty(Match(text, TextField.Title, new Concept("c", [term])));

    [Fact]
    public void TakesTheLongestTermOnce() =>
        Assert.Equal(
            [new ConceptMatch("ml", "machine learning engineer", TextField.Title, 0, 25)],
            Match("Machine Learning Engineer", TextField.Title, new Concept("ml", ["machine learning", "machine learning engineer"])));

    [Fact]
    public void FindsEveryOccurrence() =>
        Assert.Equal(
            [7, 25],
            Match("We use machine learning. Machine learning is fun.", TextField.Description, new Concept("ml", ["machine learning"])).Select(m => m.Start));

    [Fact]
    public void PointsAtTheOriginalTextAfterLigaturesAndAccents()
    {
        Assert.Equal([new ConceptMatch("cafe", "cafe", TextField.Title, 0, 4)], Match("Café", TextField.Title, new Concept("cafe", ["cafe"])));

        // "ﬃ" is one character that normalizes to three, and "e" + U+0301 two that normalize to one.
        var matches = Match("O\uFB03ce Cafe\u0301 C#", TextField.Description, new Concept("cafe", ["cafe"]), new Concept("net", ["c#"]));
        Assert.Equal([new ConceptMatch("cafe", "cafe", TextField.Description, 5, 5), new ConceptMatch("net", "c#", TextField.Description, 11, 2)], matches);
    }

    [Fact]
    public void CompanyKeysIgnoreCaseAndPunctuation()
    {
        Assert.Equal("acme inc", ScoringPlan.CompanyKey("Acme, Inc."));
        Assert.Equal(ScoringPlan.CompanyKey("Acme, Inc."), ScoringPlan.CompanyKey("ACME Inc"));
    }

    [Theory]
    [InlineData(50000, 0)]
    [InlineData(115000, 0.5)]
    [InlineData(200000, 1)]
    public void PiecewiseLinearIsFlatPastItsEnds(double x, double expected) =>
        Assert.Equal(expected, new PiecewiseLinearEvaluator([(80000, 0), (150000, 1)]).Evaluate(x), 1e-12);

    [Theory]
    [InlineData(DecayShape.Exp, 3, 1)]
    [InlineData(DecayShape.Exp, 54, 0.5)]
    [InlineData(DecayShape.Exp, 102, 0.25)]
    [InlineData(DecayShape.Gauss, 3, 1)]
    [InlineData(DecayShape.Gauss, 54, 0.5)]
    [InlineData(DecayShape.Gauss, 102, 0.0625)]
    [InlineData(DecayShape.Linear, 3, 1)]
    [InlineData(DecayShape.Linear, 54, 0.5)]
    [InlineData(DecayShape.Linear, 102, 0)]
    public void DecayShapes(DecayShape shape, double x, double expected) =>
        Assert.Equal(expected, new DecayEvaluator(shape, origin: 0, offset: 6, scale: 48, decay: 0.5).Evaluate(x), 1e-12);

    [Fact]
    public void TableSaturationAndBoolean()
    {
        var table = new TableEvaluator(new Dictionary<string, double> { ["remote"] = 1, ["hybrid"] = 0.6 }.ToFrozenDictionary(), 0.5);
        Assert.Equal(0.6, table.Evaluate("hybrid"));
        Assert.Equal(0.5, table.Evaluate("onsite"));
        Assert.Equal(0.5, new SaturationEvaluator(2).Evaluate(2), 1e-12);
        Assert.Equal(0.75, new SaturationEvaluator(2).Evaluate(6), 1e-12);
        Assert.Equal(1, BooleanEvaluator.Evaluate(true));
        Assert.Equal(0, BooleanEvaluator.Evaluate(false));
    }

    [Fact]
    public void EveryValueFunctionStaysBetweenZeroAndOne()
    {
        NumberEvaluator[] numbers =
        [
            new PiecewiseLinearEvaluator([(-5, 0.2), (0, 1), (10, 0)]),
            new DecayEvaluator(DecayShape.Exp, 0, 6, 48, 0.5),
            new DecayEvaluator(DecayShape.Gauss, 100, 0, 1, 0.01),
            new DecayEvaluator(DecayShape.Linear, -3, 2, 0.5, 0.9),
            new SaturationEvaluator(0.001),
        ];
        var table = new TableEvaluator(new Dictionary<string, double> { ["remote"] = 1, ["onsite"] = 0 }.ToFrozenDictionary(), 0.3);
        string[] keys = ["remote", "onsite", "hybrid", ""];
        var random = new Random(1804);
        for (var i = 0; i < 1000; i++)
        {
            // Magnitudes from 1 to 1e300, both signs.
            var x = ((random.NextDouble() * 2) - 1) * Math.Pow(10, random.Next(0, 301));
            foreach (var number in numbers)
            {
                Assert.InRange(number.Evaluate(x), 0.0, 1.0);
            }

            Assert.InRange(table.Evaluate(keys[random.Next(keys.Length)]), 0.0, 1.0);
            Assert.InRange(BooleanEvaluator.Evaluate(random.Next(2) == 1), 0.0, 1.0);
        }
    }

    // A plan whose concepts are the given ones, with one factor so the rule set is valid.
    private static IReadOnlyList<ConceptMatch> Match(string text, TextField field, params Concept[] concepts)
    {
        var factor = new TextConceptsFactor("f", 100, [concepts[0].Id ?? ""], new FieldWeights(1, null), new SaturationFunction(1), new MissingPolicy(MissingMode.Neutral, null));
        return ScoringPlan.Compile(new RuleSetDocument(1, "Test", 50, concepts, [], [factor])).Matcher.Match(text, field);
    }
}
