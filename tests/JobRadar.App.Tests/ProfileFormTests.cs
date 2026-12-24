using JobRadar.App.ViewModels;
using JobRadar.Rating;

namespace JobRadar.App.Tests;

public sealed class ProfileFormTests
{
    private static readonly ProfileForm _empty = new("", "", "");

    [Fact]
    public void EveryFieldTurnsIntoAProfileAndBack()
    {
        var form = new ProfileForm(Lines("Registered Nurse", "Staff Nurse"), "sales", Lines("Columbus, OH", "Ohio"));
        var document = form.ToDocument();

        Assert.Equivalent(new ProfileDocument(1, ["Registered Nurse", "Staff Nurse"], ["sales"], Places: ["Columbus, OH", "Ohio"]), document, strict: true);
        Assert.Empty(Profile.Validate(document));
        Assert.Equal(form, ProfileForm.From(document));
    }

    [Fact]
    public void AnEmptyFormIsAnEmptyProfile()
    {
        Assert.Equal(Profile.Encode(new(1)), Profile.Encode((_empty with { Titles = " \n\n" }).ToDocument()));
        Assert.Equal(_empty, ProfileForm.From(new(1)));
    }

    [Fact]
    public void EachProblemNamesItsFieldAndLineAsTyped()
    {
        // Blank lines count, as the box shows them.
        var form = _empty with
        {
            Titles = "Nurse\n\n  ---\nnurse\n" + new string('x', 101),
            AvoidTitles = "sales\r\n\r\nSales",
            Places = "\nAnywhere",
        };

        Assert.Equal(
            [
                "Job titles, line 3: has no words.",
                "Job titles, line 4: \"nurse\" is listed twice.",
                "Job titles, line 5: has 101 characters; the limit is 100.",
                "Titles to avoid, line 3: \"Sales\" is listed twice.",
                "Places, line 2: doesn't name a place.",
            ],
            form.InWords(Profile.Validate(form.ToDocument())));
    }

    [Fact]
    public void TooManyEntriesSaysHowManyThereAre()
    {
        var form = _empty with
        {
            Titles = Lines([.. Enumerable.Range(1, 21).Select(i => $"Nurse {i}x")]),
            AvoidTitles = Lines([.. Enumerable.Range(1, 51).Select(i => $"word{i}")]),
            Places = Lines([.. Enumerable.Range(1, 21).Select(i => $"Springfield {i}")]),
        };

        Assert.Equal(
            ["Job titles: there are 21, and the limit is 20.", "Titles to avoid: there are 51, and the limit is 50.", "Places: there are 21, and the limit is 20."],
            form.InWords(Profile.Validate(form.ToDocument())));
    }

    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);
}
