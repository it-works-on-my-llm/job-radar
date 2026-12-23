using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.Data;

namespace JobRadar.App.Tests;

public sealed class PostingListViewModelTests : IAsyncLifetime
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
    public async Task AllIsNewestFirstAndCuratedIsCuratedByScore()
    {
        var a = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-3), 80, curated: true);
        var b = await Seed.Add("Gadget Engineer", Seed.Now.AddHours(-2), 90, curated: true);
        var c = await Seed.Add("Gizmo Engineer", Seed.Now.AddHours(-1), 40);
        var d = await Seed.Add("Sprocket Engineer", Seed.Now.AddMinutes(-30));

        var all = await Loaded(PostingView.All);
        var curated = await Loaded(PostingView.Curated);

        Assert.Equal([d, c, b, a], all.Rows.Select(r => r.Id));
        Assert.Equal("4 postings", all.Header);
        Assert.Equal([b, a], curated.Rows.Select(r => r.Id));
        Assert.Equal("2 postings scoring 60 or more", curated.Header);
        Assert.False(all.IsEmpty || curated.IsEmpty);
    }

    [AvaloniaFact]
    public async Task RowsShowScorePlaceStateAgeAndAnAccessibleName()
    {
        var scored = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-3), 80.6, curated: true);
        var old = await Seed.Add("Gadget Engineer", Seed.Now.AddDays(-2), location: null, workplace: 0);
        var excluded = await Seed.Add("Gizmo Engineer", Seed.Now.AddMinutes(-20), 10, excluded: true);

        var rows = (await Loaded(PostingView.All)).Rows.ToDictionary(r => r.Id);

        Assert.Equal(("80", "Example Co, Berlin, Remote", "3 h", PostingState.New), (rows[scored].ScoreText, rows[scored].Details, rows[scored].Age, rows[scored].State));
        Assert.Equal(("\u2014", "Example Co", "2 d"), (rows[old].ScoreText, rows[old].Details, rows[old].Age));
        Assert.Equal((true, false, "20 min"), (rows[excluded].Excluded, rows[scored].Excluded, rows[excluded].Age));
        Assert.Equal("Widget Engineer, Example Co, score 80, New", rows[scored].AccessibleName);
        Assert.Equal("Gadget Engineer, Example Co, unscored, New", rows[old].AccessibleName);
        Assert.Equal("Gizmo Engineer, Example Co, score 10, New, excluded", rows[excluded].AccessibleName);
    }

    [Theory]
    [InlineData(59.96, "59")]
    [InlineData(87.43, "87")]
    [InlineData(100, "100")]
    [InlineData(0, "0")]
    public void ScoresRoundDown(double score, string shown)
    {
        var item = new PostingListItem(1, 1, "Widget Engineer", null, null, null, Seed.Now, null, false, false, score, false, false, PostingState.New);

        Assert.Equal(shown, new PostingRowViewModel(item, Seed.Now).ScoreText);
    }

    [AvaloniaFact]
    public async Task SearchFiltersIgnoringCaseAndAccents()
    {
        var engineer = await Seed.Add("Ing\u00e9nieur logiciel", Seed.Now.AddHours(-3));
        var designer = await Seed.Add("Designer", Seed.Now.AddHours(-2), company: "Atelier Nord", location: "Z\u00fcrich");
        var list = await Loaded(PostingView.All);

        list.Filter("ingenieur");
        Assert.Equal([engineer], list.Rows.Select(r => r.Id));
        list.Filter("ATELIER");
        Assert.Equal([designer], list.Rows.Select(r => r.Id));
        list.Filter("zurich");
        Assert.Equal([designer], list.Rows.Select(r => r.Id));
        list.Filter("");
        Assert.Equal(2, list.Rows.Count);
    }

    [AvaloniaFact]
    public async Task AReloadReadsOffTheUiThreadAndKeepsTheSelection()
    {
        await Seed.Add("Widget Engineer", Seed.Now.AddHours(-3));
        var kept = await Seed.Add("Gadget Engineer", Seed.Now.AddHours(-2));
        List<bool> onUiThread = [];
        var real = Seed.Data;
        var list = await Loaded(PostingView.All, real with { Read = (view, dismissed) => { lock (onUiThread) { onUiThread.Add(Dispatcher.UIThread.CheckAccess()); } return real.Read(view, dismissed); } });
        list.Selected = list.Rows.Single(r => r.Id == kept);

        var added = await Seed.Add("Gizmo Engineer", Seed.Now.AddHours(-1));
        await list.ReloadAsync();

        Assert.Equal([added, kept], list.Rows.Select(r => r.Id).Take(2));
        Assert.Equal(kept, list.Selected?.Id);
        // Selecting a posting also marks it seen, which reloads again; every read is off the UI thread.
        lock (onUiThread)
        {
            Assert.NotEmpty(onUiThread);
            Assert.DoesNotContain(true, onUiThread);
        }
    }

    [AvaloniaFact]
    public async Task ReloadsAskedForDuringALoadBecomeOneMoreLoad()
    {
        var reads = 0;
        using var gate = new ManualResetEventSlim();
        var real = Seed.Data;

        // The read waits for the gate, but never forever: a read that blocks the caller times out and fails the load.
        var list = new PostingListViewModel(PostingView.All, real with
        {
            Read = (view, dismissed) =>
            {
                Interlocked.Increment(ref reads);
                return gate.Wait(TimeSpan.FromSeconds(5)) ? real.Read(view, dismissed) : throw new TimeoutException("The gate never opened.");
            },
        }, Seed.Time);

        var loads = new[] { list.ReloadAsync(), list.ReloadAsync(), list.ReloadAsync() };
        gate.Set();
        await Task.WhenAll(loads);

        Assert.Equal((2, "0 postings"), (reads, list.Header));
    }

    [AvaloniaFact]
    public async Task EmptyListsSayWhy()
    {
        var (all, curated) = (await Loaded(PostingView.All), await Loaded(PostingView.Curated));

        Assert.Equal((true, "No postings yet."), (all.IsEmpty, all.EmptyMessage));
        Assert.Equal((true, "Nothing scores 60 or more right now."), (curated.IsEmpty, curated.EmptyMessage));
    }

    [AvaloniaFact]
    public async Task TheCuratedHeaderUsesTheActiveRuleSetsThreshold()
    {
        await Seed.ActivateThresholdAsync(70);
        await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), 75, curated: true);

        Assert.Equal("1 posting scoring 70 or more", (await Loaded(PostingView.Curated)).Header);
    }

    private async Task<PostingListViewModel> Loaded(PostingView view, PostingData? data = null)
    {
        var list = new PostingListViewModel(view, data ?? Seed.Data, Seed.Time);
        await list.ReloadAsync();
        return list;
    }
}
