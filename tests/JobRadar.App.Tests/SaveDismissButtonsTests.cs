using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.Data;

namespace JobRadar.App.Tests;

/// <summary>The detail pane's Save and Dismiss buttons, and dismissed postings in the All view.</summary>
[Collection(typeof(KeyboardFocusTests))]
public sealed class SaveDismissButtonsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheButtonsSaveUnsaveAndDismissAsTheKeysDo(bool mouse)
    {
        await using var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(1, 2, 3));
        var window = hosted.Window;
        var ids = hosted.Model.Current?.Rows.Select(r => r.Id).ToList() ?? [];
        await Open(hosted, ids[1]);
        Assert.Equal(("Save", "Save (S)", "Save Widget Engineer"), Shown(window.SaveButton));
        Assert.Equal(("Dismiss", "Dismiss (D)", "Dismiss Widget Engineer"), Shown(window.DismissButton));

        Press(hosted, window.SaveButton, mouse);
        await HostedWindow.Until(() => Row(hosted, ids[1])?.State == PostingState.Saved && window.SaveButton.IsFocused);
        Assert.Equal(PostingState.Saved, Stored(hosted, ids[1]));
        Assert.Equal(("Unsave", "Unsave (S)", "Unsave Widget Engineer"), Shown(window.SaveButton));

        Press(hosted, window.SaveButton, mouse);
        await HostedWindow.Until(() => Row(hosted, ids[1])?.State == PostingState.Seen && window.SaveButton.IsFocused);
        Assert.Equal((PostingState.Seen, "Save"), (Stored(hosted, ids[1]), window.SaveButton.Content));

        // Dismissed postings are hidden, so the row leaves, the next one is selected and focus goes to the list.
        Press(hosted, window.DismissButton, mouse);
        await HostedWindow.Until(() => Row(hosted, ids[1]) is null && window.PostingList.IsKeyboardFocusWithin);
        Assert.Equal((PostingState.Dismissed, ids[2]), (Stored(hosted, ids[1]), hosted.Model.Current?.Selected?.Id));
        Assert.Equal("2 postings", window.HeaderText.Text);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhileDismissedPostingsAreShownOneStaysSelectedAndComesBackAsItWas(bool mouse)
    {
        await using var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(1, 2, 3));
        var window = hosted.Window;
        var ids = hosted.Model.Current?.Rows.Select(r => r.Id).ToList() ?? [];
        Press(hosted, window.ShowDismissedBox, mouse);
        await Open(hosted, ids[1]);
        Press(hosted, window.SaveButton, mouse);
        await HostedWindow.Until(() => Row(hosted, ids[1])?.State == PostingState.Saved);

        Press(hosted, window.DismissButton, mouse);
        await HostedWindow.Until(() => Row(hosted, ids[1])?.State == PostingState.Dismissed && window.DismissButton.IsFocused);
        Assert.Equal((PostingState.Dismissed, ids[1], "3 postings"), (Stored(hosted, ids[1]), hosted.Model.Current?.Selected?.Id, window.HeaderText.Text));
        Assert.Equal(("Bring back", "Bring back (D)", "Bring back Widget Engineer"), Shown(window.DismissButton));
        Assert.False(window.SaveButton.IsEffectivelyEnabled);

        Press(hosted, window.DismissButton, mouse);
        await HostedWindow.Until(() => Row(hosted, ids[1])?.State == PostingState.Saved && window.DismissButton.IsFocused);
        Assert.Equal((PostingState.Saved, ids[1]), (Stored(hosted, ids[1]), hosted.Model.Current?.Selected?.Id));
        Assert.Equal(("Dismiss", "Unsave", true), (window.DismissButton.Content, window.SaveButton.Content, window.SaveButton.IsEffectivelyEnabled));
        Assert.False(window.CuratedBanner.IsVisible);
    }

    [AvaloniaFact]
    public async Task DBringsADismissedPostingBackAndNeverShowsTheBanner()
    {
        await using var hosted = await HostedWindow.StartAsync(WithOneDismissed(1, 2));
        var window = hosted.Window;
        window.ShowDismissedBox.IsChecked = true;
        await HostedWindow.Until(() => hosted.Model.Current?.Rows.Count == 2);
        var id = hosted.Model.Current?.Rows.Single(r => r.State == PostingState.Dismissed).Id ?? 0;
        await Open(hosted, id);
        Assert.True(window.PostingList.ContainerFromItem(window.PostingList.SelectedItem ?? "")?.Focus());

        // S does nothing until it's back.
        hosted.Press(PhysicalKey.S);
        hosted.Press(PhysicalKey.D);
        await HostedWindow.Until(() => Row(hosted, id)?.State == PostingState.Seen && window.PostingList.IsKeyboardFocusWithin);
        Assert.Equal((PostingState.Seen, id), (Stored(hosted, id), hosted.Model.Current?.Selected?.Id));

        hosted.Press(PhysicalKey.D);
        await HostedWindow.Until(() => Row(hosted, id)?.State == PostingState.Dismissed && window.PostingList.IsKeyboardFocusWithin);
        Assert.Equal((id, false), (hosted.Model.Current?.Selected?.Id, window.CuratedBanner.IsVisible));
    }

    [AvaloniaFact]
    public async Task ShowDismissedIsOffAtStartAndOnlyChangesTheAllView()
    {
        await using var hosted = await HostedWindow.StartAsync(WithOneDismissed(1, 2));
        var (window, model) = (hosted.Window, hosted.Model);
        Assert.Equal((true, false, "1 posting"), (window.ShowDismissedBox.IsVisible, window.ShowDismissedBox.IsChecked, window.HeaderText.Text));
        Assert.DoesNotContain(model.Current?.Rows ?? [], r => r.State == PostingState.Dismissed);

        window.ShowDismissedBox.IsChecked = true;
        await HostedWindow.Until(() => window.HeaderText.Text == "2 postings");
        Assert.Contains(model.Current?.Rows ?? [], r => r.State == PostingState.Dismissed && r.AccessibleName.Contains("Dismissed", StringComparison.Ordinal));

        // Both postings score as Curated, but the dismissed one isn't listed there.
        window.CuratedButton.IsChecked = true;
        await HostedWindow.Until(() => model.Current is { View: PostingView.Curated, IsLoaded: true });
        Assert.Equal((false, 1), (window.ShowDismissedBox.IsVisible, model.Current?.Rows.Count));

        window.AllButton.IsChecked = true;
        await HostedWindow.Until(() => model.Current is { View: PostingView.All, Rows.Count: 2 });
        Assert.Equal((true, true), (window.ShowDismissedBox.IsVisible, window.ShowDismissedBox.IsChecked));
        window.ShowDismissedBox.IsChecked = false;
        await HostedWindow.Until(() => window.HeaderText.Text == "1 posting");
        Assert.DoesNotContain(model.Current?.Rows ?? [], r => r.State == PostingState.Dismissed);
    }

    [AvaloniaFact]
    public async Task AnEmptyAllViewSaysWhetherDismissedPostingsAreHidden()
    {
        await using (var empty = await HostedWindow.StartAsync())
        {
            Assert.Equal((true, "No postings yet."), (empty.Window.EmptyText.IsVisible, empty.Window.EmptyText.Text));
        }

        await using var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(1));
        var window = hosted.Window;
        await Open(hosted, hosted.Model.Current?.Rows[0].Id ?? 0);
        Press(hosted, window.DismissButton, mouse: false);

        // The list is empty and can't take focus, so the switch above it does.
        await HostedWindow.Until(() => window.EmptyText.IsVisible && window.AllButton.IsFocused);
        Assert.Equal(("No postings to show. Turn on Show dismissed to see the ones you dismissed.", "0 postings"), (window.EmptyText.Text, window.HeaderText.Text));

        window.ShowDismissedBox.IsChecked = true;
        await HostedWindow.Until(() => window.HeaderText.Text == "1 posting");
        Assert.False(window.EmptyText.IsVisible);
    }

    [AvaloniaFact]
    public async Task AFailedSaveChangesNothing()
    {
        await using var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(1, 2));
        var window = hosted.Window;
        var id = hosted.Model.Current?.Rows[0].Id ?? 0;
        await Open(hosted, id);
        hosted.Execute("""
            CREATE TRIGGER refuse_pin BEFORE UPDATE OF pinned ON posting BEGIN SELECT RAISE(ABORT, 'refused'); END;
            CREATE TRIGGER refuse_dismiss BEFORE UPDATE OF dismissed ON seen BEGIN SELECT RAISE(ABORT, 'refused'); END;
            """);

        foreach (var (button, text) in new[] { (window.SaveButton, "Save"), (window.DismissButton, "Dismiss") })
        {
            hosted.Model.Status = "";
            Press(hosted, button, mouse: false);
            await HostedWindow.Until(() => window.StatusText.Text == "Couldn't save that change." && button.IsFocused);
            Assert.Equal((text, PostingState.Seen, PostingState.Seen), (button.Content, Row(hosted, id)?.State, Stored(hosted, id)));
            Assert.Equal((id, 2), (hosted.Model.Current?.Selected?.Id, hosted.Model.Current?.Rows.Count));
        }
    }

    /// <summary>The board's postings, the first of them dismissed.</summary>
    private static Func<SourceStore, PostingStore, DateTimeOffset, Task> WithOneDismissed(params int[] jobs) => async (sources, postings, now) =>
    {
        await HostedWindow.WithPostings(jobs)(sources, postings, now);
        await postings.SetDismissedAsync(HostedWindow.Posting(jobs[0], now).SeenKey, true, Ct);
    };

    private static async Task Open(HostedWindow hosted, long id)
    {
        hosted.Window.PostingList.SelectedItem = Row(hosted, id);
        await HostedWindow.Until(() => hosted.Model.Detail?.Content is not null && hosted.Model.Current?.Selected?.State != PostingState.New);
    }

    private static void Press(HostedWindow hosted, Control control, bool mouse)
    {
        if (!mouse)
        {
            Assert.True(control.Focus());
            hosted.Press(PhysicalKey.Space);
            return;
        }

        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), hosted.Window) ?? throw new InvalidOperationException("Not on screen.");
        hosted.Window.MouseDown(at, MouseButton.Left);
        hosted.Window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static PostingRowViewModel? Row(HostedWindow hosted, long id) => hosted.Model.Current?.Rows.FirstOrDefault(r => r.Id == id);

    private static PostingState? Stored(HostedWindow hosted, long id) => hosted.Host.Views?.GetPostingDetail(id)?.Item.State;

    private static (object? Text, object? Tip, string? Name) Shown(Button button) => (button.Content, ToolTip.GetTip(button), AutomationProperties.GetName(button));
}
