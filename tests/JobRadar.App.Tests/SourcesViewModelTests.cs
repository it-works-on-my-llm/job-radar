using System.Net;
using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.Data;
using JobRadar.Sources.Http;
using JobRadar.Sources.Tests;
using Microsoft.Data.Sqlite;

namespace JobRadar.App.Tests;

public sealed class SourcesViewModelTests : IAsyncDisposable
{
    private const string AcmeJobs = "https://boards-api.greenhouse.io/v1/boards/acme-co/jobs?content=true";

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-sources-tests-").FullName;
    private readonly ManualTime _time = new();
    private readonly StubHandler _stub = new();
    private AppHost? _host;
    private int _writeFailures;

    private AppHost Host => _host ?? throw new InvalidOperationException("Not started.");

    public async ValueTask DisposeAsync()
    {
        if (_host is { } host)
        {
            await host.DisposeAsync();
        }

        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [AvaloniaFact]
    public async Task TheBoardTypesStartWithFromTheAddressAndNoBoardsIsEmpty()
    {
        var sources = await Start();

        Assert.Equal(["From the address", "Ashby", "Greenhouse", "Lever", "Lever (EU)"], sources.Types.Select(t => t.Name));
        Assert.Equal([null, "ashby", "greenhouse", "lever", "lever-eu"], sources.Types.Select(t => t.Id));
        Assert.Equal((true, 0, "From the address"), (sources.IsEmpty, sources.Rows.Count, sources.SelectedType.Name));
    }

    [AvaloniaFact]
    public async Task AddingByAddressAddsTheBoardAndClearsTheInput()
    {
        _stub.On(AcmeJobs, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var sources = await Start();

        await Add(sources, "https://boards.greenhouse.io/Acme-Co");
        await Until(() => sources.Rows is [{ LastRun: not RunWords.NotFetched }]);

        Assert.Equal(("Added acme-co. Fetching it now.", "", false), (sources.Message, sources.Input, sources.IsEmpty));
        var row = Assert.Single(sources.Rows);
        Assert.Equal(("acme-co", "Greenhouse", "acme-co", true), (row.Name, row.TypeName, row.Key, row.IsEnabled));
        Assert.Equal("acme-co, Greenhouse, on, Failed: the board wasn't found (HTTP 404)", row.AccessibleName);
    }

    [AvaloniaFact]
    public async Task ARejectionShowsTheReasonAndAddsNothing()
    {
        var sources = await Start();

        await Add(sources, "https://example.com/acme");

        Assert.Equal(("That isn't a Greenhouse, Lever or Ashby board address.", "https://example.com/acme"), (sources.Message, sources.Input));
        Assert.Empty(Host.ListBoards());
        Assert.Empty(_stub.Requests);
    }

    [AvaloniaFact]
    public async Task ABoardAlreadyTrackedSaysSo()
    {
        _stub.On(AcmeJobs, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var sources = await Start();
        await Add(sources, "acme-co", "greenhouse");

        await Add(sources, "https://job-boards.greenhouse.io/ACME-CO");

        Assert.Equal("acme-co is already tracked.", sources.Message);
        Assert.Single(Host.ListBoards());
    }

    [AvaloniaFact]
    public async Task AddIsOffWhileAnAddRunsAndADoubleSubmitAddsOnce()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adds = 0;
        var sources = await Start(data => data with
        {
            Add = async (text, type) =>
            {
                Interlocked.Increment(ref adds);
                await gate.Task;
                return await data.Add(text, type);
            },
        });
        _stub.On(AcmeJobs, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        sources.Input = "acme-co";
        sources.SelectedType = sources.Types.Single(t => t.Id == "greenhouse");

        sources.AddCommand.Execute(null);
        sources.AddCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, false), (sources.IsAdding, sources.AddCommand.CanExecute(null)));

        gate.SetResult();
        await Until(() => !sources.IsAdding);
        Assert.Equal((1, "Added acme-co. Fetching it now.", true), (Volatile.Read(ref adds), sources.Message, sources.AddCommand.CanExecute(null)));
    }

    [AvaloniaFact]
    public async Task ADuplicateTheDatabaseRefusesReadsAsAlreadyTracked()
    {
        var sources = await Start(data => data with
        {
            Add = (_, _) => throw new SqliteException("UNIQUE constraint failed: source.definition_id, source.board_key", 19, 2067),
        });

        await Add(sources, "acme-co", "greenhouse");

        Assert.Equal(("That board is already tracked.", 0), (sources.Message, _writeFailures));
    }

    [AvaloniaFact]
    public async Task AnAddThatFailsOtherwiseIsReportedAsAWriteFailure()
    {
        var sources = await Start(data => data with { Add = (_, _) => throw new SqliteException("disk I/O error", 10, 10) });

        await Add(sources, "acme-co", "greenhouse");

        Assert.Equal(("", 1, "acme-co"), (sources.Message, _writeFailures, sources.Input));
    }

    [AvaloniaFact]
    public async Task TurningABoardOffSavesItAndAFailedSaveIsReported()
    {
        _stub.On(AcmeJobs, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var fail = false;
        var sources = await Start(data => data with
        {
            SetEnabled = (id, enabled) => fail ? throw new InvalidOperationException("No.") : data.SetEnabled(id, enabled),
        });
        await Add(sources, "acme-co", "greenhouse");

        await Until(() => sources.Rows is [{ LastRun: not RunWords.NotFetched }]);

        // The switched row reads as off before the save ends, so wait for the stored status, then for the reload's new row.
        var switched = Assert.Single(sources.Rows);
        switched.IsEnabled = false;
        await Until(() => Host.Sources?.GetSource(switched.Id)?.Status == SourceStatus.Disabled);
        await Until(() => sources.Rows is [{ IsEnabled: false, FetchNowCommand: var fetch } row] && row != switched && !fetch.CanExecute(null));
        Assert.Equal(SourceStatus.Disabled, Host.Sources?.GetSource(sources.Rows[0].Id)?.Status);

        fail = true;
        sources.Rows[0].IsEnabled = true;
        await Until(() => _writeFailures == 1 && sources.Rows is [{ IsEnabled: false }]);
        Assert.Equal("acme-co, Greenhouse, off, Failed: the board wasn't found (HTTP 404)", sources.Rows[0].AccessibleName);
    }

    [AvaloniaFact]
    public async Task FetchNowFetchesAndTheRowShowsTheNewRun()
    {
        var fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "greenhouse-jobs.json"));
        var fetches = 0;
        _stub.On(AcmeJobs, _ => Interlocked.Increment(ref fetches) == 1
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(fixture, Encoding.UTF8, "application/json") });
        var sources = await Start();
        await Add(sources, "acme-co", "greenhouse");
        await Until(() => sources.Rows is [{ LastRun: var first }] && first.StartsWith("Failed", StringComparison.Ordinal));

        await sources.Rows[0].FetchNowCommand.ExecuteAsync(null);
        await Until(() => sources.Rows is [{ LastRun: var last }] && last.StartsWith("Fetched", StringComparison.Ordinal));

        Assert.Equal((2, "Fetching acme-co now."), (Volatile.Read(ref fetches), sources.Message));
        Assert.Matches(@"^Fetched 0 min ago · \d+ postings$", sources.Rows[0].LastRun);
    }

    private static async Task Add(SourcesViewModel sources, string text, string? type = null)
    {
        sources.Input = text;
        sources.SelectedType = sources.Types.Single(t => t.Id == type);
        await sources.AddCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting.");
    }

    // A started host on a temporary folder with the offline fetcher, and the page loaded; runs reload it on the UI thread.
    private async Task<SourcesViewModel> Start(Func<SourcesData, SourcesData>? change = null)
    {
        var host = _host = new AppHost(_ => new HttpFetcher(_stub));
        await host.StartAsync(_folder, _time, null, TestContext.Current.CancellationToken);
        var data = SourcesData.From(host);
        var sources = new SourcesViewModel(change is null ? data : change(data), _time);
        sources.WriteFailed += (_, _) => _writeFailures++;
        host.PostingsChanged += (_, _) => Dispatcher.UIThread.Post(() => _ = sources.ReloadAsync());
        await sources.ReloadAsync();
        return sources;
    }
}
