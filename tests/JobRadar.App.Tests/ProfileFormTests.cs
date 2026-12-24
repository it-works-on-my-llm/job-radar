using System.Globalization;
using JobRadar.App.ViewModels;
using JobRadar.Rating;

namespace JobRadar.App.Tests;

public sealed class ProfileFormTests : IDisposable
{
    private static readonly ProfileForm _empty = new("", "", 0, 0, false, false, false, "", "", "USD", 0);

    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public ProfileFormTests() => Use("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _culture;

    [Fact]
    public void EveryFieldTurnsIntoAProfileAndBack()
    {
        var form = new ProfileForm(Lines("Registered Nurse", "Staff Nurse"), "sales", 2, 5, true, false, true, Lines("Columbus, OH", "Ohio"), "42.50", "USD", 4);
        var document = form.ToDocument();

        Assert.Equivalent(
            new ProfileDocument(1, ["Registered Nurse", "Staff Nurse"], ["sales"], new("junior", "lead"), ["remote", "onsite"], ["Columbus, OH", "Ohio"], new(42.5m, "USD", "hour")),
            document, strict: true);
        Assert.Empty(Profile.Validate(document));
        Assert.Equal(form with { PayAmount = "42.5" }, ProfileForm.From(document));
    }

    [Fact]
    public void AnEmptyFormIsAnEmptyProfile()
    {
        Assert.Equal(Profile.Encode(new(1)), Profile.Encode((_empty with { Titles = " \n\n", PayAmount = " ", PayCurrency = "EUR" }).ToDocument()));
        Assert.Equal(_empty, ProfileForm.From(new(1)));
    }

    [Fact]
    public void ARangeCanBeOpenAtEitherEnd()
    {
        Assert.Equal(new LevelRange("intern", null), (_empty with { LevelFrom = 1 }).ToDocument().Levels);
        Assert.Equal(new LevelRange(null, "executive"), (_empty with { LevelTo = 8 }).ToDocument().Levels);
        Assert.Equal(Profile.Levels.Count + 1, ProfileForm.LevelNames.Count);
    }

    [Theory]
    [InlineData("en-US", "60000", 60000.0)]
    [InlineData("en-US", "60,000", 60000.0)]
    [InlineData("en-US", " 1,234,567.5 ", 1234567.5)]
    [InlineData("de-DE", "60.000", 60000.0)]
    [InlineData("de-DE", "21,50", 21.5)]
    [InlineData("de-DE", "1.234,5", 1234.5)]
    [InlineData("fr-FR", "60 000", 60000.0)]
    [InlineData("en-IN", "12,34,567", 1234567.0)]
    [InlineData("de-CH", "60'000", 60000.0)]
    // Another culture's way of writing it isn't guessed at.
    [InlineData("en-US", "21,50", null)]
    [InlineData("en-US", "6,0000", null)]
    [InlineData("de-DE", "21.50", null)]
    [InlineData("en-US", "sixty", null)]
    [InlineData("en-US", "$60,000", null)]
    [InlineData("en-US", "-5", null)]
    public void PayIsReadInThePersonsOwnCulture(string culture, string typed, double? amount)
    {
        Use(culture);
        var pay = (_empty with { PayAmount = typed }).ToDocument().Pay;

        Assert.NotNull(pay);
        Assert.Equal((decimal?)amount, pay.Minimum);
    }

    [Fact]
    public void PayIsStoredTheSameInEveryCultureAndTheCurrencyInCapitals()
    {
        Use("de-DE");
        var document = (_empty with { PayAmount = "21,50", PayCurrency = " eur ", PayPeriod = 4 }).ToDocument();

        Assert.Equal("""{"schemaVersion":1,"pay":{"minimum":21.50,"currency":"EUR","period":"hour"}}""", Profile.Encode(document));
        Assert.Equal("21,5", ProfileForm.From(document).PayAmount);
        Assert.Equal(("EUR", ""), (ProfileForm.From(new(1)).PayCurrency, ProfileForm.From(new(1)).PayAmount));
        Use("");
        Assert.Equal("USD", ProfileForm.From(new(1)).PayCurrency);
    }

    [Fact]
    public void EachProblemNamesItsFieldAndLineAsTyped()
    {
        // Blank lines count, as the box shows them.
        var form = _empty with
        {
            Titles = "Nurse\n\n  ---\nnurse\n" + new string('x', 101),
            AvoidTitles = "sales\r\n\r\nSales",
            LevelFrom = 5,
            LevelTo = 2,
            Places = "\nAnywhere",
            PayAmount = "0",
            PayCurrency = "dollars",
        };

        Assert.Equal(
            [
                "Job titles, line 3: has no words.",
                "Job titles, line 4: \"nurse\" is listed twice.",
                "Job titles, line 5: has 101 characters; the limit is 100.",
                "Titles to avoid, line 3: \"Sales\" is listed twice.",
                "Level: \"From\" is above \"To\".",
                "Places, line 2: doesn't name a place.",
                "Least pay: enter a number above 0, such as 60,000, or leave it empty.",
                "Least pay: the currency must be three letters, such as USD.",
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

    private static void Use(string culture) => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
}
