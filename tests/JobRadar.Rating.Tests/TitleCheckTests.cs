using JobRadar.Data;

namespace JobRadar.Rating.Tests;

public sealed class TitleCheckTests
{
    private static readonly ProfileDocument _engineer = new(1, ["Software Engineer"]);

    [Fact]
    public void EachTitleCountsWhatFitsItAndWhatIsRelated()
    {
        var check = TitleCheck.Run(
            new(1, ["Revenue Operations Analyst", "Operations Analyst", "ICU Ninja", "!!!"]),
            Titles("Senior Revenue Operations Analyst", "Analyst, Revenue Operations", "Revenue Operations Specialist", "Baker"));

        // A posting counts for every title it fits.
        Assert.Equal([new("Revenue Operations Analyst", 2, 1), new("Operations Analyst", 2, 0), new("ICU Ninja", 0, 0), new("!!!", 0, 0)], check.Titles);
        Assert.Equal(4, check.Postings);
    }

    [Theory]
    [InlineData("Registered Nurse", "ICU Nurse", "ICU Nurse")]
    [InlineData("Software Engineer", "Senior Backend Engineer - Payments, Remote", "Backend Engineer")]
    [InlineData("Marketing Director", "Head of Marketing", "Head of Marketing")]
    [InlineData("Marketing Director", "Director of Brand", "Director of Brand")]
    // The first part that isn't a workplace, a place or the company.
    [InlineData("Software Engineer", "Remote - Backend Engineer", "Backend Engineer")]
    [InlineData("Software Engineer", "Hybrid, NY: Backend Engineer", "Backend Engineer")]
    [InlineData("Software Engineer", "Columbus | Backend Engineer", "Backend Engineer")]
    [InlineData("Software Engineer", "Example Systems: Backend Engineer", "Backend Engineer")]
    // A department first, and a role that means little by itself.
    [InlineData("Software Engineer", "Payments - Backend Engineer", "Backend Engineer")]
    [InlineData("Software Engineer", "Senior Engineer, Backend (Payments)", "Engineer, Backend")]
    [InlineData("Software Engineer", "Engineer, Columbus", "Engineer")]
    [InlineData("Développeur Logiciel", "Développeur Web Senior", "Développeur Web")]
    [InlineData("Инженер Данных", "Старший Инженер Качества", "Старший Инженер Качества")]
    public void ASuggestionIsTheJobAsWritten(string wanted, string posting, string suggested) =>
        Assert.Equal([new(suggested, 1)], TitleCheck.Run(new(1, [wanted]), [new(posting, "Example Systems, Inc.", """["Columbus, OH","Remote"]""")]).Suggestions);

    [Theory]
    [InlineData("Senior Software Engineer")]
    [InlineData("Baker")]
    [InlineData("Baker - Software Team")]
    [InlineData("Assistant to the Software Engineer")]
    [InlineData("Software Engineering Intern")]
    [InlineData("ソフトウェアエンジニア")]
    [InlineData("- - -")]
    public void ATitleThatFitsOrHasNothingInCommonIsNotSuggested(string posting) => Assert.Empty(TitleCheck.Run(_engineer, Titles(posting)).Suggestions);

    [Fact]
    public void ATitleToAvoidIsNotSuggested() =>
        Assert.Equal(
            ["Backend Engineer"],
            Names(_engineer with { AvoidTitles = ["Sales", "--"] }, "Sales Engineer", "Backend Engineer, Sales Tools", "Backend Engineer"));

    [Fact]
    public void AKnownLevelOutsideTheRangeIsNotSuggestedButOneStepAboveIs()
    {
        var profile = _engineer with { Levels = new("mid", "senior") };

        Assert.Equal(["Data Engineer", "Platform Engineer", "Test Engineer"], Names(profile, "Junior Backend Engineer", "Principal Cloud Engineer", "Lead Data Engineer", "Platform Engineer", "Mid-Level Test Engineer"));

        // A range that's the wrong way round isn't used.
        Assert.Equal(["Backend Engineer"], Names(_engineer with { Levels = new("senior", "junior") }, "Junior Backend Engineer"));
    }

    [Fact]
    public void SpellingsOfOneJobAreCountedTogetherUnderTheMostCommon() =>
        Assert.Equal(
            [new("Backend Engineer", 5)],
            TitleCheck.Run(_engineer, Titles("back-end engineer", "Senior Backend Engineer", "Backend Engineer II", "Backend Engineers", "Engineer, Backend")).Suggestions);

    [Fact]
    public void TheClosestComeFirstThenTheMostCommonThenByName()
    {
        var profile = new ProfileDocument(1, ["Clinical Data Analyst"]);

        // The word naming the job counts most, then the number of words, the number of postings and the name.
        Assert.Equal(
            ["Data Quality Analyst", "Risk Analyst", "Budget Analyst", "credit Analyst", "Clinical Trial Manager", "Clinical Nurse"],
            Names(profile, "Clinical Nurse", "Clinical Trial Manager", "Clinical Trial Manager", "credit Analyst", "Budget Analyst", "Risk Analyst", "Risk Analyst", "Data Quality Analyst"));
    }

    [Fact]
    public void ThereAreAtMostEightAndNoneOnceTheProfileIsFull()
    {
        string[] postings = [.. Enumerable.Range('A', 10).Select(letter => $"{(char)letter}{(char)letter} Engineer")];
        Assert.Equal(postings[..8], Names(_engineer, postings));

        var full = new ProfileDocument(1, [.. Enumerable.Range(1, Profile.MaxTitles).Select(i => $"Engineer Kind{i}")]);
        Assert.Empty(Names(full, postings));

        // A name too long for a profile can't be added.
        Assert.Empty(Names(_engineer, new string('x', Profile.MaxLength) + " Engineer"));
    }

    [Fact]
    public void WithoutTitlesOrPostingsThereIsNothing()
    {
        Assert.Equivalent(new TitleCheck([], [], 1), TitleCheck.Run(new(1), Titles("Nurse")), strict: true);
        Assert.Equivalent(new TitleCheck([new("Software Engineer", 0, 0)], [], 0), TitleCheck.Run(_engineer, []), strict: true);
        Assert.Equal([new("ICU Nurse", 1)], TitleCheck.Run(new(1, ["Nurse Educator"]), [new("ICU Nurse", null, "not json")]).Suggestions);
    }

    private static IReadOnlyList<PostingTitle> Titles(params string[] titles) => [.. titles.Select(title => new PostingTitle(title))];

    private static List<string> Names(ProfileDocument profile, params string[] titles) => [.. TitleCheck.Run(profile, Titles(titles)).Suggestions.Select(s => s.Title)];
}
