using Avalonia.Automation;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Data;

namespace JobRadar.App.Tests;

// Keyboard focus is shared by every headless window, so these run alone: no other test's window can take the focus
// between focusing a row and pressing a key.
[CollectionDefinition(DisableParallelization = true)]
public sealed class KeyboardFocusTests;

[Collection(typeof(KeyboardFocusTests))]
public sealed class KeyboardTriageTests : IAsyncLifetime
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
    public async Task STogglesSaveAndDDismissesMovingToTheNextRow()
    {
        var c = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-3));
        var b = await Seed.Add("Gadget Engineer", Seed.Now.AddHours(-2));
        var a = await Seed.Add("Gizmo Engineer", Seed.Now.AddHours(-1));
        var (model, window) = await Show();
        Focus(window, b);

        Press(window, PhysicalKey.S);
        await Until(() => Row(model, b)?.State == PostingState.Saved);
        Assert.Equal(PostingState.Saved, Stored(b));
        Press(window, PhysicalKey.S);
        await Until(() => Row(model, b)?.State == PostingState.Seen);
        Assert.Equal(PostingState.Seen, Stored(b));

        Press(window, PhysicalKey.D);
        await Until(() => Row(model, b) is null);
        Assert.Equal((PostingState.Dismissed, c), (Stored(b), model.Current?.Selected?.Id));

        // Focus stays in the list, so the next D dismisses the newly selected last row and moves up.
        Press(window, PhysicalKey.D);
        await Until(() => Row(model, c) is null);
        Assert.Equal((PostingState.Dismissed, a), (Stored(c), model.Current?.Selected?.Id));
        Assert.Equal([a], model.Current?.Rows.Select(r => r.Id));
    }

    [AvaloniaFact]
    public async Task SelectingAPostingMarksItSeenOnce()
    {
        var b = await Seed.Add("Gadget Engineer", Seed.Now.AddHours(-2));
        var a = await Seed.Add("Gizmo Engineer", Seed.Now.AddHours(-1));
        var reads = 0;
        var real = Seed.Data;
        var (model, window) = await Show(real with { Read = (view, dismissed) => { Interlocked.Increment(ref reads); return real.Read(view, dismissed); } });

        window.PostingList.SelectedItem = Row(model, a);
        await Until(() => Row(model, a)?.State == PostingState.Seen);
        window.PostingList.SelectedItem = Row(model, b);
        await Until(() => Row(model, b)?.State == PostingState.Seen);
        var settled = Volatile.Read(ref reads);
        window.PostingList.SelectedItem = Row(model, a);
        await Settle();

        Assert.Equal((PostingState.Seen, PostingState.Seen), (Stored(a), Stored(b)));
        Assert.Equal(settled, Volatile.Read(ref reads));
    }

    [AvaloniaFact]
    public async Task MovingThroughPostingsMarksEachSeenWithoutReloadingAndKeepsFocus()
    {
        for (var n = 1; n <= 5; n++)
        {
            await Seed.Add($"Engineer {n}", Seed.Now.AddHours(-n));
        }

        var reads = 0;
        var real = Seed.Data;
        var (model, window) = await Show(real with { Read = (view, dismissed) => { Interlocked.Increment(ref reads); return real.Read(view, dismissed); } });
        var ids = model.Current?.Rows.Select(r => r.Id).ToList() ?? [];
        var loaded = Volatile.Read(ref reads);
        Focus(window, ids[0]);
        await Until(() => Row(model, ids[0])?.State == PostingState.Seen);

        foreach (var id in ids.Skip(1))
        {
            Press(window, PhysicalKey.ArrowDown);
            await Until(() => Row(model, id)?.State == PostingState.Seen);
            Assert.Equal(id, model.Current?.Selected?.Id);
        }

        await Settle();
        Assert.Equal(loaded, Volatile.Read(ref reads));
        Assert.All(ids, id => Assert.Equal(PostingState.Seen, Stored(id)));
        Assert.True(window.PostingList.IsKeyboardFocusWithin);
    }

    [AvaloniaFact]
    public async Task SAndDTypedInTheSearchBoxOnlyEditTheText()
    {
        var a = await Seed.Add("Sd Engineer", Seed.Now.AddHours(-1));
        var (model, window) = await Show();
        Focus(window, a);
        await Until(() => Row(model, a)?.State == PostingState.Seen);
        window.SearchBox.Focus();

        foreach (var (key, text) in new[] { (PhysicalKey.S, "s"), (PhysicalKey.D, "d") })
        {
            Press(window, key);
            window.KeyTextInput(text);
        }

        await Settle();
        Assert.Equal(("sd", PostingState.Seen, PostingState.Seen), (model.Search, Row(model, a)?.State, Stored(a)));
    }

    [AvaloniaFact]
    public async Task CtrlFFocusesSearchAndEscapeReturnsToTheList()
    {
        var a = await Seed.Add("Gizmo Engineer", Seed.Now.AddHours(-1));
        var (_, window) = await Show();
        Focus(window, a);

        Press(window, PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(window.SearchBox.IsFocused);
        Press(window, PhysicalKey.Escape);
        Assert.True(window.PostingList.IsKeyboardFocusWithin);
        Assert.False(window.SearchBox.IsFocused);
    }

    [AvaloniaFact]
    public async Task CtrlOneAndCtrlTwoSwitchViews()
    {
        await Seed.Add("Gizmo Engineer", Seed.Now.AddHours(-1), 80, curated: true);
        var (model, window) = await Show();

        Press(window, PhysicalKey.Digit2, RawInputModifiers.Control);
        await Until(() => window.HeaderText.Text == "1 posting scoring 60 or more");
        Assert.Equal((PostingView.Curated, true), (model.Current?.View, window.CuratedButton.IsChecked));
        Press(window, PhysicalKey.Digit1, RawInputModifiers.Control);
        await Until(() => window.HeaderText.Text == "1 posting");
        Assert.Equal((PostingView.All, true), (model.Current?.View, window.AllButton.IsChecked));
    }

    [AvaloniaFact]
    public async Task AFailedWriteLeavesTheRowAndSaysSo()
    {
        var a = await Seed.Add("Gizmo Engineer", Seed.Now.AddHours(-1));
        await Seed.ExecuteAsync("""
            CREATE TRIGGER refuse_pin BEFORE UPDATE OF pinned ON posting BEGIN SELECT RAISE(ABORT, 'refused'); END;
            CREATE TRIGGER refuse_dismiss BEFORE UPDATE OF dismissed ON seen BEGIN SELECT RAISE(ABORT, 'refused'); END;
            """);
        var (model, window) = await Show();
        Focus(window, a);
        await Until(() => Row(model, a)?.State == PostingState.Seen);

        Press(window, PhysicalKey.S);
        await Until(() => model.Status == MainWindowViewModel.WriteFailedStatus);
        model.Status = "";
        Press(window, PhysicalKey.D);
        await Until(() => model.Status == MainWindowViewModel.WriteFailedStatus);

        Assert.Equal((PostingState.Seen, PostingState.Seen, a), (Row(model, a)?.State, Stored(a), model.Current?.Selected?.Id));
        Assert.Equal("Couldn't save that change.", window.StatusText.Text);
    }

    [AvaloniaFact]
    public async Task ASearchThatMatchesNothingSaysSo()
    {
        await Seed.Add("Gizmo Engineer", Seed.Now.AddHours(-1));
        var (model, window) = await Show();

        model.Search = " plumber ";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal((true, "No postings match 'plumber'."), (window.EmptyText.IsVisible, window.EmptyText.Text));
        Assert.Equal("S to save, D to dismiss", AutomationProperties.GetHelpText(window.PostingList));
    }

    private static PostingRowViewModel? Row(MainWindowViewModel model, long id) => model.Current?.Rows.FirstOrDefault(r => r.Id == id);

    private static void Press(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Focus(MainWindow window, long id)
    {
        window.PostingList.SelectedItem = window.PostingList.Items.OfType<PostingRowViewModel>().Single(r => r.Id == id);
        Dispatcher.UIThread.RunJobs();
        var container = window.PostingList.ContainerFromItem(window.PostingList.SelectedItem);
        Assert.NotNull(container);
        Assert.True(container.Focus());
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

    // Lets any write and reload a key press started run to the end.
    private static async Task Settle()
    {
        for (var i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
    }

    private PostingState? Stored(long id) => Seed.Views.GetPostingDetail(id)?.Item.State;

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
