using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Data;
using JobRadar.Sources.Http;
using JobRadar.Sources.Tests;
using Microsoft.Data.Sqlite;

namespace JobRadar.App.Tests;

/// <summary>A started host on a temporary folder with the offline fetcher, and the main window wired to it as the app wires it.</summary>
internal sealed class HostedWindow : IAsyncDisposable
{
    public const string Board = "example-co";

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-window-tests-").FullName;

    private HostedWindow()
    {
        Host = new AppHost(_ => new HttpFetcher(Stub));
        Model = new MainWindowViewModel(Time) { Status = MainWindowViewModel.ReadyStatus };
        Window = new MainWindow { DataContext = Model };
    }

    public ManualTime Time { get; } = new();

    public StubHandler Stub { get; } = new();

    public AppHost Host { get; }

    public MainWindowViewModel Model { get; }

    public MainWindow Window { get; }

    /// <summary>Seeds the database before the host opens it, then starts the host and shows the window with the data loaded.</summary>
    public static async Task<HostedWindow> StartAsync(
        Func<SourceStore, PostingStore, DateTimeOffset, Task>? seed = null, Func<SourcesData, SourcesData>? sources = null, Func<SettingsData, SettingsData>? settings = null,
        Func<ProfileData, ProfileData>? profile = null, string? storedProfile = null)
    {
        var hosted = new HostedWindow();
        await using (var database = Database.Open(hosted._folder))
        {
            if (storedProfile is not null)
            {
                await new SettingStore(database.Writer, database.Reader).SetAsync(SettingStore.ProfileKey, storedProfile);
            }

            await (seed?.Invoke(new(database.Writer, database.Reader), new(database.Writer, database.Reader), hosted.Time.GetUtcNow()) ?? Task.CompletedTask);
        }

        var (host, model) = (hosted.Host, hosted.Model);
        await host.StartAsync(hosted._folder, hosted.Time);
        host.PostingsChanged += (_, e) => model.OnPostingsChanged(e.NewCurated);
        hosted.Window.Show();
        var data = host is { Views: { } views, Postings: { } postings, Scores: { } scores } ? PostingData.From(views, postings, scores) : throw new InvalidOperationException("Not started.");
        var (boards, stored, wanted) = (SourcesData.From(host), SettingsData.From(host), ProfileData.From(host));
        await model.ShowAsync(data, sources?.Invoke(boards) ?? boards, settings?.Invoke(stored) ?? stored, profile?.Invoke(wanted) ?? wanted);
        Dispatcher.UIThread.RunJobs();
        return hosted;
    }

    /// <summary>A posting as a run of the board would bring it in. New, it scores 92 under the starter rules with nothing set in the profile.</summary>
    public static IncomingPosting Posting(int job, DateTimeOffset at, int workplace = 1) => new(
        SeenKey.Compute("greenhouse", Board, $"{job}"), $"{job}", "Widget Engineer", $"https://jobs.example.com/{job}", null, null,
        new PostingFields("Widget Engineer", null, null, null, null, "Example Co", null, null, workplace, null, null, null, null, null, null, at.ToUnixTimeSeconds(), null, null, null));

    /// <summary>Adds the board, turned off so nothing fetches it, with these postings.</summary>
    public static Func<SourceStore, PostingStore, DateTimeOffset, Task> WithPostings(params int[] jobs) => async (sources, postings, now) =>
    {
        var board = await sources.AddSourceAsync("greenhouse", Board, null);
        await sources.SetStatusAsync(board, SourceStatus.Disabled);
        await postings.IngestAsync(board, [.. jobs.Select(job => Posting(job, now))], false, now);
    };

    /// <summary>Answers the board's fetches with whatever <paramref name="jobs"/> returns at the time: job ids and how many hours ago each was published.</summary>
    public void Lists(Func<IEnumerable<(int Id, int HoursOld)>> jobs) =>
        Stub.On($"https://boards-api.greenhouse.io/v1/boards/{Board}/jobs?content=true", _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                new JsonObject
                {
                    ["jobs"] = new JsonArray([.. jobs().Select(job => new JsonObject
                    {
                        ["id"] = job.Id, ["title"] = "Widget Engineer", ["absolute_url"] = $"https://jobs.example.com/{job.Id}",
                        ["location"] = new JsonObject { ["name"] = "Remote" }, ["company_name"] = "Example Co", ["first_published"] = Time.GetUtcNow().AddHours(-job.HoursOld).ToString("O"),
                    })]),
                }.ToJsonString(), Encoding.UTF8, "application/json"),
        });

    public void Execute(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Join(_folder, "jobradar.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Window.KeyPressQwerty(key, modifiers);
        Window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    public static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting.");
        Dispatcher.UIThread.RunJobs();
    }

    public async ValueTask DisposeAsync()
    {
        Window.Close();
        await Host.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }
}
