using System.Text;
using System.Text.Json.Nodes;
using JobRadar.Data;
using JobRadar.Rating;
using JobRadar.Sources.Http;
using JobRadar.Sources.Tests;
using Microsoft.Data.Sqlite;

namespace JobRadar.App.Tests;

public sealed class SaveRulesTests : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-rules-tests-").FullName;
    private readonly HookedTime _time = new();
    private readonly AppHost _host = new(_ => new HttpFetcher(new StubHandler()));
    private int _changed;

    // Under the starter rules with nothing set in the profile, a new posting scores 77 + 15 = 92 and one from 54 hours ago
    // 77 + 7.5 = 84.5, both over the threshold of 60.
    private long _new;
    private long _older;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Starter => Encoding.UTF8.GetString(DefaultRuleSet.Document);

    private ScoreStore Scores => _host.Scores ?? throw new InvalidOperationException("Not started.");

    private RuleSetVersion Active => Scores.GetActiveRuleSet() ?? throw new InvalidOperationException("No active rules.");

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task ARejectedSaveListsEveryProblemAndChangesNothing()
    {
        await Start();
        var (rules, scores) = (Active, Stored());

        var result = await _host.SaveRulesAsync(Starter.Replace("\"threshold\": 60", "\"threshold\": 101", StringComparison.Ordinal).Replace("\"Starter\"", "\"\"", StringComparison.Ordinal), Ct);

        Assert.Equal(SaveRulesOutcome.Rejected, result.Outcome);
        Assert.Equal(["/name: is missing.", "/threshold: must be from 0 to 100."], result.Errors);
        Assert.Equal((rules, 1L), (Active, Versions()));
        Assert.Equal(scores, Stored());
        Assert.Equal(0, _changed);
    }

    [Fact]
    public async Task AValidSaveRescoresEveryPostingAndRemovesTheOldScores()
    {
        await Start();
        var before = Active;
        var rules = Starter.Replace("\"scale\": 48", "\"scale\": 24", StringComparison.Ordinal).Replace("\"Starter\"", "\"Mine\"", StringComparison.Ordinal);
        _time.Advance(TimeSpan.FromMinutes(1));

        var result = await _host.SaveRulesAsync(rules, Ct);

        Assert.Equal((SaveRulesOutcome.Saved, 0), (result.Outcome, result.Errors.Count));
        Assert.Equal(("Mine", rules, 2L), (Active.Name, Active.Document, Versions()));
        Assert.Equal([(_new, Active.Version), (_older, Active.Version)], Stored());
        Assert.Null(Scores.GetScore(_older, before.Version));
        // 48 hours past the first 6 is now two halvings: 77 + 3.75.
        Assert.Equal((80.75, _time.GetUtcNow()), (Score(_older).Score, Scores.GetScore(_older, Active.Version)?.ScoredAt));
        Assert.Equal((1, 0), (_changed, _host.RescoreFailures));
    }

    [Fact]
    public async Task TheSameTextAddsNoVersion()
    {
        await Start();

        var result = await _host.SaveRulesAsync(Starter, Ct);

        Assert.Equal((SaveRulesOutcome.Unchanged, 0, 1L, 0), (result.Outcome, result.Errors.Count, Versions(), _changed));
    }

    [Fact]
    public async Task TwoSavesAtOnceEndWithOneActiveVersionAndOnlyItsScores()
    {
        await Start();

        var results = await Task.WhenAll(
            _host.SaveRulesAsync(Starter.Replace("\"Starter\"", "\"First\"", StringComparison.Ordinal), Ct),
            _host.SaveRulesAsync(Starter.Replace("\"Starter\"", "\"Second\"", StringComparison.Ordinal), Ct));

        Assert.All(results, r => Assert.Equal(SaveRulesOutcome.Saved, r.Outcome));
        Assert.Equal((3L, 1L), (Versions(), Count("SELECT count(*) FROM rule_set_version WHERE active = 1;")));
        Assert.Equal(3, Active.Version);
        Assert.Equal([(_new, 3L), (_older, 3L)], Stored());
    }

    [Theory]
    [InlineData("CREATE TRIGGER broken BEFORE INSERT ON posting_score WHEN NEW.rule_set_version > 1 BEGIN SELECT RAISE(ABORT, 'no'); END;")]
    [InlineData("CREATE TRIGGER broken BEFORE DELETE ON posting_score BEGIN SELECT RAISE(ABORT, 'no'); END;")]
    public async Task AFailedRescoreOrCleanupKeepsTheRulesAndTheNextHourlyRunRepairsIt(string breakIt)
    {
        await Start();
        Execute(breakIt);

        var result = await _host.SaveRulesAsync(Starter.Replace("\"Starter\"", "\"Mine\"", StringComparison.Ordinal), Ct);
        Assert.Equal((SaveRulesOutcome.Saved, "Mine", 1, 1), (result.Outcome, Active.Name, _host.RescoreFailures, _changed));
        Assert.Contains((_new, 1L), Stored());

        Execute("DROP TRIGGER broken;");
        _time.Advance(AppHost.HourlyInterval);
        await _host.LastHourlyRun;
        Assert.Equal([(_new, 2L), (_older, 2L)], Stored());
        Assert.Equal(1, _host.RescoreFailures);
    }

    [Fact]
    public async Task TheThresholdChangesWhatIsCuratedAndNothingElseInTheRules()
    {
        await Start();
        Assert.Equal(((92d, true), (84.5, true)), (Score(_new), Score(_older)));

        var result = await _host.SetThresholdAsync(90, Ct);

        Assert.Equal(SaveRulesOutcome.Saved, result.Outcome);
        Assert.Equal(((92d, true), (84.5, false)), (Score(_new), Score(_older)));
        var expected = JsonNode.Parse(Starter);
        Assert.NotNull(expected);
        expected["threshold"] = 90;
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(Active.Document)));
        Assert.Equal(Starter.Replace("\"threshold\": 60", "\"threshold\": 90", StringComparison.Ordinal), Active.Document);

        Assert.Equal(SaveRulesOutcome.Unchanged, (await _host.SetThresholdAsync(90, Ct)).Outcome);
        Assert.Equal(["/threshold: must be from 0 to 100."], (await _host.SetThresholdAsync(100.5, Ct)).Errors);
        Assert.Equal(2, Versions());
    }

    [Fact]
    public async Task DisposingDuringASaveKeepsTheRulesAndTheNextStartFinishesIt()
    {
        await Start();
        var before = Stored();
        Task? disposing = null;

        // The first time the clock is read once the rules are stored is just before the rescore: shut down there.
        _time.OnRead = () =>
        {
            if (disposing is null && Count("SELECT count(*) FROM rule_set_version;") == 2)
            {
                disposing = _host.DisposeAsync().AsTask();
            }
        };
        var result = await _host.SaveRulesAsync(Starter.Replace("\"Starter\"", "\"Mine\"", StringComparison.Ordinal), Ct);
        _time.OnRead = null;
        Assert.NotNull(disposing);
        await disposing.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal((SaveRulesOutcome.Saved, 0, 0), (result.Outcome, _host.RescoreFailures, _changed));
        Assert.Equal(before, Stored());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _host.SaveRulesAsync(Starter, Ct));

        await using var next = new AppHost(_ => new HttpFetcher(new StubHandler()));
        await next.StartAsync(_folder, _time, null, Ct);
        Assert.Equal("Mine", next.Scores?.GetActiveRuleSet()?.Name);
        Assert.Contains((_new, 2L), Stored());
        _time.Advance(AppHost.HourlyInterval);
        await next.LastHourlyRun;
        Assert.Equal([(_new, 2L), (_older, 2L)], Stored());
    }

    [Fact]
    public async Task SavingBeforeTheHostHasStartedThrows() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => _host.SaveRulesAsync(Starter, Ct));

    private async Task Start()
    {
        await using (var database = Database.Open(_folder))
        {
            var (sources, postings) = (new SourceStore(database.Writer, database.Reader), new PostingStore(database.Writer, database.Reader));
            var board = await sources.AddSourceAsync("greenhouse", "example-co", null, Ct);
            await sources.SetStatusAsync(board, SourceStatus.Disabled, Ct);
            var now = _time.GetUtcNow();
            IncomingPosting Posting(int id, int hoursOld) => new(
                id, $"{id}", "Widget Engineer", $"https://jobs.example.com/{id}", null, null,
                new PostingFields("Widget Engineer", null, null, null, null, "Example Co", null, null, 1, null, null, null, null, null, null, now.AddHours(-hoursOld).ToUnixTimeSeconds(), null, null, null));
            await postings.IngestAsync(board, [Posting(1, 0), Posting(2, 54)], false, now, cancellationToken: Ct);
            var stored = postings.ListBySource(board);
            (_new, _older) = (stored[0].Id, stored[1].Id);
        }

        await _host.StartAsync(_folder, _time, null, Ct);
        _host.PostingsChanged += (_, _) => Interlocked.Increment(ref _changed);
    }

    private (double Score, bool Curated) Score(long id)
    {
        var score = Scores.GetScore(id, Active.Version) ?? throw new InvalidOperationException("Not scored.");
        return (Math.Round(score.Score, 2), score.Curated);
    }

    // Every stored score as its posting and version.
    private List<(long Posting, long Version)> Stored() => Read("SELECT posting_id, rule_set_version FROM posting_score ORDER BY rule_set_version, posting_id;", r => (r.GetInt64(0), r.GetInt64(1)));

    private long Versions() => Count("SELECT count(*) FROM rule_set_version;");

    private long Count(string sql) => Read(sql, r => r.GetInt64(0)).Single();

    private void Execute(string sql) => Read(sql, _ => 0);

    private List<T> Read<T>(string sql, Func<SqliteDataReader, T> map)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Join(_folder, "jobradar.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }
}
