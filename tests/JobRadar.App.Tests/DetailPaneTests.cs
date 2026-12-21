using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Rating;

namespace JobRadar.App.Tests;

public sealed class DetailPaneTests : IAsyncLifetime
{
    private static Evidence None => Evidence.None;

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
        Assert.False(window.ScoreBar.IsVisible);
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
    public async Task TheBarHasASegmentPerFactorSizedByItsPoints()
    {
        var id = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), 70, curated: true, explanation: Explain(70, curated: true, gap: 0,
            Factor("skills", 40, 50, None with { Matches = [Match("rust", TextField.Title)] }),
            Factor("remote", 20, 20, None with { Workplace = "remote" }),
            Factor("salary", 10, 20, None with { AnnualSalary = 85000, Currency = "EUR" }),
            Factor("company", 0, 10, None, missing: true)));
        var (model, window) = await Show();

        await Select(model, window, id);

        var segments = model.Detail?.Content?.Segments ?? [];
        Assert.Equal([("skills", 128d), ("remote", 64d), ("salary", 32d)], segments.Select(s => (s.Factor, s.Width)));
        Assert.Equal(192, model.Detail?.Content?.ThresholdLeft);
        Assert.Equal(("Score 70", "Curated", true), (model.Detail?.Content?.ScoreLine, window.DetailVerdict.Text, window.ScoreBar.IsVisible));
        Assert.Equal("Score bar: skills 40 points, remote 20 points, salary 10 points; Curated at 60", AutomationProperties.GetName(window.ScoreBar));
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public async Task TheThresholdMarkerStandsOutFromTheTrackInEitherTheme(string variant)
    {
        var id = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), 70, curated: true, explanation: Explain(70, curated: true, gap: 0,
            Factor("skills", 40, 50, None)));
        var (model, window) = await Show();
        window.RequestedThemeVariant = variant == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        await Select(model, window, id);

        // The track is a translucent fill, so what the eye sees is the track laid over the window's background.
        var background = Solid(window.TryFindResource("SolidBackgroundFillColorBaseBrush", window.ActualThemeVariant, out var found) ? found : null);
        var track = Over(Solid(window.ScoreTrack.Background), background);
        var marker = Solid(window.ThresholdMarker.Fill);

        Assert.True(Contrast(marker, track) >= 3, $"{variant}: marker {marker} on track {track} is {Contrast(marker, track):0.00}:1.");
    }

    [AvaloniaFact]
    public async Task EachFactorSaysWhatItFoundInWords()
    {
        var id = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), 42.25, explanation: Explain(42.25, curated: false, gap: 17.75,
            Factor("skills", 12.5, 30, None with { Matches = [Match("rust", TextField.Title), Match("go", TextField.Description), Match("rust", TextField.Title)] }),
            Factor("mode", 10, 20, None with { Workplace = "onsite" }),
            Factor("pay", 5, 20, None with { AnnualSalary = 85000, Currency = "EUR" }),
            Factor("fresh", 9.75, 10, None with { Hours = 30 }),
            Factor("employer", 5, 10, None with { Company = "Example Co" }),
            Factor("perks", 0, 10, None, missing: true),
            Factor("extras", 0, 10, None)));
        var (model, window) = await Show();

        await Select(model, window, id);

        Assert.Equal(
            [
                ("skills", "12.5 of 30 points", "matched rust (title), go (description)"),
                ("mode", "10 of 20 points", "work mode on-site"),
                ("pay", "5 of 20 points", "salary 85,000 EUR a year"),
                ("fresh", "9.8 of 10 points", "posted 30 hours ago"),
                ("employer", "5 of 10 points", "company Example Co"),
                ("perks", "0 of 10 points", "missing"),
                ("extras", "0 of 10 points", "nothing found"),
            ],
            model.Detail?.Content?.Factors.Select(f => (f.Name, f.Points, f.Evidence)) ?? []);
        Assert.Equal("17.8 points below Curated", window.DetailVerdict.Text);
        Assert.Equal(7, window.FactorList.ItemCount);
    }

    [AvaloniaFact]
    public async Task AnExcludedPostingShowsTheKnockOutThatFired()
    {
        var knockouts = new[] { new KnockoutResult("no-agencies", None with { Company = "Staffing Inc" }) };
        var id = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), 0, excluded: true,
            explanation: ScoreExplanation.Encode(new ScoreResult(0, true, false, 60, knockouts, [Factor("skills", 30, 50, None)], [])));
        var (model, window) = await Show();

        await Select(model, window, id);

        Assert.Equal(["Knock-out no-agencies: company Staffing Inc"], model.Detail?.Content?.Knockouts ?? []);
        Assert.Equal(("Excluded by a knock-out", 1), (window.DetailVerdict.Text, window.KnockoutList.ItemCount));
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

    private static Color Solid(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static Color Over(Color top, Color bottom)
    {
        var a = top.A / 255d;
        byte Mix(byte t, byte b) => (byte)Math.Round(t * a + b * (1 - a));
        return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }

    // WCAG contrast ratio of two opaque colours, from 1 (same) to 21 (black on white).
    private static double Contrast(Color x, Color y)
    {
        static double Channel(byte c) => c / 255d <= 0.03928 ? c / 255d / 12.92 : Math.Pow((c / 255d + 0.055) / 1.055, 2.4);
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (light, dark) = (Math.Max(Luminance(x), Luminance(y)), Math.Min(Luminance(x), Luminance(y)));
        return (light + 0.05) / (dark + 0.05);
    }

    private static ConceptMatch Match(string term, TextField field) => new(term, term, field, 0, term.Length);

    private static FactorResult Factor(string id, double points, double max, Evidence evidence, bool missing = false) =>
        new(id, "textConcepts", points / max, points, max, max - points, missing, evidence);

    private static byte[] Explain(double score, bool curated, double gap, params FactorResult[] factors) =>
        ScoreExplanation.Encode(new ScoreResult(score, false, curated, gap, [], factors, []));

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
