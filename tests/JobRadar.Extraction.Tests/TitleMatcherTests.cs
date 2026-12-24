using JobRadar.Extraction.Titles;

namespace JobRadar.Extraction.Tests;

public sealed class TitleMatcherTests
{
    private static readonly string[] _fields =
        ["software", "operations", "sales", "marketing", "nursing", "teaching", "trades", "retail", "finance", "legal"];

    // Made-up titles, with each fit worked out by hand from the matching rules, not copied from a run.
    public static TheoryData<string, string, string, TitleFit> Pairs()
    {
        var pairs = new TheoryData<string, string, string, TitleFit>();
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Data", "title-pairs.tsv")).Skip(1))
        {
            var columns = line.Split('\t');
            pairs.Add(columns[0], columns[1], columns[2], Enum.Parse<TitleFit>(columns[3], ignoreCase: true));
        }

        return pairs;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void TitlesFitAsTheTableSays(string field, string wanted, string posting, TitleFit fit)
    {
        Assert.NotEmpty(field);
        Assert.Equal(fit, new TitleMatcher([wanted]).Match(posting).Fit);
    }

    [Fact]
    public void TheTableCoversEveryFieldWithAtLeast120Pairs()
    {
        var rows = Pairs().Select(row => row.Data).ToList();
        Assert.True(rows.Count >= 120, $"{rows.Count} pairs");
        Assert.Empty(_fields.Except(rows.Select(r => r.Item1)));
        Assert.Equal(rows.Count, rows.Select(r => (r.Item2, r.Item3)).Distinct().Count());
    }

    [Fact]
    public void AStrongMatchBeatsAnEarlierPartialOneThenTheFirstInTheListWins()
    {
        var matcher = new TitleMatcher(["Revenue Operations Analyst", "Revenue Operations Manager", "Operations Manager"]);
        Assert.Equal((TitleFit.Strong, "Revenue Operations Manager"), Best("Senior Manager, RevOps"));
        Assert.Equal((TitleFit.Strong, "Operations Manager"), Best("Operations Manager"));
        Assert.Equal((TitleFit.Partial, "Revenue Operations Analyst"), Best("Revenue Operations Specialist"));

        (TitleFit Fit, string? Wanted) Best(string title) => matcher.Match(title) is var match ? (match.Fit, match.Wanted) : default;
    }

    [Fact]
    public void AMatchSaysWhichWordsMatchedAndDiffered()
    {
        var matcher = new TitleMatcher(["Revenue Operations Analyst"]);
        var partial = matcher.Match("RevOps Specialist");
        Assert.Equal(["revenue", "operations"], partial.Matched);
        Assert.Equal(["analyst", "specialist"], partial.Differed);

        var other = matcher.Match("Assistant to the Revenue Operations Analyst");
        Assert.Equal((TitleFit.Partial, 3), (other.Fit, other.Matched.Count));
        Assert.Equal(["assistant"], other.Differed);

        // With several parts, the first one's role word is named.
        Assert.Equal(["analyst", "specialist"], matcher.Match("RevOps Specialist / Trainer").Differed);

        var strong = matcher.Match("Senior Analyst, Revenue Operations");
        Assert.Equal(["revenue", "operations", "analyst"], strong.Matched);
        Assert.Empty(strong.Differed);
        Assert.Equal(TitleMatch.None, matcher.Match("Data Analyst"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-")]
    [InlineData("🚀 ***")]
    [InlineData("of the")]
    [InlineData("2027")]
    public void ATitleWithoutWordsNeverMatches(string title)
    {
        Assert.Equal(TitleMatch.None, new TitleMatcher([title]).Match(title));
        Assert.Equal(TitleMatch.None, new TitleMatcher([title]).Match("Software Engineer"));
        Assert.Equal(TitleMatch.None, new TitleMatcher(["Software Engineer"]).Match(title));
    }

    [Fact]
    public void NoWantedTitlesMatchNothing() => Assert.Equal(TitleMatch.None, new TitleMatcher([]).Match("Software Engineer"));

    [Fact]
    public void AVeryLongTitleStillMatches()
    {
        var words = string.Join(' ', Enumerable.Repeat("staff nurse, payments", 5000));
        Assert.Equal(TitleFit.Strong, new TitleMatcher(["Software Engineer"]).Match($"Software Engineer, {words}").Fit);
        Assert.Equal(TitleFit.None, new TitleMatcher(["Software Engineer"]).Match(words).Fit);
    }
}
