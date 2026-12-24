using System.Text;
using JobRadar.Data;
using JobRadar.Rating;
using Microsoft.Data.Sqlite;

namespace JobRadar.Rating.Tests;

// The starter rules on made-up people and postings, every point worked by hand.
public sealed class DefaultRuleSetTests
{
    private static readonly DateTimeOffset _asOf = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    // Seven made-up people. Points in order: title 30 (strong 1, partial 0.5), level 20 (1 inside the range, 0.3 one step
    // above, 0.6 unknown), fresh 15 (full for 6 hours, then halving every 48: 7.5 at 54 h, 3.75 at 102 h), mode 15 (1
    // wanted, 0.6 unknown), pay 12 (0.7 at the minimum, 1 from 1.2 times it, 0.5 unknown) and benefits 8 (x / (x + 2) for x
    // mentions). A part whose profile field isn't set gets all its points.
    private static readonly Dictionary<string, ProfileDocument> _people = new()
    {
        ["operations analyst"] = new(1, ["Operations Analyst"], Levels: new("junior", "mid"), WorkModes: ["remote", "hybrid"], Places: ["Springfield, IL"], Pay: new(60_000, "USD", "year")),
        ["staff software engineer"] = new(1, ["Staff Software Engineer"], Levels: new("senior", "lead"), WorkModes: ["remote"]),
        ["registered nurse"] = new(1, ["RN"], WorkModes: ["onsite"], Places: ["Springfield"], Pay: new(40, "USD", "hour")),
        ["marketing director"] = new(1, ["Marketing Director", "VP Marketing", "Chief Marketing Officer"], Levels: new("director", "vp")),
        ["new graduate developer"] = new(1, ["Software Developer", "Software Engineer"], Levels: new("intern", "junior")),
        ["teacher changing careers"] = new(1, ["Math Teacher", "Instructional Designer"], ["substitute"], new("junior", "mid")),
        ["empty profile"] = new(1),
    };

    // A posting published just now that gives nothing but its title; each case adds what it tests.
    private static readonly ScoringInput _base = new("", "", null, null, null, null, null, null, _asOf);

    private static readonly (string Person, string Case, ScoringInput Posting, double[] Points, string? Knockout)[] _cases =
    [
        // Mid is in the range. $66,000 is 1.1 × the minimum: 0.85 × 12 = 10.2. Two mentions: 2/4 × 8 = 4. 94.2.
        ("operations analyst", "suitable", _base with { Title = "Business Operations Analyst II", Workplace = "hybrid", Locations = ["Springfield, IL"], EffectiveAt = _asOf.AddHours(-3), SalaryMin = 6_000_000, SalaryMax = 7_200_000, SalaryCurrency = "USD", SalaryPeriod = "year", Description = "Health insurance and paid time off." }, [30, 20, 15, 15, 10.2, 4], null),
        // No shared word but the level: title 0. $150,000 is 2.5 × the minimum: 12.
        ("operations analyst", "wrong kind", _base with { Title = "Software Engineer II", Workplace = "remote", SalaryMin = 15_000_000, SalaryCurrency = "USD", SalaryPeriod = "year" }, [0, 20, 15, 15, 12, 0], "other-job"),
        // Lead is two steps above mid: 0. No pay: 6.
        ("operations analyst", "wrong level", _base with { Title = "Lead Operations Analyst", Workplace = "remote" }, [30, 0, 15, 15, 6, 0], "other-level"),
        // Senior is one step above: 0.3 × 20 = 6. 54 h: 7.5. Euros can't be compared with dollars: 6. 64.5.
        ("operations analyst", "one step above", _base with { Title = "Senior Operations Analyst", Workplace = "remote", EffectiveAt = _asOf.AddHours(-54), SalaryMin = 9_000_000, SalaryCurrency = "EUR", SalaryPeriod = "year" }, [30, 6, 7.5, 15, 6, 0], null),
        // Level, mode and pay unknown: 12, 9 and 6. 72.
        ("operations analyst", "few details", _base with { Title = "Operations Analyst" }, [30, 12, 15, 9, 6, 0], null),
        ("operations analyst", "another city", _base with { Title = "Operations Analyst", Workplace = "hybrid", Locations = ["Shelbyville"] }, [30, 12, 15, 15, 6, 0], "other-place"),
        // The same place written out, and a city of the same name in another state.
        ("operations analyst", "state written out", _base with { Title = "Operations Analyst", Workplace = "hybrid", Locations = ["Springfield, Illinois"] }, [30, 12, 15, 15, 6, 0], null),
        ("operations analyst", "another state", _base with { Title = "Operations Analyst", Workplace = "hybrid", Locations = ["Springfield, MA"] }, [30, 12, 15, 15, 6, 0], "other-place"),
        ("operations analyst", "on-site", _base with { Title = "Operations Analyst", Workplace = "onsite", Locations = ["Springfield"] }, [30, 12, 15, 0, 6, 0], "other-mode"),

        // No minimum pay set: 12. "PTO" in the title and twice in the text: 3/5 × 8 = 4.8. 96.8.
        ("staff software engineer", "suitable", _base with { Title = "Staff Software Engineer, Platform (PTO)", Workplace = "remote", Description = "PTO from day one. More PTO with tenure." }, [30, 20, 15, 15, 12, 4.8], null),
        // "Engineer" alone is only the role word: title 0.
        ("staff software engineer", "wrong kind", _base with { Title = "Senior Mechanical Engineer", Workplace = "remote", SalaryMin = 25_000_000, SalaryCurrency = "USD", SalaryPeriod = "year" }, [0, 20, 15, 15, 12, 0], "other-job"),
        // Junior is two steps below senior: 0.
        ("staff software engineer", "wrong level", _base with { Title = "Junior Software Engineer", Workplace = "remote" }, [30, 0, 15, 15, 12, 0], "other-level"),
        // Principal is one step above lead: 6. 78.
        ("staff software engineer", "one step above", _base with { Title = "Principal Software Engineer", Workplace = "remote" }, [30, 6, 15, 15, 12, 0], null),
        ("staff software engineer", "few details", _base with { Title = "Software Engineer" }, [30, 12, 15, 9, 12, 0], null),
        ("staff software engineer", "hybrid", _base with { Title = "Senior Software Engineer", Workplace = "hybrid" }, [30, 20, 15, 0, 12, 0], "other-mode"),

        // No levels set: 20. $44 to $52 an hour is $48, 1.2 × the minimum: 12. One mention: 1/3 × 8 = 2.67. 94.67.
        ("registered nurse", "suitable", _base with { Title = "Registered Nurse - ICU", Workplace = "onsite", Locations = ["Springfield"], SalaryMin = 4_400, SalaryMax = 5_200, SalaryCurrency = "USD", SalaryPeriod = "hour", Description = "Pension from your first day." }, [30, 20, 15, 15, 12, 2.67], null),
        ("registered nurse", "wrong kind", _base with { Title = "Physical Therapist", Workplace = "onsite", Locations = ["Springfield"], SalaryMin = 7_000, SalaryCurrency = "USD", SalaryPeriod = "hour" }, [0, 20, 15, 15, 12, 0], "other-job"),
        // No levels wanted, so no level is wrong. $36 is 0.9 × the minimum: 0.35 × 12 = 4.2. 84.2.
        ("registered nurse", "a higher level", _base with { Title = "Lead Registered Nurse", Workplace = "onsite", Locations = ["Springfield"], SalaryMin = 3_600, SalaryCurrency = "USD", SalaryPeriod = "hour" }, [30, 20, 15, 15, 4.2, 0], null),
        ("registered nurse", "few details", _base with { Title = "RN" }, [30, 20, 15, 9, 6, 0], null),
        ("registered nurse", "another city", _base with { Title = "RN", Workplace = "onsite", Locations = ["Shelbyville"] }, [30, 20, 15, 15, 6, 0], "other-place"),
        // "Manager" is the role word, so partial: 15. 63.5.
        ("registered nurse", "related job", _base with { Title = "RN Case Manager", Workplace = "onsite", Locations = ["Springfield"], EffectiveAt = _asOf.AddHours(-54) }, [15, 20, 7.5, 15, 6, 0], null),

        // Neither work modes nor pay set: 15 and 12.
        ("marketing director", "suitable", _base with { Title = "Director of Marketing", Workplace = "hybrid", Description = "Dental insurance, parental leave." }, [30, 20, 15, 15, 12, 4], null),
        ("marketing director", "wrong kind", _base with { Title = "Director of Engineering", Workplace = "remote", SalaryMin = 25_000_000, SalaryCurrency = "USD", SalaryPeriod = "year" }, [0, 20, 15, 15, 12, 0], "other-job"),
        // An intern, whatever else the title names: five steps below.
        ("marketing director", "wrong level", _base with { Title = "Marketing Director Intern", Workplace = "onsite" }, [30, 0, 15, 15, 12, 0], "other-level"),
        ("marketing director", "one step above", _base with { Title = "Chief Marketing Officer", Workplace = "remote" }, [30, 6, 15, 15, 12, 0], null),
        ("marketing director", "few details", _base with { Title = "VP, Marketing" }, [30, 20, 15, 15, 12, 0], null),
        // The director is who the job is for, so not even partial, and it has no level of its own.
        ("marketing director", "someone's assistant", _base with { Title = "Assistant to the Marketing Director" }, [0, 12, 15, 15, 12, 0], "other-job"),

        ("new graduate developer", "suitable", _base with { Title = "Graduate Software Engineer", Workplace = "hybrid", Description = "Learning budget and stock options." }, [30, 20, 15, 15, 12, 4], null),
        ("new graduate developer", "wrong kind", _base with { Title = "Junior Accountant", Workplace = "remote", SalaryMin = 12_000_000, SalaryCurrency = "USD", SalaryPeriod = "year" }, [0, 20, 15, 15, 12, 0], "other-job"),
        // Senior is two steps above junior: 0.
        ("new graduate developer", "wrong level", _base with { Title = "Senior Software Engineer", Workplace = "remote" }, [30, 0, 15, 15, 12, 0], "other-level"),
        ("new graduate developer", "one step above", _base with { Title = "Software Engineer II", Workplace = "remote" }, [30, 6, 15, 15, 12, 0], null),
        ("new graduate developer", "few details", _base with { Title = "Software Developer" }, [30, 12, 15, 15, 12, 0], null),

        // No level in the title: 12. 102 h: 3.75. 72.75.
        ("teacher changing careers", "suitable, old job", _base with { Title = "Math Teacher, Middle School", Workplace = "onsite", EffectiveAt = _asOf.AddHours(-102) }, [30, 12, 3.75, 15, 12, 0], null),
        ("teacher changing careers", "suitable, new job", _base with { Title = "Junior Instructional Designer", Workplace = "remote" }, [30, 20, 15, 15, 12, 0], null),
        ("teacher changing careers", "wrong kind", _base with { Title = "Science Teacher", Workplace = "onsite", SalaryMin = 9_500_000, SalaryCurrency = "USD", SalaryPeriod = "year" }, [0, 12, 15, 15, 12, 0], "other-job"),
        ("teacher changing careers", "wrong level", _base with { Title = "Lead Instructional Designer", Workplace = "remote" }, [30, 0, 15, 15, 12, 0], "other-level"),
        ("teacher changing careers", "one step above", _base with { Title = "Senior Instructional Designer", Workplace = "remote" }, [30, 6, 15, 15, 12, 0], null),
        ("teacher changing careers", "few details", _base with { Title = "Instructional Designer" }, [30, 12, 15, 15, 12, 0], null),
        ("teacher changing careers", "avoided", _base with { Title = "Substitute Math Teacher", Workplace = "onsite" }, [30, 12, 15, 15, 12, 0], "avoided-title"),

        // Everything but the 8 for benefits, whatever the posting says: 92.
        ("empty profile", "anything", _base with { Title = "Chief Financial Officer", Workplace = "onsite", Locations = ["Shelbyville"], SalaryMin = 100_000, SalaryCurrency = "USD", SalaryPeriod = "year" }, [30, 20, 15, 15, 12, 0], null),
        ("empty profile", "few details", _base with { Title = "***", EffectiveAt = null }, [30, 20, 7.5, 15, 12, 0], null),
    ];

    private static readonly Lazy<ScoringPlan> _plan = new(() => ScoringPlan.Compile(DefaultRuleSet.Load()));

    [Fact]
    public void TheEmbeddedRulesLoadCleanly()
    {
        var rules = DefaultRuleSet.Load();
        Assert.Empty(RuleSet.Validate(rules));
        Assert.Equal(("Starter", 60.0, 100.0), (rules.Name, rules.Threshold ?? 0, rules.Factors?.Sum(f => f?.MaxPoints ?? 0) ?? 0));
    }

    public static TheoryData<int> Cases => [.. Enumerable.Range(0, _cases.Length)];

    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryPersonGetsTheirPostings(int index)
    {
        var (person, name, _, points, knockout) = _cases[index];
        var result = Score(index);
        var score = knockout is null ? points.Sum() : 0;

        Assert.Equal(points, result.Factors.Select(f => Math.Round(f.Points, 2, MidpointRounding.AwayFromZero)));
        Assert.Equal((person, name, knockout), (person, name, result.Knockouts.SingleOrDefault()?.Id));
        Assert.Equal((Math.Round(score, 2), knockout is not null, score >= 60), (result.Score, result.Excluded, result.Curated));
    }

    [Fact]
    public void AnEmptyProfileExcludesNothing() =>
        Assert.All(_cases, c =>
        {
            var result = Scorer.Score(_plan.Value, CompiledProfile.Empty, c.Posting, _asOf);
            Assert.Empty(result.Knockouts);
            Assert.Equal(["title", "level", "mode", "pay"], result.Factors.Where(f => f.NotSet && f.Lost == 0).Select(f => f.Id));
        });

    [Fact]
    public void MissingDetailsAreMarked()
    {
        IEnumerable<string> Missing(string person, string name) =>
            Score(Array.FindIndex(_cases, c => (c.Person, c.Case) == (person, name))).Factors.Where(f => f.Missing).Select(f => f.Id);
        Assert.Equal(["level", "pay"], Missing("operations analyst", "few details"));
        Assert.Equal(["pay"], Missing("operations analyst", "one step above"));
        Assert.Equal(["fresh"], Missing("empty profile", "few details"));
    }

    [Fact]
    public void ExplanationsMatchTheGoldenFile()
    {
        // One line per case: "name": explanation. Updating the file is a deliberate commit; there's no update switch.
        var actual = new StringBuilder("{\n");
        for (var i = 0; i < _cases.Length; i++)
        {
            actual.Append("  \"").Append(_cases[i].Person).Append(": ").Append(_cases[i].Case).Append("\": ").Append(Encoding.UTF8.GetString(ScoreExplanation.Encode(Score(i))))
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

    private static ScoreResult Score(int index) =>
        Scorer.Score(_plan.Value, CompiledProfile.Compile(_people[_cases[index].Person]), _cases[index].Posting, _asOf);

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
