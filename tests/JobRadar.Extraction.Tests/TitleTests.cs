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

    [Theory]
    [InlineData("Staff Nurse", null)]
    [InlineData("Staff Nurses, ICU", null)]
    [InlineData("Senior Staff Nurse", "senior")]
    [InlineData("Staff Accountant", null)]
    [InlineData("Staff Attorney II", "mid")]
    [InlineData("Junior Staff Writer", "junior")]
    [InlineData("Staff Pharmacist", null)]
    [InlineData("Chief of Staff", null)]
    [InlineData("Director, Chief of Staff", "director")]
    [InlineData("Lead Generation Manager", "manager")]
    [InlineData("Tech Lead Generation", null)]
    [InlineData("School Principal", null)]
    [InlineData("Staff Engineer", "staff")]
    [InlineData("Principal Engineer", "principal")]
    public void PhrasesThatOnlyLookLikeLevelsAreIgnored(string title, string? level) => Assert.Equal(level, Seniority.Detect(title)?.Level);

    [Theory]
    [InlineData("Executive Assistant to the CEO", null)]
    [InlineData("Assistant to the Global Marketing Director", null)]
    [InlineData("Chief of Staff to the CEO", null)]
    [InlineData("Recruiter for Senior Engineers", null)]
    [InlineData("Office of the Vice President", null)]
    [InlineData("Junior Assistant to the Director of Sales", "junior")]
    [InlineData("Mid to Senior Engineer", "senior")]
    [InlineData("VP of Sales", "vp")]
    [InlineData("Vice President of Sales", "vp")]
    [InlineData("Head of Data", "head")]
    [InlineData("Head of Senior Programs", "head")]
    [InlineData("Director of Senior Programs", "director")]
    [InlineData("Manager of Junior Programs", "junior")]
    [InlineData("Chief of Staff Intern", "intern")]
    [InlineData("Assistant to the CEO, Senior", "senior")]
    [InlineData("Assistant to the CEO (Junior)", "junior")]
    [InlineData("Assistant to the CEO - Junior", "junior")]
    [InlineData("Assistant to the Dean/Provost Junior", "junior")]
    [InlineData("Senior, for the Director", "senior")]
    [InlineData("Assistant to the CEO II", "mid")]
    public void LevelsThatBelongToSomeoneElseAreIgnored(string title, string? level) => Assert.Equal(level, Seniority.Detect(title)?.Level);

    [Theory]
    [InlineData("Staff RN")]
    [InlineData("Staff Physicians")]
    [InlineData("Staff Therapist")]
    [InlineData("Staff Psychologist")]
    [InlineData("Staff Veterinarian")]
    [InlineData("Staff Assistant")]
    [InlineData("Staff Development Coordinator")]
    [InlineData("Medical Staff Coordinator")]
    [InlineData("Support Staff")]
    [InlineData("Kitchen Staff")]
    [InlineData("Assistant Principal")]
    [InlineData("Vice Principal")]
    [InlineData("Elementary Principal")]
    [InlineData("Senior Living Advisor")]
    [InlineData("Senior Care Aide")]
    [InlineData("Senior Services Coordinator")]
    [InlineData("Senior Center Cook")]
    [InlineData("Senior Housing Agent")]
    [InlineData("Graduate Admissions Counselor")]
    [InlineData("Graduate Program Coordinator")]
    [InlineData("Graduate School Recruiter")]
    [InlineData("Graduate Studies Advisor")]
    [InlineData("Intern Program Coordinator")]
    [InlineData("Internship Programs Lead", "lead")]
    [InlineData("Intern Coordinator")]
    [InlineData("Internship Coordinator")]
    [InlineData("Intern Recruiter")]
    [InlineData("Trainee Program Administrator")]
    [InlineData("Apprentice Program Administrator")]
    [InlineData("Apprenticeship Program Administrator")]
    public void MorePhrasesThatOnlyLookLikeLevels(string title, string? level = null) => Assert.Equal(level, Seniority.Detect(title)?.Level);

    [Theory]
    [InlineData("Marketing Director Intern", "intern", "Intern")]
    [InlineData("Marketing Intern to the Marketing Director", "intern", "Intern")]
    [InlineData("Intern, Marketing Director", "intern", "Intern")]
    [InlineData("Intern for the Vice President", "intern", "Intern")]
    [InlineData("Senior Living Director Trainee", "intern", "Trainee")]
    [InlineData("VP Office Internship at Example Co", "intern", "Internship")]
    [InlineData("Lead Generation Director Intern (Summer)", "intern", "Intern")]
    [InlineData("Marketing Director Intern 2027", "intern", "Intern")]
    [InlineData("Director of Internship Programs", "director", "Director")]
    [InlineData("Director, Intern Program", "director", "Director")]
    [InlineData("Intern Engagement Director", "director", "Director")]
    [InlineData("Senior Apprentice Trainer", "senior", "Senior")]
    public void AnInternsTitleIsAnInternsWhateverElseItNames(string title, string level, string words)
    {
        var match = Seniority.Detect(title);
        Assert.Equal((level, Confidence.High, words), (match?.Level, match?.Confidence, match?.Words));
    }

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
    [InlineData("Senior Staff Nurse", "senior staff nurse", "staff nurse")]
    [InlineData("Chief of Staff", "chief of staff", "chief of staff")]
    [InlineData("Executive Assistant to the CEO", "executive assistant to the ceo", "executive assistant to the ceo")]
    [InlineData("Assistant Principal", "assistant principal", "assistant principal")]
    [InlineData("Senior Living Advisor", "senior living advisor", "senior living advisor")]
    [InlineData("Mid to Senior Engineer", "mid to senior engineer", "to engineer")]
    public void KeysAreDerived(string title, string titleKey, string familyKey) =>
        Assert.Equal(new TitleKeys(titleKey, familyKey), TitleKeys.Derive(title));
}
