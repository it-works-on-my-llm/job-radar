using JobRadar.Extraction.Titles;

namespace JobRadar.Extraction.Tests;

public sealed class TitlePartTests
{
    [Theory]
    [InlineData("Senior Backend Engineer - Payments, Remote", "Backend Engineer", "Payments", "Remote")]
    [InlineData("Backend Engineer II", "Backend Engineer")]
    [InlineData("Sr. Backend Engineer (Platform)", "Backend Engineer", "Platform")]
    [InlineData("Mid-Level to Senior C++ Engineer 2027", "C++ Engineer")]
    [InlineData("Marketing Senior Manager", "Marketing Manager")]
    [InlineData("Senior or Staff Engineer", "Engineer")]
    [InlineData("Head of Marketing", "Head of Marketing")]
    [InlineData("VP, Marketing & Sales", "VP", "Marketing & Sales")]
    [InlineData("Staff Nurse / RN", "Staff Nurse", "RN")]
    [InlineData("Développeur Web Senior", "Développeur Web")]
    [InlineData("ＩＣＵ Nurse", "ＩＣＵ Nurse")]
    [InlineData("バックエンドエンジニア", "バックエンドエンジニア")]
    // Only the level is left, or the field an intern works in.
    [InlineData("Senior", "")]
    [InlineData("Software Engineering Intern", "")]
    [InlineData("Marketing Intern", "Marketing")]
    public void AJobIsAPartAsWrittenWithoutItsLevel(string title, params string[] jobs) =>
        Assert.Equal(jobs.Where(job => job.Length > 0), TitleMatcher.Parts(title).Select(part => part.Job).Where(job => job.Length > 0));

    [Fact]
    public void APartKnowsHowItWasWrittenAndWhetherACommaEndsIt()
    {
        Assert.Equal(
            [new("Senior Analyst", "Analyst", true), new("Revenue Operations", "Revenue Operations", false), new("Payments", "Payments", false)],
            TitleMatcher.Parts("Senior Analyst, Revenue Operations - Payments"));
        Assert.Empty(TitleMatcher.Parts(" - "));
    }

    [Fact]
    public void ARelatedJobHasOneKeyForEverySpelling()
    {
        var wanted = new TitleMatcher(["Software Engineer", "Marketing Director"]);

        Assert.Equal(new("back end engineer", true, 1), wanted.Relate("Backend Engineers"));
        Assert.Equal(wanted.Relate("Back-End Engineer"), wanted.Relate("Engineer, Backend"));
        Assert.Equal(new("head marketing", false, 1), wanted.Relate("Head of Marketing"));
        Assert.Equal(new("software tester", false, 1), wanted.Relate("Software Tester"));

        // Whom the job is for doesn't make it related.
        Assert.Equal((false, 0), wanted.Relate("Assistant to the Marketing Director") is var job ? (job.SharesRole, job.SharedWords) : default);
        Assert.Equal(new("nurse", false, 0), new TitleMatcher([]).Relate("Nurse"));
    }

    [Fact]
    public void EachWantedTitleGetsItsOwnFit() =>
        Assert.Equal(
            [TitleFit.Strong, TitleFit.None, TitleFit.Partial, TitleFit.Strong],
            new TitleMatcher(["Operations Analyst", "Nurse", "Revenue Operations Specialist", "Analyst"]).FitEach("Senior Revenue Operations Analyst"));
}
