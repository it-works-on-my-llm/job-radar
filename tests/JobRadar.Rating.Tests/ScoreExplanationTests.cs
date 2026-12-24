using System.Text;
using JobRadar.Rating;

namespace JobRadar.Rating.Tests;

public sealed class ScoreExplanationTests
{
    [Fact]
    public void AnExplanationReadsBackToAnEqualResult()
    {
        // Knocked out by company and concept, so knock-outs, matches and every factor's evidence are all present.
        var input = ScorerTests.FullPosting with { Company = "Example Corp.", Description = "We build blockchain backend services." };
        var result = Scorer.Score(ScoringPlan.Compile(ScorerTests.Rules()), CompiledProfile.Empty, input, ScorerTests.AsOf);

        var stored = ScoreExplanation.Encode(result);

        Assert.StartsWith("""{"format":1,"score":0,"excluded":true,""", Encoding.UTF8.GetString(stored), StringComparison.Ordinal);
        Assert.Contains("\"field\":\"description\"", Encoding.UTF8.GetString(stored), StringComparison.Ordinal);
        Assert.Equivalent(result, ScoreExplanation.Decode(stored), strict: true);
    }

    [Theory]
    [InlineData("""{"format":2,"score":0}""")]
    [InlineData("""{"score":0}""")]
    [InlineData("""{"format":"1"}""")]
    [InlineData("""[1]""")]
    [InlineData("""{"format":1,""")]
    public void UnknownOrMalformedExplanationsAreRefused(string json) =>
        Assert.Throws<InvalidDataException>(() => ScoreExplanation.Decode(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void StaticPointsLeaveOutAge()
    {
        // 30 + 12 + 10 + 7.5 + 5 = 64.5, less fresh's 7.5.
        var result = Scorer.Score(ScoringPlan.Compile(ScorerTests.Rules()), CompiledProfile.Empty, ScorerTests.FullPosting, ScorerTests.AsOf);
        Assert.Equal(57, ScoreExplanation.StaticPoints(result));
    }
}
