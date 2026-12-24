using System.Text;
using System.Text.RegularExpressions;

namespace JobRadar.Rating.Tests;

public sealed class UsingGuideTests
{
    [Fact]
    public void TheRulesExampleIsValidAndLeavesOutTheCompany()
    {
        const string Before = "\"knockouts\": [],";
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
}
