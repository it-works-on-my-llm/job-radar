using Avalonia.Automation;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;

namespace JobRadar.App.Tests;

public sealed class DetailPaneTests : IAsyncLifetime
{
    private PostingSeed? _seed;

    private PostingSeed Seed => _seed ?? throw new InvalidOperationException("Not initialized.");

    public async ValueTask InitializeAsync() => _seed = await PostingSeed.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        if (_seed is { } seed)
        {
            await seed.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task TheDetailLoadsOffTheUiThreadAndFollowsTheSelection()
    {
        var a = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-2), company: "Northwind", location: "Austin", workplace: 2);
        var b = await Seed.Add("Gadget Engineer", Seed.Now.AddHours(-1));
        List<bool> onUiThread = [];
        var real = Seed.Data;
        var (model, window) = await Show(real with { ReadDetail = id => { lock (onUiThread) { onUiThread.Add(Dispatcher.UIThread.CheckAccess()); } return real.ReadDetail(id); } });
        Assert.Equal((true, PostingDetailViewModel.NothingSelected), (window.DetailMessage.IsVisible, window.DetailMessage.Text));

        await Select(model, window, a);
        Assert.Equal(("Widget Engineer", "Northwind, Austin, Hybrid", "Not scored yet."), (window.DetailTitle.Text, window.DetailFacts.Text, model.Detail?.Content?.ScoreLine));
        await Select(model, window, b);
        Assert.Equal("Gadget Engineer", window.DetailTitle.Text);

        window.PostingList.SelectedItem = null;
        await Until(() => window.DetailMessage.IsVisible);
        Assert.Equal((PostingDetailViewModel.NothingSelected, false), (window.DetailMessage.Text, window.DetailBody.IsVisible));
        lock (onUiThread)
        {
            Assert.Equal([false, false], onUiThread);
        }
    }

    [AvaloniaFact]
    public async Task AFastSecondSelectionWins()
    {
        var a = await Seed.Add("Slow Engineer", Seed.Now.AddHours(-2));
        var b = await Seed.Add("Fast Engineer", Seed.Now.AddHours(-1));
        using var gate = new ManualResetEventSlim();
        var real = Seed.Data;
        var detail = new PostingDetailViewModel(
            id => id == a && !gate.Wait(TimeSpan.FromSeconds(5)) ? throw new TimeoutException("The gate never opened.") : real.ReadDetail(id),
            _ => Task.CompletedTask);
        var rows = Rows(await Loaded(real));

        var slow = detail.ShowAsync(rows[a]);
        await detail.ShowAsync(rows[b]);
        gate.Set();
        await slow;

        Assert.Equal(("Fast Engineer", b), (detail.Content?.Title, detail.Row?.Id));
    }

    [AvaloniaFact]
    public async Task AScoredPostingShowsItsScoreAndLiveState()
    {
        var id = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), 80.6, curated: true);
        var (model, window) = await Show();

        await Select(model, window, id);
        await Until(() => model.Detail?.Row?.State == JobRadar.Data.PostingState.Seen);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Score 80 \u00b7 Seen", window.DetailScore.Inlines?.Text);
        Assert.Equal("Posting details", AutomationProperties.GetName(window.DetailPane));
        Assert.Equal("Open original", window.OpenOriginalButton.Content);
    }

    [AvaloniaFact]
    public async Task OpenOriginalShowsTheExactAddressAndOpensOnlyOnConfirm()
    {
        const string Url = "https://jobs.example.com/listing/42?ref=radar&lang=en";
        var id = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), url: Url);
        List<Uri> opened = [];
        var (model, window) = await Show();
        model.OpenUri = uri => { opened.Add(uri); return Task.CompletedTask; };
        await Select(model, window, id);

        window.OpenOriginalButton.Command?.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, Url), (window.OpenConfirm.IsVisible, window.PendingUrlText.Text));
        Assert.Empty(opened);
        window.CancelOpenButton.Command?.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((false, 0), (window.OpenConfirm.IsVisible, opened.Count));

        window.OpenOriginalButton.Command?.Execute(null);
        window.ConfirmOpenButton.Command?.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([Url], opened.Select(u => u.OriginalString));
        Assert.False(window.OpenConfirm.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://jobs.example.com/listing")]
    public async Task OnlyWebAddressesAreOffered(string url)
    {
        var id = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), url: url);
        List<Uri> opened = [];
        var (model, window) = await Show();
        model.OpenUri = uri => { opened.Add(uri); return Task.CompletedTask; };
        await Select(model, window, id);

        window.OpenOriginalButton.Command?.Execute(null);
        window.ConfirmOpenButton.Command?.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal((false, false), (window.OpenOriginalButton.IsVisible, window.OpenConfirm.IsVisible));
        Assert.Empty(opened);
    }

    private static Dictionary<long, PostingRowViewModel> Rows(PostingListViewModel list) => list.Rows.ToDictionary(r => r.Id);

    private static async Task Select(MainWindowViewModel model, MainWindow window, long id)
    {
        window.PostingList.SelectedItem = model.Current?.Rows.Single(r => r.Id == id);
        await Until(() => model.Detail?.Content?.Title is { } title && model.Detail.Row?.Id == id);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting.");
    }

    private async Task<PostingListViewModel> Loaded(PostingData data)
    {
        var list = new PostingListViewModel(JobRadar.Data.PostingView.All, data, Seed.Time);
        await list.ReloadAsync();
        return list;
    }

    private async Task<(MainWindowViewModel Model, MainWindow Window)> Show(PostingData? data = null)
    {
        var model = new MainWindowViewModel(Seed.Time);
        var window = new MainWindow { DataContext = model };
        window.Show();
        await model.ShowAsync(data ?? Seed.Data);
        Dispatcher.UIThread.RunJobs();
        return (model, window);
    }
}
