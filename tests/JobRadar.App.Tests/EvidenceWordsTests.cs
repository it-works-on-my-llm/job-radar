using System.Globalization;
using System.Text;
using JobRadar.App.ViewModels;
using JobRadar.Extraction.Titles;
using JobRadar.Rating;

namespace JobRadar.App.Tests;

public sealed class EvidenceWordsTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public EvidenceWordsTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    private static Evidence None => Evidence.None;

    public void Dispose() => CultureInfo.CurrentCulture = _culture;

    [Fact]
    public void ATitleSaysWhatItFitsAndWhatDiffers()
    {
        Assert.Equal("fits \"RN\"", EvidenceWords.For(None with { Title = new(TitleFit.Strong, "RN", ["registered", "nurse"], []) }));
        Assert.Equal(
            "related to \"Revenue Operations Analyst\" (differs: analyst, specialist)",
            EvidenceWords.For(None with { Title = new TitleMatcher(["Revenue Operations Analyst"]).Match("Revenue Operations Specialist") }));
        Assert.Equal("related to \"Sales Manager\"", EvidenceWords.For(None with { Title = new(TitleFit.Partial, "Sales Manager", [], []) }));
        Assert.Equal("another kind of job", EvidenceWords.For(None with { Title = TitleMatch.None }));
        Assert.Equal("the title has \"sales\"", EvidenceWords.For(None with { Avoided = "sales" }));
    }

    [Theory]
    [InlineData("senior", 0, "senior: in your range")]
    [InlineData("senior", 1, "senior: 1 step above your range")]
    [InlineData("senior", 2, "senior: 2 steps above your range")]
    [InlineData("junior", -1, "junior: 1 step below your range")]
    [InlineData("junior", -2, "junior: 2 steps below your range")]
    [InlineData("clevel", 1, "executive: 1 step above your range")]
    [InlineData("vp", 0, "vice president: in your range")]
    public void ALevelSaysHowFarItIsFromTheRange(string level, int steps, string words) =>
        Assert.Equal(words, EvidenceWords.For(None with { Level = new(level, steps) }));

    [Theory]
    [InlineData(1.14, "salary 85,000 USD a year, 114% of your minimum")]
    [InlineData(1.0, "salary 85,000 USD a year, 100% of your minimum")]
    [InlineData(0.999, "salary 85,000 USD a year, 99% of your minimum")]
    [InlineData(null, "salary 85,000 USD a year")]
    public void PayIsComparedWithTheMinimum(double? ratio, string words) =>
        Assert.Equal(words, EvidenceWords.For(None with { AnnualSalary = 85000, Currency = "USD", PayRatio = ratio }));

    [Fact]
    public void AmountsAreWrittenInTheCurrentCulture()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        Assert.Equal("salary 85.000 EUR a year, 1.200% of your minimum", EvidenceWords.For(None with { AnnualSalary = 85000, Currency = "EUR", PayRatio = 12 }));
    }

    [Fact]
    public void PlacesAndWorkModes()
    {
        Assert.Equal("in Denver, CO", EvidenceWords.For(None with { Locations = ["Denver, CO"] }));
        Assert.Equal("in Denver, CO; Boulder, CO", EvidenceWords.For(None with { Locations = ["Denver, CO", "Boulder, CO"] }));
        Assert.Equal("work mode on-site", EvidenceWords.For(None with { Workplace = "onsite" }));
        Assert.Equal("the posting doesn't say", EvidenceWords.For(None with { Workplace = "unknown" }));
        Assert.Equal("nothing found", EvidenceWords.For(None));
    }

    [Fact]
    public void AFieldThatIsntSetAndADetailThatIsntGivenSayWhoLeftItOut()
    {
        FactorResult Factor(string type, bool missing, bool notSet) => new("f", type, 1, 10, 10, 0, missing, None, notSet);

        Assert.Equal("you have no preference", EvidenceWords.For(Factor("titleMatch", missing: false, notSet: true)));
        Assert.Equal("the posting doesn't say", EvidenceWords.For(Factor("levelFit", missing: true, notSet: false)));
        Assert.Equal("the posting doesn't say", EvidenceWords.For(Factor("payAgainstMinimum", missing: true, notSet: false)));
        Assert.Equal("its pay in EUR can't be compared", EvidenceWords.For(Factor("payAgainstMinimum", missing: true, notSet: false), "EUR"));
        Assert.Equal("the posting doesn't say", EvidenceWords.For(Factor("levelFit", missing: true, notSet: false), "EUR"));
    }

    [Theory]
    [InlineData("It's at another level", "Left out: It's at another level (senior: 2 steps above your range)")]
    [InlineData(null, "Left out: other-level (senior: 2 steps above your range)")]
    [InlineData(" ", "Left out: other-level (senior: 2 steps above your range)")]
    public void AKnockOutSaysItsReasonOrItsId(string? reason, string words)
    {
        Assert.Equal(words, EvidenceWords.For(new KnockoutResult("other-level", None with { Level = new("senior", 2) }), reason));
        Assert.Equal(words.Split(" (")[0], EvidenceWords.For(new KnockoutResult("other-level", None), reason));
    }

    [Fact]
    public void AnExplanationStoredBeforeProfilesStillReads()
    {
        var result = ScoreExplanation.Decode(Encoding.UTF8.GetBytes("""
            {"format":1,"score":20,"excluded":true,"curated":false,"gap":40,
             "knockouts":[{"id":"agencies","evidence":{"matches":[],"workplace":null,"annualSalary":null,"currency":null,"hours":null,"company":"Staffing Inc"}}],
             "factors":[
               {"id":"mode","type":"workMode","value":1,"points":20,"max":20,"lost":0,"missing":false,"evidence":{"matches":[],"workplace":"remote","annualSalary":null,"currency":null,"hours":null,"company":null}},
               {"id":"pay","type":"salary","value":0.4,"points":8,"max":20,"lost":12,"missing":true,"evidence":{"matches":[],"workplace":null,"annualSalary":null,"currency":null,"hours":null,"company":null}}],
             "reasons":["pay"]}
            """));

        Assert.Equal(["work mode remote", "the posting doesn't say"], result.Factors.Select(f => EvidenceWords.For(f)));
        Assert.Equal("Left out: Not an agency (company Staffing Inc)", EvidenceWords.For(result.Knockouts[0], "Not an agency"));
    }
}
