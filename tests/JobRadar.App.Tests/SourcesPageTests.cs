using System.Net;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Data;
using JobRadar.Sources.Http;
using JobRadar.Sources.Tests;
using Microsoft.Data.Sqlite;

namespace JobRadar.App.Tests;

[Collection(typeof(KeyboardFocusTests))]
public sealed class SourcesPageTests : IAsyncDisposable
{
    private const string AcmeJobs = "https://boards-api.greenhouse.io/v1/boards/acme-co/jobs?content=true";

    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-sources-page-tests-").FullName;
    private readonly ManualTime _time = new();
    private readonly StubHandler _stub = new();
    private AppHost? _host;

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
    public async Task AnEmptyListSaysHowToStartAndControlsHaveAccessibleNames()
    {
        var (_, window) = await Show();
        var page = window.SourcesPage;

        Assert.Equal((true, "No boards yet. Paste a board address to start."), (page.BoardsEmptyText.IsEffectivelyVisible, page.BoardsEmptyText.Text));
        Assert.Equal(
            ["Board address or key", "Board type", "Add board", "Add result", "Boards", "Pages"],
            new Control[] { page.BoardInputBox, page.BoardTypeChoice, page.AddButton, page.AddMessage, page.BoardList, window.Tabs }.Select(AutomationProperties.GetName));
        Assert.Equal(["From the address", "Ashby", "Greenhouse", "Lever", "Lever (EU)"], page.BoardTypeChoice.Items.Cast<BoardTypeChoice>().Select(t => t.Name));
    }

    [AvaloniaFact]
    public async Task EnterAddsTheBoardAndItsRowAndControlsAreNamed()
    {
        _stub.On(AcmeJobs, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var (model, window) = await Show();
        var page = window.SourcesPage;

        page.BoardInputBox.Focus();
        window.KeyTextInput("https://boards.greenhouse.io/acme-co");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await Until(() => model.Sources is { IsAdding: false, Rows: [{ LastRun: not RunWords.NotFetched }] });
        Dispatcher.UIThread.RunJobs(); // Lays out the new row.

        Assert.Equal(("Added acme-co. Fetching it now.", "", false), (page.AddMessage.Text, page.BoardInputBox.Text, page.BoardsEmptyText.IsVisible));
        var container = page.BoardList.ContainerFromIndex(0) ?? throw new InvalidOperationException("No row.");
        Assert.Equal("acme-co, Greenhouse, on, Failed: the board wasn't found (HTTP 404)", AutomationProperties.GetName(container));
        var toggle = container.FindDescendantOfType<ToggleSwitch>() ?? throw new InvalidOperationException("No switch.");
        var fetch = container.GetVisualDescendants().OfType<Button>().First(b => b is not ToggleSwitch);
        Assert.Equal(["acme-co on or off", "Fetch acme-co now"], new Control[] { toggle, fetch }.Select(AutomationProperties.GetName));
    }

    [AvaloniaFact]
    public async Task TheAddButtonIsOffWhileAnAddRuns()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (model, window) = await Show(data => data with { Add = async (text, type) => { await gate.Task; return await data.Add(text, type); } });
        _stub.On(AcmeJobs, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var page = window.SourcesPage;
        page.BoardInputBox.Text = "https://jobs.lever.co/acme-co";

        window.SourcesPage.AddButton.Command?.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(page.AddButton.IsEffectivelyEnabled);

        gate.SetResult();
        await Until(() => page.AddButton.IsEffectivelyEnabled);
        Assert.Equal("Added acme-co. Fetching it now.", model.Sources?.Message);
    }

    [AvaloniaFact]
    public async Task AFailedSaveShowsInTheStatusLine()
    {
        var (model, window) = await Show(data => data with { Add = (_, _) => throw new InvalidOperationException("No.") });

        window.SourcesPage.BoardInputBox.Text = "https://jobs.lever.co/acme-co";
        await (model.Sources?.AddCommand.ExecuteAsync(null) ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Couldn't save that change.", window.StatusText.Text);
    }

    [AvaloniaFact]
    public async Task AFinishedRunReloadsTheBoards()
    {
        _stub.On(AcmeJobs, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var (model, window) = await Show();

        // Added behind the page's back, so only the run's PostingsChanged can bring the row in.
        await Host.AddBoardAsync("acme-co", "greenhouse", TestContext.Current.CancellationToken);
        await Until(() => window.SourcesPage.BoardList.ItemCount == 1);

        Assert.Equal("Failed: the board wasn't found (HTTP 404)", model.Sources?.Rows[0].LastRun);
    }

    [AvaloniaFact]
    public async Task CtrlTabSwitchesTabsAndTheViewKeysStillWork()
    {
        var (model, window) = await Show();
        window.Tabs.SelectedItem = window.PostingsTab;

        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control);
        Assert.Same(window.ProfileTab, window.Tabs.SelectedItem);
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control);
        Assert.Same(window.SourcesTab, window.Tabs.SelectedItem);
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Same(window.PostingsTab, window.Tabs.SelectedItem);
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Same(window.CreditsTab, window.Tabs.SelectedItem);
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control);

        window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
        await Until(() => model.CurrentView == PostingView.Curated);
        window.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.Control);
        await Until(() => model.CurrentView == PostingView.All);
        Assert.Same(window.PostingsTab, window.Tabs.SelectedItem);
    }

    [AvaloniaFact]
    public async Task TurningABoardOffFromTheKeyboardKeepsFocusSoDownMovesToTheNextBoard()
    {
        var (model, window) = await ShowTwoBoards();
        var list = window.SourcesPage.BoardList;
        var before = model.Sources?.Rows;
        Assert.True(Row(list, 0).FindDescendantOfType<ToggleSwitch>()?.Focus(NavigationMethod.Tab));

        Press(window, PhysicalKey.Space);
        await Until(() => !ReferenceEquals(before, model.Sources?.Rows) && model.Sources?.Rows is [{ Name: "acme-co", IsEnabled: false }, _]);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Row(list, 0).FindDescendantOfType<ToggleSwitch>()?.IsFocused);

        Press(window, PhysicalKey.ArrowDown);
        Assert.True(Row(list, 1).IsKeyboardFocusWithin);
        Assert.Equal([("acme-co", false), ("beta-co", true)], Host.ListBoards().Select(b => (b.BoardKey, b.Enabled)));
    }

    [AvaloniaFact]
    public async Task AReloadLeavesFocusAloneOnceItHasLeftTheList()
    {
        var (model, window) = await ShowTwoBoards();
        Assert.True(Row(window.SourcesPage.BoardList, 0).FindDescendantOfType<ToggleSwitch>()?.Focus());
        Assert.True(window.SourcesPage.BoardInputBox.Focus());

        await (model.Sources?.ReloadAsync() ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();

        Assert.True(window.SourcesPage.BoardInputBox.IsFocused);
    }

    [AvaloniaFact]
    public async Task ARowShowsTheKeyOnlyWhenTheNameIsSomethingElse()
    {
        var (_, window) = await Show(data => data with
        {
            List = () =>
            [
                new(1, "acme-co", "greenhouse", "Greenhouse", "acme-co", true, false, null),
                new(2, "Beta Company", "lever", "Lever", "beta-co", true, false, null),
            ],
        });
        var list = window.SourcesPage.BoardList;

        Assert.Equal(["acme-co", "Greenhouse", "Not fetched yet"], Lines(Row(list, 0)));
        Assert.Equal(["Beta Company", "Lever \u00b7 beta-co", "Not fetched yet"], Lines(Row(list, 1)));

        static IEnumerable<string?> Lines(Control row) => row.GetVisualDescendants().OfType<StackPanel>().First().Children.OfType<TextBlock>().Select(t => t.Text);
    }

    private static Control Row(ListBox list, int index) => list.ContainerFromIndex(index) ?? throw new InvalidOperationException("No row.");

    private static void Press(MainWindow window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    // acme-co and beta-co, each fetched once, so no fetch is left to reload the list during the test.
    private async Task<(MainWindowViewModel Model, MainWindow Window)> ShowTwoBoards()
    {
        _stub.On(AcmeJobs, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        _stub.On(AcmeJobs.Replace("acme-co", "beta-co", StringComparison.Ordinal), _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var (model, window) = await Show();
        await Host.AddBoardAsync("acme-co", "greenhouse", TestContext.Current.CancellationToken);
        await Host.AddBoardAsync("beta-co", "greenhouse", TestContext.Current.CancellationToken);
        await Until(() => model.Sources?.Rows is [{ LastRun: not RunWords.NotFetched }, { LastRun: not RunWords.NotFetched }]);
        Dispatcher.UIThread.RunJobs();
        return (model, window);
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

    // A started host on a temporary folder with the offline fetcher, wired as the app wires it, on the Sources tab.
    private async Task<(MainWindowViewModel Model, MainWindow Window)> Show(Func<SourcesData, SourcesData>? change = null)
    {
        var host = _host = new AppHost(_ => new HttpFetcher(_stub));
        await host.StartAsync(_folder, _time, null, TestContext.Current.CancellationToken);
        var model = new MainWindowViewModel(_time) { Status = MainWindowViewModel.ReadyStatus };
        host.PostingsChanged += (_, _) => model.OnPostingsChanged();
        var window = new MainWindow { DataContext = model };
        window.Show();
        window.Tabs.SelectedItem = window.SourcesTab;
        var data = SourcesData.From(host);
        var postings = host is { Views: { } views, Postings: { } stored, Scores: { } scores } ? PostingData.From(views, stored, scores) : throw new InvalidOperationException("Not started.");
        await model.ShowAsync(postings, change is null ? data : change(data));
        Dispatcher.UIThread.RunJobs();
        return (model, window);
    }
}
