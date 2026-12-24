namespace JobRadar.Rating.Tests;

// Made-up postings against factors that compare them with a profile. Every expected value is worked by hand.
public sealed class ProfileFactorTests
{
    private static readonly DateTimeOffset _asOf = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static readonly ScoringInput _posting = new("Marketing Manager", "", null, null, null, null, null, null, null);

    [Theory]
    [InlineData("Director of Marketing", 1)]
    [InlineData("Marketing Director Recruiter", 0.5)]
    [InlineData("Assistant to the Marketing Director", 0)]
    [InlineData("Marketing Coordinator", 0)]
    public void ATitleScoresByHowWellItFits(string title, double value)
    {
        var result = Score(new(1, ["Marketing Director"]), _posting with { Title = title });
        Check(result, "title-fit", value);
        Assert.Equal(value > 0 ? "Marketing Director" : null, Factor(result, "title-fit").Evidence.Title?.Wanted);
    }

    [Theory]
    // Wanted junior to mid (steps 1 to 2). The curve is 1 inside, 0.6 one step above, 0.2 from two, and 0.5 one step below.
    [InlineData("Marketing Intern", "intern", -1, 0.5)]
    [InlineData("Junior Marketer", "junior", 0, 1)]
    [InlineData("Marketer II", "mid", 0, 1)]
    [InlineData("Senior Marketer", "senior", 1, 0.6)]
    [InlineData("Staff Marketer", "staff", 2, 0.2)]
    [InlineData("VP, Marketing", "vp", 4, 0.2)]
    public void ALevelScoresByItsStepsOutsideTheRange(string title, string level, int outside, double value)
    {
        var result = Score(new(1, Levels: new("junior", "mid")), _posting with { Title = title });
        Check(result, "level-fit", value);
        Assert.Equal(new LevelEvidence(level, outside), Factor(result, "level-fit").Evidence.Level);
    }

    [Theory]
    [InlineData("remote", 1)]
    [InlineData("hybrid", 1)]
    [InlineData("onsite", 0.1)]
    [InlineData("unknown", 0.4)]
    [InlineData(null, 0.4)]
    public void AWorkModeScoresByWhetherItsWanted(string? mode, double value)
    {
        var result = Score(new(1, WorkModes: ["remote", "hybrid"]), _posting with { Workplace = mode });
        Check(result, "mode-fit", value);
        Assert.Equal(mode ?? "unknown", Factor(result, "mode-fit").Evidence.Workplace);
    }

    [Theory]
    // At least $5,000 a month, so $60,000 a year. The curve is 0 up to 0.8 of that, 0.5 at it and 1 from 1.5 times it.
    [InlineData(4_800_000L, null, "USD", "year", 0.8, 0)]
    [InlineData(6_000_000L, null, "USD", "year", 1.0, 0.5)]
    [InlineData(9_000_000L, null, "usd", "year", 1.5, 1)]
    [InlineData(18_000_000L, null, "USD", "year", 3.0, 1)]
    [InlineData(5_000_000L, 7_000_000L, "USD", "year", 1.0, 0.5)]
    [InlineData(500_000L, null, "USD", "month", 1.0, 0.5)]
    [InlineData(9_000_000L, null, "EUR", "year", null, 0.4)]
    [InlineData(9_000_000L, null, "USD", null, null, 0.4)]
    [InlineData(null, null, null, null, null, 0.4)]
    public void PayIsComparedWithTheMinimum(long? min, long? max, string? currency, string? period, double? ratio, double value)
    {
        var posting = _posting with { SalaryMin = min, SalaryMax = max, SalaryCurrency = currency, SalaryPeriod = period };
        var result = Score(new(1, Pay: new(5000, "USD", "month")), posting);
        Check(result, "pay-fit", value, missing: ratio is null);
        Assert.Equal(ratio, Factor(result, "pay-fit").Evidence.PayRatio);
    }

    [Theory]
    [InlineData("Marketing Manager", "level-fit")]
    [InlineData("Marketer L4", "level-fit")]
    [InlineData("Marketer", "level-fit")]
    [InlineData("***", "title-fit")]
    public void WhatATitleDoesntSayIsMissing(string title, string factor) =>
        Check(Score(new(1, ["Nurse"], Levels: new("intern", "junior")), _posting with { Title = title }), factor, 0.5, missing: true);

    [Theory]
    [InlineData(MissingMode.Neutral, null)]
    [InlineData(MissingMode.Neutral, 0.25)]
    [InlineData(MissingMode.Penalize, null)]
    public void AFieldThatIsntSetScoresInFull(MissingMode mode, double? neutral)
    {
        // Everything known, and nothing the other tests' profiles would want.
        var posting = new ScoringInput("Chief Sales Officer", "", null, "onsite", 1_000_000, null, "USD", "year", null);
        var result = Score(new(1), posting, missing: new(mode, neutral));
        Assert.Equal(100, result.Score);
        Assert.All(result.Factors, f => Assert.Equal((1.0, false, true, Evidence.None), (f.Value, f.Missing, f.NotSet, f.Evidence)));

        // "Not set" survives being stored, and empty lists mean it too.
        Assert.Equivalent(result, ScoreExplanation.Decode(ScoreExplanation.Encode(result)), strict: true);
        Assert.All(Score(new(1, [], [], new(null, null), [], []), posting).Factors, f => Assert.True(f.NotSet));
    }

    private static ScoreResult Score(ProfileDocument profile, ScoringInput posting, MissingPolicy? missing = null)
    {
        missing ??= new(MissingMode.Neutral, null);
        static TableFunction Table(params (string Key, double Value)[] rows) => new(rows.ToDictionary(r => r.Key, r => r.Value), 0);
        var rules = new RuleSetDocument(1, "Profile", 60, [],
            [],
            [
                new TitleMatchFactor("title-fit", 25, Table(("strong", 1), ("partial", 0.5), ("none", 0)), missing),
                new LevelFitFactor("level-fit", 25, new PiecewiseLinearFunction([[-2, 0], [0, 1], [1, 0.6], [2, 0.2]]), missing),
                new WantedWorkModeFactor("mode-fit", 25, Table(("wanted", 1), ("other", 0.1), ("unknown", 0.4)), missing),
                new PayAgainstMinimumFactor("pay-fit", 25, SalaryBound.Mid, new PiecewiseLinearFunction([[0.8, 0], [1, 0.5], [1.5, 1]]), missing),
            ]);
        return Scorer.Score(ScoringPlan.Compile(rules), CompiledProfile.Compile(profile), posting, _asOf);
    }

    private static FactorResult Factor(ScoreResult result, string id) => result.Factors.Single(f => f.Id == id);

    private static void Check(ScoreResult result, string id, double value, bool missing = false)
    {
        var factor = Factor(result, id);
        Assert.Equal(value, factor.Value, 1e-9);
        Assert.Equal((missing, false), (factor.Missing, factor.NotSet));
    }
}
