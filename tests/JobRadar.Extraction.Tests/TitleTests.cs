using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Titles;

namespace JobRadar.Extraction.Tests;

// All titles are synthetic, and every expected value was worked out by hand from the English pack's rules.
public sealed class TitleTests
{
    [Theory]
    [InlineData("Senior Backend Engineer (m/w/d) 🚀", "Senior Backend Engineer")]
    [InlineData("Data Analyst [H/F] - Remote, US", "Data Analyst")]
    [InlineData("Designer (Hybrid)", "Designer")]
    [InlineData("Product Manager #12345", "Product Manager")]
    [InlineData("Engineer - Payments", "Engineer - Payments")]
    [InlineData("Head of Growth | REQ-2041", "Head of Growth")]
    [InlineData("🚀", "🚀")]
    [InlineData("Analyst (JR123456)", "Analyst")]
    [InlineData("Analyst - R-12345", "Analyst")]
    [InlineData("Analyst  Job ID: 1234", "Analyst")]
    [InlineData("Engineer #123", "Engineer #123")]
    [InlineData("Engineer - Payments (Remote)", "Engineer - Payments")]
    public void TitlesClean(string title, string expected) => Assert.Equal(expected, TitleCleaner.Clean(title));

    [Theory]
    [InlineData("Sr. Software Engineer", "senior", Confidence.High, "Sr")]
    [InlineData("Senior Staff Engineer", "staff", Confidence.High, "Staff")]
    [InlineData("Associate Director, Marketing", "director", Confidence.High, "Director")]
    [InlineData("Software Engineer II", "mid", Confidence.Medium, "II")]
    [InlineData("Team Lead, Platform", "lead", Confidence.Medium, "Team Lead")]
    [InlineData("Senior Engineer II", "senior", Confidence.High, "Senior")]
    [InlineData("Junior Developer IV", "junior", Confidence.High, "Junior")]
    [InlineData("Développeur Sénior", "senior", Confidence.High, "Sénior")]
    [InlineData("Senior Product Manager", "senior", Confidence.High, "Senior")]
    [InlineData("Manager, Engineering", "manager", Confidence.Low, "Manager")]
    [InlineData("Senior Tech Lead", "senior", Confidence.High, "Senior")]
    public void SeniorityIsFound(string title, string level, Confidence confidence, string words) =>
        Assert.Equal(new SeniorityMatch(level, confidence, words), Seniority.Detect(title));

    [Fact]
    public void ATitleWithoutSeniorityHasNone() => Assert.Null(Seniority.Detect("Graphic Designer"));

    [Theory]
    [InlineData("Sr. Software Engineer", "senior software engineer", "software engineer")]
    [InlineData("Senior Software Engineer", "senior software engineer", "software engineer")]
    [InlineData("Software Engineer II", "software engineer ii", "software engineer")]
    [InlineData("Senior Engineer II", "senior engineer ii", "engineer")]
    [InlineData("Team Lead, Platform", "lead platform", "platform")]
    [InlineData("Développeur Sénior", "developpeur senior", "developpeur")]
    [InlineData("Lead", "lead", "lead")]
    public void KeysAreDerived(string title, string titleKey, string familyKey) =>
        Assert.Equal(new TitleKeys(titleKey, familyKey), TitleKeys.Derive(title));
}
