using System.Text;
using System.Text.RegularExpressions;

namespace JobRadar.Rating.Tests;

public sealed class UsingGuideTests
{
    [Fact]
    public void TheRulesExampleIsValidAndLeavesOutTheCompany()
    {
        const string Before = "\"knockouts\": [";
        var guide = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "using.md")).ReplaceLineEndings("\n");
        var starter = Encoding.UTF8.GetString(DefaultRuleSet.Document);
        Assert.Single(Regex.Matches(starter, Regex.Escape(Before)));
        Assert.Contains($"```\n   {Before}\n", guide, StringComparison.Ordinal);

        // Follows the guide's steps: the one JSON example replaces that line of the starter rules.
        var example = Assert.Single(Regex.Matches(guide, @"```json\n(.*?)```", RegexOptions.Singleline)).Groups[1].Value;
        var rules = RuleSet.Load(Encoding.UTF8.GetBytes(starter.Replace(Before, example, StringComparison.Ordinal)));

        ScoreResult Score(string company) =>
            Scorer.Score(ScoringPlan.Compile(rules), CompiledProfile.Empty, new("Engineer", "", company, "remote", null, null, null, null, null), DateTimeOffset.UnixEpoch);
        Assert.True(Score("Example Co").Excluded);
        Assert.False(Score("Sample Labs").Excluded);
    }

    [Fact]
    public void AnEmptyProfileGivesTheLowestScoreTheGuideSays()
    {
        var guide = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "using.md")).ReplaceLineEndings(" ");
        var old = new ScoringInput("Baker", "", null, null, null, null, null, null, DateTimeOffset.UnixEpoch);
        var result = Scorer.Score(ScoringPlan.Compile(DefaultRuleSet.Load()), CompiledProfile.Empty, old, DateTimeOffset.UnixEpoch.AddYears(1));

        Assert.Equal((77, true), (Math.Round(result.Score, 2), result.Curated));
        Assert.Contains("every posting scores at least 77, so it's in Curated.", guide, StringComparison.Ordinal);
    }

    [Fact]
    public void TheExampleProfilesWorkAsTheGuideSays()
    {
        var rows = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "using.md")).Select(line => line.Split('|', StringSplitOptions.TrimEntries)).Where(cells => cells.Length == 5).ToList();
        foreach (var (column, levels, fits) in new[] { (2, new LevelRange("intern", "junior"), "Graduate Nurse - Nights"), (3, new LevelRange("director", "vp"), "Head of Marketing, EMEA") })
        {
            string[] Cell(string field) => rows.Single(cells => cells[1] == field)[column].Split(", ");
            var profile = new ProfileDocument(1, Cell("Job titles"), Cell("Titles to avoid"), levels, Places: [string.Join(", ", Cell("Places"))]);
            var comparison = CompiledProfile.Compile(profile).Compare(new(fits, "", null, null, null, null, null, null, null));

            Assert.Equal((Extraction.Titles.TitleFit.Strong, null), (comparison.Title?.Fit, comparison.Avoided));
            Assert.True(comparison.Level is null or { StepsOutside: 0 });
        }
    }
}
