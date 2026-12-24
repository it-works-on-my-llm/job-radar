using System.Text;
using JobRadar.Data;
using JobRadar.Rating;
using Microsoft.Data.Sqlite;

namespace JobRadar.Rating.Tests;

// The starter rules on synthetic postings, worked by hand. Factors in order: fresh (age, 40: full for 6 hours, then
// halving every 48), mode (workMode, 25), pay (salary, 15: USD mid on [[40000, 0], [80000, 0.6], [150000, 1]]) and
// benefits (textConcepts, 20: x/(x + 2) over title and description matches). Missing data is neutral: 0.5, or 0.4 for pay.
public sealed class DefaultRuleSetTests
{
    private static readonly DateTimeOffset _asOf = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    // A remote posting just published with no salary and no benefit terms; each case changes what it tests.
    private static readonly ScoringInput _base = new("Software Engineer", "Build and ship things.", null, "remote", null, null, null, null, _asOf);

    // The eight golden cases, in the golden file's order.
    private static readonly (string Name, ScoringInput Input)[] _cases =
    [
        ("remote-paid-benefits", _base with
        {
            EffectiveAt = _asOf.AddHours(-3), SalaryMin = 10_000_000, SalaryMax = 14_000_000, SalaryCurrency = "USD", SalaryPeriod = "year",
            Description = "Benefits include health insurance and paid time off.",
        }),
        ("two-days-hybrid", _base with { EffectiveAt = _asOf.AddHours(-54), Workplace = "hybrid" }),
        ("fresh-onsite", _base with { Workplace = "onsite" }),
        ("fresh-hybrid", _base with { Workplace = "hybrid" }),
        ("salary-in-eur", _base with { SalaryMin = 10_000_000, SalaryMax = 14_000_000, SalaryCurrency = "EUR", SalaryPeriod = "year" }),
        ("hourly-usd", _base with { SalaryMin = 5_000, SalaryCurrency = "USD", SalaryPeriod = "hour" }),
        ("no-workplace", _base with { Workplace = null }),
        ("benefits-repeated", _base with { Title = "Software Engineer, PTO", Description = "Paid Time Off from day one. Paid Time Off grows with tenure." }),
    ];

    private static readonly Lazy<ScoringPlan> _plan = new(() => ScoringPlan.Compile(DefaultRuleSet.Load()));

    [Fact]
    public void TheEmbeddedRulesLoadCleanly()
    {
        var rules = DefaultRuleSet.Load();
        Assert.Empty(RuleSet.Validate(rules));
        Assert.Equal(("Starter", 60.0, 100.0), (rules.Name, rules.Threshold ?? 0, rules.Factors?.Sum(f => f?.MaxPoints ?? 0) ?? 0));
    }

    [Theory]
    // 3 h is inside the 6 h offset: 40. Remote 25. Mid 120,000: 0.6 + 0.4 × 40,000/70,000 = 0.828571, × 15 = 12.43.
    // Two terms in the description: 2/(2 + 2) × 20 = 10. 87.43, Curated.
    [InlineData(0, new double[] { 40, 25, 12.43, 10 }, 87.43, true, 0)]
    // 54 h is one scale past the offset: 20. Hybrid 0.7 × 25 = 17.5. No salary: 0.4 × 15 = 6. No terms: 0. 43.5, gap 16.5.
    [InlineData(1, new double[] { 20, 17.5, 6, 0 }, 43.5, false, 16.5)]
    // Onsite 0.4 × 25 = 10: 40 + 10 + 6 = 56, gap 4.
    [InlineData(2, new double[] { 40, 10, 6, 0 }, 56, false, 4)]
    // Hybrid 17.5: 40 + 17.5 + 6 = 63.5, Curated.
    [InlineData(3, new double[] { 40, 17.5, 6, 0 }, 63.5, true, 0)]
    // EUR isn't the factor's currency, so pay is missing: 6. 40 + 25 + 6 = 71.
    [InlineData(4, new double[] { 40, 25, 6, 0 }, 71, true, 0)]
    // $50 an hour × 2080 = 104,000 a year: 0.6 + 0.4 × 24,000/70,000 = 0.737143, × 15 = 11.06. 40 + 25 + 11.06 = 76.06.
    [InlineData(5, new double[] { 40, 25, 11.06, 0 }, 76.06, true, 0)]
    // No workplace extracted: neutral 0.5 × 25 = 12.5. 40 + 12.5 + 6 = 58.5, gap 1.5.
    [InlineData(6, new double[] { 40, 12.5, 6, 0 }, 58.5, false, 1.5)]
    // "PTO" in the title (weight 1) and "Paid Time Off" twice in the description (1 each): x = 3, 3/5 × 20 = 12.
    // 40 + 25 + 6 + 12 = 83.
    [InlineData(7, new double[] { 40, 25, 6, 12 }, 83, true, 0)]
    public void GoldenCases(int index, double[] points, double score, bool curated, double gap)
    {
        var result = Score(_cases[index].Input);
        Assert.Equal(points, result.Factors.Select(f => Math.Round(f.Points, 2, MidpointRounding.AwayFromZero)));
        Assert.Equal((score, curated, gap), (result.Score, result.Curated, result.Gap));
    }

    [Fact]
    public void MissingInputsAreMarked()
    {
        Assert.Equal([false, false, true, false], Score(_cases[4].Input).Factors.Select(f => f.Missing));
        Assert.Equal([false, true, true, false], Score(_cases[6].Input).Factors.Select(f => f.Missing));
        Assert.Equal(3, Score(_cases[7].Input).Factors[3].Evidence.Matches.Count);
    }

    [Fact]
    public void ExplanationsMatchTheGoldenFile()
    {
        // One line per case: "name": explanation. Updating the file is a deliberate commit; there's no update switch.
        var actual = new StringBuilder("{\n");
        for (var i = 0; i < _cases.Length; i++)
        {
            actual.Append("  \"").Append(_cases[i].Name).Append("\": ").Append(Encoding.UTF8.GetString(ScoreExplanation.Encode(Score(_cases[i].Input))))
                .Append(i < _cases.Length - 1 ? ",\n" : "\n");
        }

        var bytes = Encoding.UTF8.GetBytes(actual.Append("}\n").ToString());
        var golden = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Golden", "default-rules.golden.json"));
        if (!bytes.AsSpan().SequenceEqual(golden))
        {
            var path = Path.Combine(Directory.CreateTempSubdirectory("jobradar-golden-").FullName, "default-rules.golden.json");
            File.WriteAllBytes(path, bytes);
            Assert.Fail($"The explanations differ from Golden/default-rules.golden.json; the actual output is in {path}");
        }
    }

    [Fact]
    public async Task InstallsOnlyIntoAnEmptyDatabase()
    {
        await using var db = await TempStore.CreateAsync();
        var installed = await DefaultRuleSet.EnsureInstalledAsync(db.Scores, _asOf, TestContext.Current.CancellationToken);
        var again = await DefaultRuleSet.EnsureInstalledAsync(db.Scores, _asOf.AddDays(1), TestContext.Current.CancellationToken);

        Assert.Equal((1L, 1L), (installed, again));
        Assert.Equal(new RuleSetVersion(1, "Starter", Encoding.UTF8.GetString(DefaultRuleSet.Document)), db.Scores.GetActiveRuleSet());
        Assert.Equal(1, db.Count());
    }

    [Fact]
    public async Task AnyExistingVersionIsLeftAlone()
    {
        await using var db = await TempStore.CreateAsync();
        var mine = await db.Scores.AddRuleSetVersionAsync("Mine", RuleSetTests.Valid, _asOf, TestContext.Current.CancellationToken);

        // Inactive: still the user's, so nothing is installed or activated.
        Assert.Null(await DefaultRuleSet.EnsureInstalledAsync(db.Scores, _asOf, TestContext.Current.CancellationToken));
        Assert.Equal(1, db.Count());

        await db.Scores.ActivateRuleSetVersionAsync(mine, TestContext.Current.CancellationToken);
        Assert.Equal(mine, await DefaultRuleSet.EnsureInstalledAsync(db.Scores, _asOf, TestContext.Current.CancellationToken));
        Assert.Equal(("Mine", 1L), (db.Scores.GetActiveRuleSet()?.Name, db.Count()));
    }

    private static ScoreResult Score(ScoringInput input) => Scorer.Score(_plan.Value, CompiledProfile.Empty, input, _asOf);

    // A migrated database in a fresh temp folder, deleted on dispose.
    private sealed class TempStore(string folder, WriterService writer, DatabaseReader reader) : IAsyncDisposable
    {
        public ScoreStore Scores { get; } = new(writer, reader);

        public static async Task<TempStore> CreateAsync()
        {
            var folder = Directory.CreateTempSubdirectory("jobradar-default-rules-").FullName;
            var path = Path.Combine(folder, "test.db");
            Migrator.Migrate(path, Path.Combine(folder, "backups"), _asOf);
            return await Task.FromResult(new TempStore(folder, new WriterService(path), new DatabaseReader(path)));
        }

        public long Count() => reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM rule_set_version;") ?? 0);

        public async ValueTask DisposeAsync()
        {
            await writer.DisposeAsync();
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }
}
