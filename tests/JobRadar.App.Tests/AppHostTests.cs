using System.Net;
using System.Security.Cryptography;
using System.Text;
using JobRadar.Data;
using JobRadar.Sources.Http;
using JobRadar.Sources.Tests;
using Microsoft.Data.Sqlite;

namespace JobRadar.App.Tests;

public sealed class AppHostTests : IDisposable
{
    private const string Jobs = "https://boards-api.greenhouse.io/v1/boards/example-co/jobs?content=true";
    private const string AcmeJobs = "https://boards-api.greenhouse.io/v1/boards/acme-co/jobs?content=true";

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-host-tests-").FullName;
    private readonly ManualTime _time = new();
    private readonly StubHandler _stub = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DbPath => Path.Join(_folder, "jobradar.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task StartingOnAnEmptyFolderInstallsTheStarterRulesAndStartsFetching()
    {
        var steps = new Steps();
        await using var host = Host();

        await host.StartAsync(_folder, _time, steps, Ct);

        Assert.Equal(
            ["Opening the database", "Installing the starter rules", "Scoring stored postings", "Pruning old postings", "Starting fetching"],
            steps.Seen);
        Assert.Equal("Starter", host.Scores?.GetActiveRuleSet()?.Name);
        var scheduler = host.Scheduler;
        Assert.NotNull(scheduler);
        Assert.Throws<InvalidOperationException>(scheduler.Start);
    }

    [Fact]
    public async Task AStoredUnscoredPostingIsScoredAtStart()
    {
        var (source, id) = await Before(async (sources, postings) =>
        {
            var board = await sources.AddSourceAsync("greenhouse", "example-co", null, Ct);
            await postings.IngestAsync(board, [new(1, "1", "Widget Engineer", "https://jobs.example.com/1", null, null)], false, _time.GetUtcNow(), cancellationToken: Ct);
            return (board, postings.ListBySource(board).Single().Id);
        });
        await using var host = Host();

        await host.StartAsync(_folder, _time, null, Ct);

        var rules = host.Scores?.GetActiveRuleSet();
        Assert.NotNull(rules);
        Assert.NotNull(host.Scores?.GetScore(id, rules.Version));
        Assert.Equal(0, host.SkippedPostings);
        Assert.Single(host.Postings?.ListBySource(source) ?? []);
    }

    [Fact]
    public async Task ARunIngestsScoredPostingsWithFieldsAndRaisesPostingsChanged()
    {
        var source = await Before(async (sources, _) =>
        {
            var board = await sources.AddSourceAsync("greenhouse", "example-co", null, Ct);
            await sources.SetStarredAsync(board, true, Ct);
            return board;
        });
        var fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "greenhouse-jobs.json"));
        _stub.On(Jobs, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(fixture, Encoding.UTF8, "application/json") });
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = Host();
        host.PostingsChanged += (_, _) => changed.TrySetResult();

        await host.StartAsync(_folder, _time, null, Ct);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var stored = host.Postings?.ListBySource(source) ?? [];
        Assert.NotEmpty(stored);
        var version = host.Scores?.GetActiveRuleSet()?.Version ?? 0;
        Assert.All(stored, p =>
        {
            Assert.NotNull(host.Postings?.FieldsOf(p.Id)?.Fields.TitleClean);
            Assert.NotNull(host.Scores?.GetScore(p.Id, version));
        });
    }

    [Fact]
    public async Task PruningRunsHourlyAndAFailureDoesNotStopTheNextOne()
    {
        await using var host = Host();
        await host.StartAsync(_folder, _time, null, Ct);
        var postings = host.Postings;
        var board = await (host.Sources?.AddSourceAsync("greenhouse", "example-co", null, Ct) ?? Task.FromResult(0L));
        Assert.NotNull(postings);
        await postings.IngestAsync(board, [new(1, "1", "Widget Engineer", "https://jobs.example.com/1", null, null)], false, _time.GetUtcNow().AddDays(-8), cancellationToken: Ct);
        Execute("CREATE TRIGGER no_prune BEFORE DELETE ON posting BEGIN SELECT RAISE(ABORT, 'no'); END;");

        _time.Advance(AppHost.HourlyInterval);
        await host.LastHourlyRun;
        Assert.Equal((1, 1), (host.PruneFailures, postings.ListBySource(board).Count));

        Execute("DROP TRIGGER no_prune;");
        _time.Advance(AppHost.HourlyInterval);
        await host.LastHourlyRun;
        Assert.Equal((1, 0), (host.PruneFailures, postings.ListBySource(board).Count));
    }

    [Fact]
    public async Task PruningKeepsPostingsForTheStoredDaysAndANewValueWaitsForTheNextHourlyRun()
    {
        var board = await Before(async (sources, postings) =>
        {
            var id = await sources.AddSourceAsync("greenhouse", "example-co", null, Ct);
            await postings.IngestAsync(id, [new(1, "1", "Widget Engineer", "https://jobs.example.com/1", null, null)], false, _time.GetUtcNow().AddDays(-10), cancellationToken: Ct);
            return id;
        });
        Execute("INSERT INTO setting VALUES ('posting_window_days', '14', 0);");
        await using var host = Host();
        int Stored() => host.Postings?.ListBySource(board).Count ?? -1;

        await host.StartAsync(_folder, _time, null, Ct);
        Assert.Equal(1, Stored());
        _time.Advance(AppHost.HourlyInterval);
        await host.LastHourlyRun;
        Assert.Equal(1, Stored());

        await (host.Settings?.SetPostingWindowDaysAsync(7, Ct) ?? Task.CompletedTask);
        Assert.Equal((7, 1), (host.Settings?.PostingWindowDays, Stored()));
        _time.Advance(AppHost.HourlyInterval);
        await host.LastHourlyRun;
        Assert.Equal((0, 0), (host.PruneFailures, Stored()));
    }

    [Fact]
    public async Task StartingPrunesPostingsOlderThanTheDefaultWeek()
    {
        var board = await Before(async (sources, postings) =>
        {
            var id = await sources.AddSourceAsync("greenhouse", "example-co", null, Ct);
            await postings.IngestAsync(id, [new(1, "1", "Widget Engineer", "https://jobs.example.com/1", null, null)], false, _time.GetUtcNow().AddDays(-10), cancellationToken: Ct);
            return id;
        });
        await using var host = Host();

        await host.StartAsync(_folder, _time, null, Ct);

        Assert.Empty(host.Postings?.ListBySource(board) ?? []);
    }

    [Fact]
    public async Task AFreshRemotePostingLeavesCuratedOnceTheHourlyRunSeesItsAge()
    {
        var id = await SeedRemotePosting(_time.GetUtcNow());
        await using var host = Host();
        await host.StartAsync(_folder, _time, null, Ct);
        await host.SetThresholdAsync(90, Ct);
        Assert.Equal((92d, true), Score(host, id));
        var changed = 0;
        host.PostingsChanged += (_, _) => Interlocked.Increment(ref changed);

        _time.Advance(TimeSpan.FromHours(54));
        await host.LastHourlyRun;

        Assert.Equal((84.5, false), Score(host, id));
        Assert.Equal((1, 0, 0), (Volatile.Read(ref changed), host.RescoreFailures, host.PruneFailures));
    }

    [Fact]
    public async Task StartingAfterALongGapRescoresStaleScores()
    {
        var id = await SeedRemotePosting(_time.GetUtcNow());
        await using (var first = Host())
        {
            await first.StartAsync(_folder, _time, null, Ct);
            await first.SetThresholdAsync(90, Ct);
            Assert.Equal((92d, true), Score(first, id));
        }

        // The app was closed meanwhile, so no hourly run saw the posting age.
        var later = new ManualTime();
        later.Advance(TimeSpan.FromHours(54));
        await using var host = Host();
        await host.StartAsync(_folder, later, null, Ct);

        Assert.Equal((84.5, false), Score(host, id));
    }

    [Fact]
    public async Task AFailedRescoreIsCountedAndTheNextHourStillRuns()
    {
        var id = await SeedRemotePosting(_time.GetUtcNow());
        await using var host = Host();
        await host.StartAsync(_folder, _time, null, Ct);
        await host.SetThresholdAsync(90, Ct);
        Execute("CREATE TRIGGER no_rescore BEFORE UPDATE ON posting_score BEGIN SELECT RAISE(ABORT, 'no'); END;");

        _time.Advance(TimeSpan.FromHours(54));
        await host.LastHourlyRun;
        Assert.Equal((1, 92d), (host.RescoreFailures, Score(host, id).Score));

        Execute("DROP TRIGGER no_rescore;");
        _time.Advance(AppHost.HourlyInterval);
        await host.LastHourlyRun;
        var version = host.Scores?.GetActiveRuleSet()?.Version ?? 0;
        Assert.Equal((1, _time.GetUtcNow(), false), (host.RescoreFailures, host.Scores?.GetScore(id, version)?.ScoredAt, Score(host, id).Curated));
    }

    [Fact]
    public async Task ATooNewSchemaThrowsAndLeavesTheFileUntouched()
    {
        await (await Task.Run(() => Database.Open(_folder))).DisposeAsync();
        Execute("PRAGMA user_version = 999;");
        var before = SHA256.HashData(File.ReadAllBytes(DbPath));
        var host = Host();

        await Assert.ThrowsAsync<SchemaTooNewException>(() => host.StartAsync(_folder, _time, null, Ct));

        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(DbPath)));
        await host.DisposeAsync();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task AFailedStartShutsDownWhatItOpenedAndDisposesTwice()
    {
        var host = Host();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.StartAsync(_folder, _time, null, cancelled.Token));

        Assert.NotNull(host.Database);
        Assert.Null(host.Scheduler);
        await host.DisposeAsync();
        await host.DisposeAsync();
        await using var again = Host();
        await again.StartAsync(_folder, _time, null, Ct);
    }

    [Fact]
    public async Task APastedAddressAddsTheBoardAndFetchesItRightAway()
    {
        var fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "greenhouse-jobs.json"));
        _stub.On(AcmeJobs, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(fixture, Encoding.UTF8, "application/json") });
        await using var host = Host();
        await host.StartAsync(_folder, _time, null, Ct);
        var changed = Changed(host);

        var result = await host.AddBoardAsync("https://boards.greenhouse.io/Acme-Co/", null, Ct);
        await changed.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(AddBoardOutcome.Added, result.Outcome);
        Assert.Equal([AcmeJobs], _stub.Requests.Select(r => r.Url));
        var board = Assert.Single(host.ListBoards());
        Assert.Equal((result.SourceId, "acme-co", "Greenhouse", true), (board.Id, board.BoardKey, board.DefinitionName, board.Enabled));
        Assert.Equal((true, host.Postings?.ListBySource(board.Id).Count), (board.LastRun?.Complete, board.LastRun?.Postings));
    }

    [Fact]
    public async Task ABoardAlreadyThereIsNotAddedAgainEvenInAnotherCase()
    {
        _stub.On(AcmeJobs, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        await using var host = Host();
        await host.StartAsync(_folder, _time, null, Ct);
        var changed = Changed(host);
        var first = await host.AddBoardAsync("acme-co", "greenhouse", Ct);
        await changed.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var again = await host.AddBoardAsync("https://job-boards.greenhouse.io/ACME-CO", null, Ct);
        var key = await host.AddBoardAsync(" Acme-Co ", "greenhouse", Ct);

        Assert.Equal(new AddBoardResult(AddBoardOutcome.Added, first.SourceId, null), first);
        Assert.Equal([new AddBoardResult(AddBoardOutcome.AlreadyThere, first.SourceId, null)], new[] { again, key }.Distinct());
        var board = Assert.Single(host.ListBoards());
        Assert.Equal((false, 0, FetchOutcome.NotFound), (board.LastRun?.Complete, board.LastRun?.Postings, board.LastRun?.Failure));
    }

    [Fact]
    public async Task InputThatIsNotABoardIsRejectedWithItsReasonAndNothingIsFetched()
    {
        await using var host = Host();
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.AddBoardAsync("acme", "greenhouse", Ct));
        await host.StartAsync(_folder, _time, null, Ct);

        var result = await host.AddBoardAsync("https://example.com/acme", null, Ct);

        Assert.Equal(new AddBoardResult(AddBoardOutcome.Rejected, null, "That isn't a Greenhouse, Lever or Ashby board address."), result);
        Assert.Empty(host.ListBoards());
        Assert.Empty(_stub.Requests);
    }

    [Fact]
    public async Task ATurnedOffBoardIsSavedAndNoLongerFetched()
    {
        var fetches = 0;
        _stub.On(AcmeJobs, _ =>
        {
            Interlocked.Increment(ref fetches);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        await using var host = Host();
        await host.StartAsync(_folder, _time, null, Ct);
        var changed = Changed(host);
        var id = (await host.AddBoardAsync("acme-co", "greenhouse", Ct)).SourceId ?? 0;
        await changed.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await host.SetBoardEnabledAsync(id, false, Ct);
        _time.Advance(TimeSpan.FromHours(2));
        await host.LastHourlyRun;

        Assert.Equal((SourceStatus.Disabled, false), (host.Sources?.GetSource(id)?.Status, Assert.Single(host.ListBoards()).Enabled));
        Assert.False(host.FetchNow(id));
        Assert.Equal(1, Volatile.Read(ref fetches));

        changed = Changed(host);
        await host.SetBoardEnabledAsync(id, true, Ct);
        await changed.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal((SourceStatus.Active, 2), (host.Sources?.GetSource(id)?.Status, Volatile.Read(ref fetches)));
    }

    [Fact]
    public async Task BoardTypesAreTheLoadedDefinitionsByName()
    {
        await using var host = Host();

        Assert.Equal([("ashby", "Ashby"), ("greenhouse", "Greenhouse"), ("lever", "Lever"), ("lever-eu", "Lever (EU)")], host.BoardTypes);
    }

    [Fact]
    public async Task FetchNowRunsAFetchAndTheLastRunUpdates()
    {
        var fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "greenhouse-jobs.json"));
        var fetches = 0;
        _stub.On(AcmeJobs, _ => Interlocked.Increment(ref fetches) == 1
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(fixture, Encoding.UTF8, "application/json") });
        await using var host = Host();
        await host.StartAsync(_folder, _time, null, Ct);
        var changed = Changed(host);
        var id = (await host.AddBoardAsync("acme-co", "greenhouse", Ct)).SourceId ?? 0;
        await changed.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(FetchOutcome.NotFound, Assert.Single(host.ListBoards()).LastRun?.Failure);

        changed = Changed(host);
        Assert.True(host.FetchNow(id));
        await changed.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var run = Assert.Single(host.ListBoards()).LastRun;
        Assert.Equal((true, (FetchOutcome?)null, 2), (run?.Complete, run?.Failure, Volatile.Read(ref fetches)));
    }

    private AppHost Host() => new(_ => new HttpFetcher(_stub));

    private static Task Changed(AppHost host)
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PostingsChanged += (_, _) => changed.TrySetResult();
        return changed.Task;
    }

    private static (double Score, bool Curated) Score(AppHost host, long id)
    {
        var version = host.Scores?.GetActiveRuleSet()?.Version ?? throw new InvalidOperationException("No active rule set.");
        var score = host.Scores.GetScore(id, version) ?? throw new InvalidOperationException("Not scored.");
        return (Math.Round(score.Score, 2), score.Curated);
    }

    // A remote posting first seen and effective at the given time, stored before the host starts and not yet scored.
    private Task<long> SeedRemotePosting(DateTimeOffset at) => Before(async (sources, postings) =>
    {
        var board = await sources.AddSourceAsync("greenhouse", "example-co", null, Ct);
        var fields = new PostingFields(
            "Widget Engineer", null, null, null, null, "Example Co", null, null, 1, null, null, null, null, null, null, at.ToUnixTimeSeconds(), null, null, null);
        await postings.IngestAsync(board, [new(1, "1", "Widget Engineer", "https://jobs.example.com/1", null, null, fields)], false, at, cancellationToken: Ct);
        return postings.ListBySource(board).Single().Id;
    });

    private async Task<T> Before<T>(Func<SourceStore, PostingStore, Task<T>> seed)
    {
        await using var database = Database.Open(_folder);
        return await seed(new SourceStore(database.Writer, database.Reader), new PostingStore(database.Writer, database.Reader));
    }

    private void Execute(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class Steps : IProgress<string>
    {
        public List<string> Seen { get; } = [];

        public void Report(string value) => Seen.Add(value);
    }
}
