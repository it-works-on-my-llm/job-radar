using Avalonia.Automation;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using JobRadar.Data;

namespace JobRadar.App.Tests;

[Collection(typeof(KeyboardFocusTests))]
public sealed class CuratedBannerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task NewCuratedPostingsAddUpWithoutTakingFocusAndShowOpensThem()
    {
        await using var hosted = await HostedWindow.StartAsync();
        var (window, model) = (hosted.Window, hosted.Model);
        List<(int, int)> jobs = [(1, 0), (2, 54)];
        hosted.Lists(() => jobs);
        Assert.False(window.CuratedBanner.IsVisible);
        window.SearchBox.Focus();

        // One of the two is Curated: a new posting scores 92, and one from 54 hours ago 84.5.
        await hosted.Host.SetThresholdAsync(90, Ct);
        var board = (await hosted.Host.AddBoardAsync(HostedWindow.Board, "greenhouse", Ct)).SourceId ?? 0;
        await HostedWindow.Until(() => window.CuratedBanner.IsVisible);
        Assert.Equal(("1 new Curated posting", true), (window.CuratedBannerText.Text, window.SearchBox.IsFocused));
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(window.CuratedBannerText));

        // The first is listed again, which counts nothing twice.
        jobs = [.. jobs, (3, 0), (4, 0)];
        Assert.True(hosted.Host.FetchNow(board));
        await HostedWindow.Until(() => window.CuratedBannerText.Text == "3 new Curated postings");
        model.OnPostingsChanged([.. (hosted.Host.Views?.ListPostings(PostingView.Curated) ?? []).Select(p => p.Id)]);
        await HostedWindow.Until(() => model.Current?.Rows.Count == 4);
        Assert.Equal(("3 new Curated postings", true), (window.CuratedBannerText.Text, window.SearchBox.IsFocused));

        window.Tabs.SelectedItem = window.SettingsTab;
        window.ShowCuratedButton.Focus();
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => model.Current is { View: PostingView.Curated, Rows.Count: 3 } && window.CuratedButton.IsFocused);
        Assert.All(model.Current?.Rows ?? [], row => Assert.Equal(PostingState.New, row.State));
        Assert.Equal((false, true), (window.CuratedBanner.IsVisible, window.CuratedButton.IsChecked));
        Assert.Same(window.PostingsTab, window.Tabs.SelectedItem);
    }

    [AvaloniaFact]
    public async Task ARepostCountsUnlessItWasDismissedAndDismissHidesTheBanner()
    {
        long board = 0;
        await using var hosted = await HostedWindow.StartAsync(async (sources, postings, now) =>
        {
            board = await sources.AddSourceAsync("greenhouse", HostedWindow.Board, null, Ct);
            await sources.SetStatusAsync(board, SourceStatus.Disabled, Ct);
            var old = now.AddDays(-70);
            await postings.IngestAsync(board, [HostedWindow.Posting(1, old), HostedWindow.Posting(2, old)], false, old, cancellationToken: Ct);
            await postings.SetDismissedAsync(HostedWindow.Posting(2, old).SeenKey, true, Ct);
        });
        var (window, model) = (hosted.Window, hosted.Model);
        hosted.Lists(() => [(1, 0), (2, 0)]);

        // Age counts from the first sighting, so a repost of an old posting scores 77 under the starter rules.
        await hosted.Host.SetThresholdAsync(76, Ct);
        await hosted.Host.SetBoardEnabledAsync(board, true, Ct);
        await HostedWindow.Until(() => window.CuratedBanner.IsVisible);
        Assert.Equal("1 new Curated posting", window.CuratedBannerText.Text);
        Assert.All(hosted.Host.Postings?.ListBySource(board) ?? [], p => Assert.True(p.Reposted));

        window.DismissCuratedButton.Focus();
        hosted.Press(PhysicalKey.Space);
        Assert.Equal((false, PostingView.All, true), (window.CuratedBanner.IsVisible, model.CurrentView, window.PostingsTab.IsFocused));
    }

    [AvaloniaFact]
    public async Task RescoringAndSavingRulesNeverCountAsNew()
    {
        await using var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(1));
        var host = hosted.Host;
        var changes = 0;
        host.PostingsChanged += (_, _) => Interlocked.Increment(ref changes);

        // Out of Curated, then back in, and then an hourly rescore while it's Curated.
        await host.SetThresholdAsync(95, Ct);
        await host.SetThresholdAsync(20, Ct);
        hosted.Time.Advance(AppHost.HourlyInterval);
        await host.LastHourlyRun;
        await HostedWindow.Until(() => Volatile.Read(ref changes) == 3);

        Assert.Single(host.Views?.ListPostings(PostingView.Curated) ?? []);
        Assert.False(hosted.Window.CuratedBanner.IsVisible);
    }
}
