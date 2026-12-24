using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using JobRadar.Data;
using JobRadar.Rating;
using JobRadar.Sources.Http;
using JobRadar.Sources.Tests;
using Microsoft.Data.Sqlite;

namespace JobRadar.App.Tests;

public sealed class SaveProfileTests : IAsyncDisposable
{
    // Every posting scores 100 unless the profile excludes it by title or place.
    private const string Rules = """
        { "schemaVersion": 1, "name": "Profile", "threshold": 60, "concepts": [],
          "knockouts": [{ "type": "titleMatch", "id": "title", "atLeast": "partial", "reason": "r" }, { "type": "places", "id": "place", "reason": "r" }],
          "factors": [{ "type": "titleMatch", "id": "fit", "maxPoints": 100, "value": { "fn": "table", "values": { "none": 0 }, "default": 1 }, "missing": { "policy": "neutral" } }] }
        """;

    private static readonly ProfileDocument _nurse = new(1, ["Nurse"], Places: ["Ohio"]);

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-profile-tests-").FullName;
    private readonly HookedTime _time = new();
    private readonly StubHandler _stub = new();
    private readonly AppHost _host;
    private readonly List<PostingsChangedEventArgs> _changes = [];
    private long _board;

    public SaveProfileTests() => _host = Host();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task SavingAProfileRescoresAndTakesWhatItExcludesOutOfCurated()
    {
        await Start(("Nurse", """["Columbus, OH"]"""), ("Baker", """["Columbus, OH"]"""), ("Staff Nurse", """["Denver, CO"]"""), ("Nurse", """{ "city": "Denver, CO" }"""), ("Nurse", """[1]"""), ("Nurse", null));
        Assert.Equal([1, 2, 3, 4, 5, 6], Curated(_host));

        var result = await _host.SaveProfileAsync(_nurse, Ct);

        Assert.Equal((SaveProfileOutcome.Saved, 0), (result.Outcome, result.Errors.Count));
        Assert.Equal([1, 4, 5, 6], Curated(_host));
        Assert.Equal([(1, null), (2, "title"), (3, "place"), (4, null), (5, null), (6, null)], Excluded(_host));
        Assert.Empty(Assert.Single(_changes).NewCurated);
        Assert.Equal((0, 0), (_host.RescoreFailures, _host.SkippedPostings));
        Assert.Equivalent(_nurse, _host.CurrentProfile, strict: true);

        // Taking the wishes back brings the postings back.
        Assert.Equal(SaveProfileOutcome.Saved, (await _host.SaveProfileAsync(new(1), Ct)).Outcome);
        Assert.Equal([1, 2, 3, 4, 5, 6], Curated(_host));
    }

    [Fact]
    public async Task ASavedProfileIsUsedAfterARestart()
    {
        await Start(("Nurse", null), ("Baker", null));
        await _host.SaveProfileAsync(_nurse, Ct);
        await _host.DisposeAsync();

        await using var next = Host();
        await next.StartAsync(_folder, _time, null, Ct);

        Assert.Equivalent(_nurse, next.CurrentProfile, strict: true);
        Assert.Empty(next.ProfileProblems);
        Assert.Equal([1], Curated(next));
    }

    [Fact]
    public async Task PostingsThatArriveAfterASaveUseTheNewProfile()
    {
        await Start();
        await _host.SaveProfileAsync(_nurse, Ct);
        _changes.Clear();
        var jobs = new JsonArray(Job(1, "Nurse"), Job(2, "Baker"));
        _stub.On("https://boards-api.greenhouse.io/v1/boards/example-co/jobs?content=true", _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(new JsonObject { ["jobs"] = jobs.DeepClone() }.ToJsonString(), Encoding.UTF8, "application/json"),
        });

        await _host.SetBoardEnabledAsync(_board, true, Ct);
        await Until(() => Changes() > 0);

        Assert.Equal([1], Curated(_host));
        Assert.Equal([(1, null), (2, "title")], Excluded(_host));
        Assert.Single(_changes[0].NewCurated);

        static JsonObject Job(int id, string title) => new()
        {
            ["id"] = id,
            ["title"] = title,
            ["absolute_url"] = $"https://jobs.example.com/{id}",
            ["location"] = new JsonObject { ["name"] = "Columbus, OH" },
        };
    }

    [Fact]
    public async Task SavingRulesAndAProfileAtTheSameTimeAppliesBoth()
    {
        await Start(("Nurse", null), ("Baker", null));
        var rules = Rules.Replace("\"Profile\"", "\"Mine\"", StringComparison.Ordinal);

        var profile = _host.SaveProfileAsync(_nurse, Ct);
        var saved = _host.SaveRulesAsync(rules, Ct);
        await Task.WhenAll(profile, saved);

        Assert.Equal((SaveProfileOutcome.Saved, SaveRulesOutcome.Saved), ((await profile).Outcome, (await saved).Outcome));
        Assert.Equal((rules, Profile.Encode(_nurse)), (_host.Scores?.GetActiveRuleSet()?.Document, Stored(_host)));
        Assert.Equal([1], Curated(_host));
        Assert.Equal((2, 0), (Changes(), _host.RescoreFailures));
    }

    [Fact]
    public async Task ARejectedProfileListsEveryProblemAndChangesNothing()
    {
        await Start(("Nurse", null), ("Baker", null));

        var result = await _host.SaveProfileAsync(new(2, ["Nurse", " "], Places: ["Anywhere"]), Ct);

        Assert.Equal(SaveProfileOutcome.Rejected, result.Outcome);
        Assert.Equal(["/schemaVersion: must be 1.", "/titles/1: is blank.", "/places/0: doesn't name a place."], result.Errors);
        Assert.Null(Stored(_host));
        Assert.Equal([1, 2], Curated(_host));
        Assert.Equal(0, Changes());
    }

    [Fact]
    public async Task TheSameProfileIsntSavedAgain()
    {
        await Start(("Nurse", null));
        Assert.Equal(SaveProfileOutcome.Unchanged, (await _host.SaveProfileAsync(new(1), Ct)).Outcome);
        await _host.SaveProfileAsync(_nurse, Ct);

        Assert.Equal(SaveProfileOutcome.Unchanged, (await _host.SaveProfileAsync(new(1, ["Nurse"], Places: ["Ohio"]), Ct)).Outcome);
        Assert.Equal(1, Changes());
    }

    [Theory]
    [InlineData("{ not json", "'n' is an invalid start of a property name")]
    [InlineData("null", "The profile is empty.")]
    [InlineData("""{ "schemaVersion": 1, "titles": [""] }""", "/titles/0: is blank.")]
    [InlineData("""{ "schemaVersion": 1, "hobbies": ["chess"] }""", "'hobbies'")]
    [InlineData("""{ "schemaVersion": 2, "titles": ["Nurse"] }""", "It was saved by a newer version of Job Radar.")]
    [InlineData("""{ "schemaVersion": 3, "hobbies": ["chess"] }""", "It was saved by a newer version of Job Radar.")]
    public async Task AStoredProfileThatCantBeUsedIsKeptAndReported(string stored, string problem)
    {
        await using (var database = Database.Open(_folder))
        {
            await new SettingStore(database.Writer, database.Reader).SetAsync(SettingStore.ProfileKey, stored, Ct);
        }

        await Start(("Nurse", null), ("Baker", null));
        await _host.SaveRulesAsync(Rules.Replace("\"Profile\"", "\"Mine\"", StringComparison.Ordinal), Ct);

        Assert.Contains(problem, Assert.Single(_host.ProfileProblems), StringComparison.Ordinal);
        Assert.Equal((stored, Profile.Encode(new(1))), (Stored(_host), Profile.Encode(_host.CurrentProfile)));
        Assert.Equal([1, 2], Curated(_host));

        // Saving one, even an empty one, replaces it.
        Assert.Equal(SaveProfileOutcome.Saved, (await _host.SaveProfileAsync(new(1), Ct)).Outcome);
        Assert.Empty(_host.ProfileProblems);
        Assert.Equal(Profile.Encode(new(1)), Stored(_host));
    }

    [Fact]
    public async Task StoppingDuringASaveKeepsTheProfileAndTheNextStartFinishesIt()
    {
        await Start(("Nurse", null), ("Baker", null));
        Task? disposing = null;

        // The first time the clock is read once the profile is stored is just before the rescore: shut down there.
        _time.OnRead = () =>
        {
            if (disposing is null && Stored(_host) is not null)
            {
                disposing = _host.DisposeAsync().AsTask();
            }
        };
        var result = await _host.SaveProfileAsync(_nurse, Ct);
        _time.OnRead = null;
        Assert.NotNull(disposing);
        await disposing.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal((SaveProfileOutcome.Saved, 0, 0), (result.Outcome, _host.RescoreFailures, Changes()));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _host.SaveProfileAsync(new(1), Ct));

        await using var next = Host();
        await next.StartAsync(_folder, _time, null, Ct);
        Assert.Equivalent(_nurse, next.CurrentProfile, strict: true);
        Assert.Equal([1], Curated(next));
    }

    [Fact]
    public async Task SavingBeforeTheHostHasStartedThrows() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => _host.SaveProfileAsync(_nurse, Ct));

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
        {
            await Task.Delay(10, Ct);
        }

        Assert.True(condition(), "Timed out waiting.");
    }

    private static string? Stored(AppHost host) => host.Settings?.Get(SettingStore.ProfileKey);

    // Postings are named by their job ids, from 1.
    private static List<int> Curated(AppHost host) =>
        [.. (host.Views?.ListPostings(PostingView.Curated) ?? []).Select(p => JobOf(host, p.Id)).Order()];

    private static List<(int Job, string? Knockout)> Excluded(AppHost host)
    {
        var version = host.Scores?.GetActiveRuleSet()?.Version ?? 0;
        return [.. (host.Views?.ListPostings(PostingView.All) ?? [])
            .Select(p => (JobOf(host, p.Id), ScoreExplanation.Decode(host.Scores?.GetScore(p.Id, version)?.Explanation ?? []).Knockouts.SingleOrDefault()?.Id)).OrderBy(p => p.Item1)];
    }

    private static int JobOf(AppHost host, long id) =>
        int.Parse((host.Postings?.ListBySource(1) ?? []).Single(p => p.Id == id).SourceJobId, System.Globalization.CultureInfo.InvariantCulture);

    private AppHost Host() => new(_ => new HttpFetcher(_stub));

    private int Changes()
    {
        lock (_changes)
        {
            return _changes.Count;
        }
    }

    // A started host with a turned-off board, these on-site postings and rules that use the profile.
    private async Task Start(params (string Title, string? Locations)[] jobs)
    {
        await using (var database = Database.Open(_folder))
        {
            var (sources, postings, scores) = (new SourceStore(database.Writer, database.Reader), new PostingStore(database.Writer, database.Reader), new ScoreStore(database.Writer, database.Reader));
            _board = await sources.AddSourceAsync("greenhouse", "example-co", null, Ct);
            await sources.SetStatusAsync(_board, SourceStatus.Disabled, Ct);
            await scores.ActivateRuleSetVersionAsync(await scores.AddRuleSetVersionAsync("Profile", Rules, _time.GetUtcNow(), Ct), Ct);
            await postings.IngestAsync(_board, [.. jobs.Select((job, i) => new IncomingPosting(
                i + 1, $"{i + 1}", job.Title, $"https://jobs.example.com/{i + 1}", null, null,
                new PostingFields(job.Title, null, null, null, null, "Example Co", null, job.Locations, 3, null, null, null, null, null, null, null, null, null, null)))], false, _time.GetUtcNow(), cancellationToken: Ct);
        }

        await _host.StartAsync(_folder, _time, null, Ct);
        _host.PostingsChanged += (_, e) =>
        {
            lock (_changes)
            {
                _changes.Add(e);
            }
        };
    }
}
