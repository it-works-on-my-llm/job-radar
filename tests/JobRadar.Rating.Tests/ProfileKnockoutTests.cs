using System.Text;
using JobRadar.Extraction.Titles;

namespace JobRadar.Rating.Tests;

// Made-up postings against knock-outs that compare them with a profile.
public sealed class ProfileKnockoutTests
{
    private static readonly DateTimeOffset _asOf = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static readonly ScoringInput _posting = new("Marketing Manager", "", null, null, null, null, null, null, null);

    [Theory]
    [InlineData("Director of Marketing", TitleFit.Strong, false)]
    [InlineData("Marketing Director Recruiter", TitleFit.Partial, false)]
    [InlineData("Marketing Director Recruiter", TitleFit.Strong, true)]
    [InlineData("Assistant to the Marketing Director", TitleFit.Partial, true)]
    [InlineData("Marketing Coordinator", TitleFit.Partial, true)]
    public void ATitleMustFitWellEnough(string title, TitleFit atLeast, bool excluded) =>
        Assert.Equal(excluded, Excluded(Score(new(1, ["Marketing Director"]), _posting with { Title = title }, atLeast: atLeast), "title"));

    [Fact]
    public void ATitleMatchSaysWhatDiffers()
    {
        var result = Score(new(1, ["Nurse", "Marketing Director"]), _posting with { Title = "Marketing Director Recruiter" }, atLeast: TitleFit.Strong);
        var title = Assert.Single(result.Knockouts).Evidence.Title;
        Assert.Equal((TitleFit.Partial, "Marketing Director"), (title?.Fit, title?.Wanted));
        Assert.Equal(["recruiter"], title?.Differed);
    }

    [Theory]
    [InlineData("Inside Sales Manager", "sales")]
    [InlineData("SALES/Marketing Manager", "sales")]
    [InlineData("Caf\u00e9 Night Shift Lead", "night shift")]
    [InlineData("Presales Manager", null)]
    [InlineData("Night Manager, Shift Work", null)]
    [InlineData("Night-Shift Nurse", "night shift")]
    [InlineData("Night Shifts Supervisor", "night shift")]
    [InlineData("Development Representative", null)]
    [InlineData("Business Development Representatives", "BDR")]
    [InlineData("BDR Manager", "BDR")]
    [InlineData("Front-End Developer", "Frontend Developers")]
    public void TitlesToAvoidMatchWholeWords(string title, string? phrase)
    {
        var result = Score(new(1, AvoidTitles: ["night shift", "sales", "BDR", "Frontend Developers"]), _posting with { Title = title });
        Assert.Equal(phrase, result.Knockouts.SingleOrDefault(k => k.Id == "avoid")?.Evidence.Avoided);
    }

    [Theory]
    // Wanted junior to mid (steps 1 to 2), and one step above allowed.
    [InlineData("Marketing Intern", "intern", -1)]
    [InlineData("Junior Marketer", null, 0)]
    [InlineData("Marketer II", null, 0)]
    [InlineData("Senior Marketer", null, 1)]
    [InlineData("Staff Marketer", "staff", 2)]
    [InlineData("Lead Marketer", "lead", 2)]
    [InlineData("Principal Marketer", "principal", 3)]
    [InlineData("Head of Marketing", "head", 3)]
    [InlineData("Director of Marketing", "director", 3)]
    [InlineData("VP, Marketing", "vp", 4)]
    [InlineData("Chief Marketing Officer", "clevel", 5)]
    public void LevelsAreComparedInSteps(string title, string? excluded, int outside)
    {
        var level = Score(new(1, Levels: new("junior", "mid")), _posting with { Title = title }).Knockouts.SingleOrDefault()?.Evidence.Level;
        Assert.Equal(excluded is null ? null : new LevelEvidence(excluded, outside), level);
    }

    [Theory]
    [InlineData("senior", null, "Chief Marketing Officer", false)]
    [InlineData("senior", null, "Junior Marketer", true)]
    [InlineData(null, "senior", "Marketing Intern", false)]
    [InlineData(null, "senior", "Director of Marketing", true)]
    [InlineData("executive", "executive", "VP, Marketing", true)]
    [InlineData("lead", "lead", "Staff Marketer", false)]
    public void ARangeCanBeOpenAtOneEnd(string? from, string? to, string title, bool excluded) =>
        Assert.Equal(excluded, Excluded(Score(new(1, Levels: new(from, to)), _posting with { Title = title }), "level"));

    [Fact]
    public void StepsBelowAreAllowedSeparately()
    {
        var profile = new ProfileDocument(1, Levels: new("senior", "senior"));
        Assert.False(Excluded(Score(profile, _posting with { Title = "Marketer II" }, below: 1), "level"));
        Assert.True(Excluded(Score(profile, _posting with { Title = "Junior Marketer" }, below: 1), "level"));
    }

    [Theory]
    [InlineData("remote", false)]
    [InlineData("hybrid", false)]
    [InlineData("onsite", true)]
    [InlineData("unknown", false)]
    [InlineData(null, false)]
    public void OnlyAKnownModeThatIsntWantedExcludes(string? mode, bool excluded) =>
        Assert.Equal(excluded ? mode : null, Score(new(1, WorkModes: ["remote", "hybrid"]), _posting with { Workplace = mode }).Knockouts.SingleOrDefault()?.Evidence.Workplace);

    [Theory]
    [InlineData("onsite", "Shelbyville", true)]
    [InlineData("hybrid", "Shelbyville|Ogdenville", true)]
    [InlineData("onsite", "Shelbyville|SPRINGFIELD, Example State", false)]
    [InlineData("onsite", "Springfieldton", true)]
    [InlineData("hybrid", "New Haven, Example State", true)]
    [InlineData("hybrid", "North Haverbrook/Springfield", false)]
    [InlineData("onsite", "Ogdenville-Springfield", false)]
    [InlineData("onsite", "New-York", false)]
    [InlineData("remote", "Shelbyville", false)]
    [InlineData("unknown", "Shelbyville", false)]
    [InlineData(null, "Shelbyville", false)]
    [InlineData("onsite", "", false)]
    public void OnlyAKnownPlaceElsewhereExcludes(string? mode, string locations, bool excluded)
    {
        string[] places = locations.Split('|', StringSplitOptions.RemoveEmptyEntries);
        var result = Score(new(1, Places: ["Springfield", "New York"]), _posting with { Workplace = mode, Locations = places });
        Assert.Equal(excluded ? places : null, result.Knockouts.SingleOrDefault(k => k.Id == "place")?.Evidence.Locations);
    }

    [Theory]
    [InlineData("Marketing Manager")]
    [InlineData("Marketer L4")]
    [InlineData("Marketer")]
    public void AnUnknownLevelNeverExcludes(string title) =>
        Assert.False(Score(new(1, Levels: new("intern", "junior")), _posting with { Title = title }).Excluded);

    [Fact]
    public void ATitleWithoutWordsNeverExcludes() => Assert.False(Score(new(1, ["Nurse"], ["sales"], new("mid", "mid")), _posting with { Title = "***" }).Excluded);

    [Fact]
    public void AFieldThatIsntSetNeverExcludes()
    {
        // Everything known, and nothing the other tests' profiles would want.
        var posting = new ScoringInput("Chief Sales Officer", "", null, "onsite", 1_000_000, null, "USD", "year", null) { Locations = ["Shelbyville"] };
        Assert.Empty(Score(new(1), posting).Knockouts);
        Assert.Empty(Score(new(1, [], [], new(null, null), [], []), posting).Knockouts);
    }

    [Fact]
    public void AnInvalidProfileDoesntCompile() =>
        Assert.Contains("/schemaVersion: ", Assert.Throws<InvalidDataException>(() => CompiledProfile.Compile(new(2))).Message, StringComparison.Ordinal);

    [Fact]
    public void TheSameInputsGiveTheSameResult()
    {
        var profile = new ProfileDocument(1, ["Marketing Director"], ["sales"], new("junior", "mid"), ["remote"], ["Springfield"], new(70000, "USD", "year"));
        var posting = new ScoringInput("Senior Sales Director", "", null, "onsite", 9_000_000, null, "USD", "year", null) { Locations = ["Shelbyville"] };
        var result = Score(profile, posting);
        Assert.Equal(["title", "avoid", "level", "mode", "place"], result.Knockouts.Select(k => k.Id));
        Assert.Equivalent(result, Score(profile, posting), strict: true);

        // Every kind of evidence survives being stored.
        var stored = ScoreExplanation.Encode(result);
        Assert.StartsWith("{\"format\":1,", Encoding.UTF8.GetString(stored), StringComparison.Ordinal);
        Assert.Equivalent(result, ScoreExplanation.Decode(stored), strict: true);
    }

    [Fact]
    public void AnExplanationStoredBeforeProfilesStillReads()
    {
        const string Stored = """
            {"format":1,"score":20,"excluded":false,"curated":false,"gap":40,"knockouts":[],"factors":[{"id":"mode","type":"workMode","value":1,"points":20,"max":20,"lost":0,"missing":false,"evidence":{"matches":[],"workplace":"remote","annualSalary":null,"currency":null,"hours":null,"company":null}}],"reasons":[]}
            """;
        var result = ScoreExplanation.Decode(Encoding.UTF8.GetBytes(Stored));
        var factor = Assert.Single(result.Factors);
        Assert.Equal(("remote", null, null, null, null), (factor.Evidence.Workplace, factor.Evidence.Title, factor.Evidence.Avoided, factor.Evidence.Level, factor.Evidence.Locations));
        Assert.Equal(Stored, Encoding.UTF8.GetString(ScoreExplanation.Encode(result)));
    }

    private static ScoreResult Score(ProfileDocument profile, ScoringInput posting, TitleFit atLeast = TitleFit.Partial, int below = 0)
    {
        var rules = new RuleSetDocument(1, "Profile", 60, [],
            [
                new TitleMatchKnockout("title", atLeast, "Another kind of job"),
                new AvoidTitlesKnockout("avoid", "A title to avoid"),
                new LevelRangeKnockout("level", 1, below, "Another level"),
                new WorkModesKnockout("mode", "Another work mode"),
                new PlacesKnockout("place", "Another place"),
            ],
            [new AgeFactor("fresh", 100, new DecayFunction(DecayShape.Exp, 0, 6, 48, 0.5), new MissingPolicy(MissingMode.Neutral, null))]);
        return Scorer.Score(ScoringPlan.Compile(rules), CompiledProfile.Compile(profile), posting, _asOf);
    }

    private static bool Excluded(ScoreResult result, string id) => result.Knockouts.Any(k => k.Id == id);
}
