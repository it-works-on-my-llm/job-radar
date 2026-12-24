using JobRadar.Rating;

namespace JobRadar.Rating.Tests;

public sealed class ScorerTests
{
    private static readonly DateTimeOffset _asOf = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    // Matches c# and backend in the title (weight 2 each) and in the description (weight 1 each): x = 6. Hybrid,
    // $100,000-$140,000 a year (mid 120,000), 72 hours old (48 past the offset: one scale), and on the company list.
    private static readonly ScoringInput _full = new(
        "Senior C# Backend Engineer", "We build backend services in C#.", "ACME", "hybrid", 10_000_000, 14_000_000, "USD", "year", _asOf.AddHours(-72));

    // For other test classes: the posting above and the time it's scored at.
    internal static ScoringInput FullPosting => _full;

    internal static DateTimeOffset AsOf => _asOf;

    private static readonly ScoringInput _empty = new("Engineer", "", null, null, null, null, null, null, null);

    [Fact]
    public void ScoresEveryFactor()
    {
        var result = Score(Rules(), _full);

        // skills 40 × 6/(6+2); mode 20 × 0.6; pay 20 × (120000 − 80000)/80000; fresh 15 × 0.5^(48/48); fav 5 × 1.
        Assert.Equal([30, 12, 10, 7.5, 5], result.Factors.Select(f => f.Points));
        Assert.Equal([0.75, 0.6, 0.5, 0.5, 1], result.Factors.Select(f => f.Value));
        Assert.Equal([10, 8, 10, 7.5, 0], result.Factors.Select(f => f.Lost));
        Assert.Equal(["skills", "mode", "pay", "fresh", "fav"], result.Factors.Select(f => f.Id));
        Assert.Equal(["textConcepts", "workMode", "salary", "age", "companyList"], result.Factors.Select(f => f.Type));
        Assert.All(result.Factors, f => Assert.False(f.Missing));
        Assert.Equal((64.5, false, true, 0.0), (result.Score, result.Excluded, result.Curated, result.Gap));
        Assert.Empty(result.Knockouts);
    }

    [Fact]
    public void KnockOutsExcludeButFactorsAreStillReported()
    {
        var result = Score(Rules(), _full with { Company = "Example Corp.", Description = "We build blockchain backend services." });
        Assert.Equal(["blocked", "no-crypto"], result.Knockouts.Select(k => k.Id));
        Assert.Equal((0.0, true, false, 60.0), (result.Score, result.Excluded, result.Curated, result.Gap));

        // Still scored: title x = 4 plus one description match = 5, so 40 × 5/7; the company isn't Acme.
        Assert.Equal(40.0 * 5 / 7, result.Factors[0].Points, 1e-9);
        Assert.Equal(0, result.Factors[4].Points);
    }

    [Theory]
    [InlineData(MissingMode.Neutral, new double[] { 0, 10, 8, 7.5, 2.5 }, 28)]
    [InlineData(MissingMode.Penalize, new double[] { 0, 0, 0, 0, 0 }, 0)]
    public void MissingInputs(MissingMode mode, double[] points, double score)
    {
        // Concepts are never missing: no match is x = 0. Neutral is 0.5, and 0.4 for salary.
        var result = Score(Rules(mode), _empty);
        Assert.All(result.Factors, f => Assert.Equal(Evidence.None with { Matches = f.Evidence.Matches }, f.Evidence));
        Assert.Equal(points, result.Factors.Select(f => f.Points));
        Assert.Equal([false, true, true, true, true], result.Factors.Select(f => f.Missing));
        Assert.Equal(score, result.Score);
    }

    [Fact]
    public void FactorsCarryTheirEvidence()
    {
        var evidence = Score(Rules(), _full).Factors.Select(f => f.Evidence).ToList();
        Assert.Equal(
            [("c#", TextField.Title, 7, 2), ("backend", TextField.Title, 10, 7), ("backend", TextField.Description, 9, 7), ("c#", TextField.Description, 29, 2)],
            evidence[0].Matches.Select(m => (m.Term, m.Field, m.Start, m.Length)));
        Assert.Equal(Evidence.None with { Workplace = "hybrid" }, evidence[1]);
        Assert.Equal(Evidence.None with { AnnualSalary = 120000, Currency = "USD" }, evidence[2]);
        Assert.Equal(Evidence.None with { Hours = 72 }, evidence[3]);
        Assert.Equal(Evidence.None with { Company = "ACME" }, evidence[4]);
    }

    [Fact]
    public void KnockOutsCarryTheirEvidence()
    {
        var result = Score(Rules(), _full with { Company = "Example Corp.", Description = "We build blockchain backend services." });
        Assert.Equal(Evidence.None with { Company = "Example Corp." }, result.Knockouts[0].Evidence);
        Assert.Equal([("blockchain", TextField.Description, 9, 10)], result.Knockouts[1].Evidence.Matches.Select(m => (m.Term, m.Field, m.Start, m.Length)));
    }

    [Fact]
    public void ReasonsAreTheFactorsThatLostTheMost()
    {
        // Lost 10, 8, 10, 7.5, 0: skills and pay tie and keep their order; fav lost nothing.
        Assert.Equal(["skills", "pay", "mode", "fresh"], Score(Rules(), _full).Reasons);

        // Lost 40, 10, 12, 7.5, 2.5: only the top four.
        Assert.Equal(["skills", "pay", "mode", "fresh"], Score(Rules(), _empty).Reasons);
        Assert.Equal(["skills", "fresh"], Score(Rules(), _full with { Workplace = "remote", SalaryMin = 16_000_000, SalaryMax = null, Company = "Acme" }).Reasons);
    }

    [Fact]
    public void ANeutralValueReplacesTheDefault() => Assert.Equal(5, Score(Rules(workModeMissing: 0.25), _empty).Factors[1].Points);

    [Theory]
    [InlineData("EUR", "year")]
    [InlineData("USD", null)]
    [InlineData("USD", "fortnight")]
    public void SalaryInAnotherCurrencyOrUnknownPeriodIsMissing(string currency, string? period)
    {
        var pay = Score(Rules(), _full with { SalaryCurrency = currency, SalaryPeriod = period }).Factors[2];
        Assert.Equal((true, 8.0), (pay.Missing, pay.Points));
    }

    [Fact]
    public void MonthlySalaryIsAnnualized()
    {
        // $10,000 a month is $120,000 a year: the curve's midpoint.
        var pay = Score(Rules(), _full with { SalaryMin = 1_000_000, SalaryMax = null, SalaryPeriod = "month" }).Factors[2];
        Assert.Equal((false, 10.0), (pay.Missing, pay.Points));
    }

    [Theory]
    [InlineData(SalaryBound.Min, 10_000_000L, 14_000_000L, 5)]
    [InlineData(SalaryBound.Max, 10_000_000L, 14_000_000L, 15)]
    [InlineData(SalaryBound.Mid, 10_000_000L, 14_000_000L, 10)]
    [InlineData(SalaryBound.Min, 10_000_000L, null, 5)]
    [InlineData(SalaryBound.Max, 10_000_000L, null, 5)]
    [InlineData(SalaryBound.Mid, 10_000_000L, null, 5)]
    [InlineData(SalaryBound.Min, null, 14_000_000L, 15)]
    [InlineData(SalaryBound.Max, null, 14_000_000L, 15)]
    [InlineData(SalaryBound.Mid, null, 14_000_000L, 15)]
    public void SalaryBounds(SalaryBound bound, long? min, long? max, double points) =>
        Assert.Equal(points, Score(Rules(bound: bound), _full with { SalaryMin = min, SalaryMax = max }).Factors[2].Points, 1e-9);

    [Fact]
    public void AFuturePostingIsZeroHoursOld() => Assert.Equal(15, Score(Rules(), _full with { EffectiveAt = _asOf.AddDays(3) }).Factors[3].Points);

    [Fact]
    public void AScoreEqualToTheThresholdIsCurated()
    {
        Assert.Equal((true, 0.0), (Score(Rules(threshold: 64.5), _full).Curated, Score(Rules(threshold: 64.5), _full).Gap));
        var below = Score(Rules(threshold: 64.51), _full);
        Assert.False(below.Curated);
        Assert.Equal(0.01, below.Gap);
    }

    [Fact]
    public void RoundsHalfAwayFromZero()
    {
        // 12.5 × a neutral 0.25 = 3.125, which rounds half to even would make 3.12.
        RuleSetDocument rules = new(1, "Rounding", 50, [], [],
        [
            new CompanyListFactor("fav", 12.5, ["Acme"], new BooleanFunction(), new MissingPolicy(MissingMode.Neutral, 0.25)),
            new AgeFactor("fresh", 87.5, new DecayFunction(DecayShape.Exp, 0, 24, 48, 0.5), Missing(MissingMode.Penalize)),
        ]);
        Assert.Equal(3.13, Score(rules, _empty).Score);
    }

    [Fact]
    public void TheSameInputsGiveTheSameResult()
    {
        var plan = ScoringPlan.Compile(Rules());
        var input = _full with { Company = "Example Corp." };

        // Compared member by member, lists included: records compare lists by reference.
        Assert.Equivalent(Scorer.Score(plan, CompiledProfile.Empty, input, _asOf), Scorer.Score(plan, CompiledProfile.Empty, input, _asOf), strict: true);
    }

    private static ScoreResult Score(RuleSetDocument rules, ScoringInput input) => Scorer.Score(ScoringPlan.Compile(rules), CompiledProfile.Empty, input, _asOf);

    private static MissingPolicy Missing(MissingMode mode) => new(mode, null);

    internal static RuleSetDocument Rules(MissingMode mode = MissingMode.Neutral, SalaryBound bound = SalaryBound.Mid, double threshold = 60, double? workModeMissing = null) =>
        new(1, "Test", threshold,
            [new Concept("backend", ["backend", "c#"]), new Concept("crypto", ["blockchain"])],
            [
                new CompanyListKnockout("blocked", ["Example Corp"], "Not interested"),
                new TextConceptKnockout("no-crypto", "crypto", [TextField.Title, TextField.Description], "Crypto"),
            ],
            [
                new TextConceptsFactor("skills", 40, ["backend"], new FieldWeights(2, 1), new SaturationFunction(2), Missing(mode)),
                new WorkModeFactor("mode", 20, new TableFunction(new Dictionary<string, double> { ["remote"] = 1, ["hybrid"] = 0.6, ["onsite"] = 0.2 }, 0.5), new MissingPolicy(mode, workModeMissing)),
                new SalaryFactor("pay", 20, "USD", bound, new PiecewiseLinearFunction([[80000, 0], [160000, 1]]), Missing(mode)),
                new AgeFactor("fresh", 15, new DecayFunction(DecayShape.Exp, 0, 24, 48, 0.5), Missing(mode)),
                new CompanyListFactor("fav", 5, ["Acme"], new BooleanFunction(), Missing(mode)),
            ]);
}
