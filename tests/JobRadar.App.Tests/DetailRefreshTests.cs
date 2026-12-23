using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.Data;
using JobRadar.Sources.RichText;

namespace JobRadar.App.Tests;

[Collection(typeof(KeyboardFocusTests))]
public sealed class DetailRefreshTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task AnHourlyRunUpdatesTheScoreAndKeepsTheScrollPositionTheFocusAndTheOpenQuestion()
    {
        await using var hosted = await HostedWindow.StartAsync(WithDescription);
        var window = hosted.Window;
        await Open(hosted);
        window.OpenOriginalButton.Focus();
        hosted.Press(PhysicalKey.Space);
        window.CancelOpenButton.Focus();
        window.DetailPane.Offset = new Vector(0, 200);
        Dispatcher.UIThread.RunJobs();
        var (score, paragraph) = (hosted.Model.Detail?.Content?.ScoreLine, window.DescriptionView.Children[0]);
        List<PostingDetailContent?> shown = [];
        hosted.Model.Detail?.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PostingDetailViewModel.Content))
            {
                shown.Add(hosted.Model.Detail.Content);
            }
        };

        // 48 hours on, so freshness has decayed.
        hosted.Time.Advance(TimeSpan.FromHours(48));
        await hosted.Host.LastHourlyRun;
        await HostedWindow.Until(() => hosted.Model.Detail?.Content?.ScoreLine is { } now && now != score);

        Assert.DoesNotContain(null, shown);
        Assert.Equal((200, true, true), (window.DetailPane.Offset.Y, window.OpenConfirm.IsVisible, window.CancelOpenButton.IsFocused));
        Assert.Same(paragraph, window.DescriptionView.Children[0]);
        Assert.Contains(hosted.Model.Detail?.Content?.Factors ?? [], f => f.Evidence.Contains("posted 48 hours ago", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task ARuleChangeUpdatesTheVerdictAndAChangedDescriptionIsBuiltAgain()
    {
        await using var hosted = await HostedWindow.StartAsync(WithDescription);
        await Open(hosted);
        Assert.Equal("Curated", hosted.Window.DetailVerdict.Text);

        await hosted.Host.SetThresholdAsync(90, Ct);
        await HostedWindow.Until(() => hosted.Window.DetailVerdict.Text == "19 points below Curated");

        var posting = HostedWindow.Posting(1, hosted.Time.GetUtcNow()) with { DescriptionHash = new byte[16], DescriptionData = Describe(1, "Changed") };
        await (hosted.Host.Postings?.IngestAsync(1, [posting], false, hosted.Time.GetUtcNow(), cancellationToken: Ct) ?? throw new InvalidOperationException("Not started."));
        hosted.Model.OnPostingsChanged();
        await HostedWindow.Until(() => hosted.Window.DescriptionView.Children.Count == 1);
        Assert.Equal("Changed 1", ((hosted.Window.DescriptionView.Children[0] as SelectableTextBlock)?.Inlines?[0] as Avalonia.Controls.Documents.Run)?.Text);
    }

    [AvaloniaFact]
    public async Task ANewerSelectionWinsOverARefreshAndAFailedRefreshKeepsWhatIsShown()
    {
        await using var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(1, 2));
        var rows = hosted.Model.Current?.Rows ?? [];
        var views = hosted.Host.Views ?? throw new InvalidOperationException("Not started.");
        using var gate = new ManualResetEventSlim(true);
        var fail = false;
        var detail = new PostingDetailViewModel(
            id => fail ? throw new InvalidOperationException("No.") : id == rows[0].Id && !gate.Wait(TimeSpan.FromSeconds(5)) ? throw new TimeoutException("The gate never opened.") : new(views.GetPostingDetail(id), 60),
            _ => Task.CompletedTask);

        await detail.ShowAsync(rows[0]);
        gate.Reset();
        var refresh = detail.RefreshAsync();
        await detail.ShowAsync(rows[1]);
        var second = detail.Content;
        gate.Set();
        await refresh;
        Assert.NotNull(second);
        Assert.Same(second, detail.Content);

        fail = true;
        await detail.RefreshAsync();
        Assert.Same(second, detail.Content);
        Assert.Null(detail.Message);
    }

    private static byte[] Describe(int paragraphs, string text) =>
        RichDocumentCodec.Encode(new RichDocument([.. Enumerable.Range(1, paragraphs).Select(n => new Paragraph([new Text($"{text} {n}")]))]));

    private static async Task WithDescription(SourceStore sources, PostingStore postings, DateTimeOffset now)
    {
        var board = await sources.AddSourceAsync("greenhouse", HostedWindow.Board, null, Ct);
        await sources.SetStatusAsync(board, SourceStatus.Disabled, Ct);
        var posting = HostedWindow.Posting(1, now) with { DescriptionHash = Enumerable.Repeat((byte)1, 16).ToArray(), DescriptionData = Describe(60, "Paragraph") };
        await postings.IngestAsync(board, [posting], false, now, cancellationToken: Ct);
    }

    private static async Task Open(HostedWindow hosted)
    {
        hosted.Window.PostingList.SelectedItem = hosted.Model.Current?.Rows[0];
        await HostedWindow.Until(() => hosted.Model.Detail?.Content is not null && hosted.Model.Current?.Selected?.State == PostingState.Seen);
    }
}
