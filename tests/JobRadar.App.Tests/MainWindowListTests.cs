using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Data;

namespace JobRadar.App.Tests;

public sealed class MainWindowListTests : IAsyncLifetime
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
    public async Task TheSwitchShowsAllOrCuratedWithTheirHeaders()
    {
        var a = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-2), 80, curated: true);
        var b = await Seed.Add("Gadget Engineer", Seed.Now.AddHours(-1), 40);
        var (model, window) = await Show();
        Assert.Equal((true, false, "2 postings"), (window.AllButton.IsChecked, window.CuratedButton.IsChecked, window.HeaderText.Text));
        Assert.Equal(2, window.PostingList.ItemCount);

        window.CuratedButton.IsChecked = true;
        await Until(() => model.Current?.View == PostingView.Curated && window.HeaderText.Text == "1 posting scoring 60 or more");

        Assert.Equal([a], model.Current?.Rows.Select(r => r.Id));
        Assert.Equal((1, false), (window.PostingList.ItemCount, window.AllButton.IsChecked));
        Assert.DoesNotContain(b, model.Current?.Rows.Select(r => r.Id) ?? []);
    }

    [AvaloniaFact]
    public async Task ControlsAndRowsHaveAccessibleNames()
    {
        await Seed.Add("Widget Engineer", Seed.Now.AddHours(-3), 81, curated: true);
        var (model, window) = await Show();
        var row = Assert.Single(model.Current?.Rows ?? []);
        var container = window.PostingList.ContainerFromItem(row);

        Assert.NotNull(container);
        Assert.Equal("Widget Engineer, Example Co, score 81, New", AutomationProperties.GetName(container));
        Assert.Equal(("Search postings", "View", "Postings"), (
            AutomationProperties.GetName(window.SearchBox), AutomationProperties.GetName(window.ViewSwitch), AutomationProperties.GetName(window.PostingList)));
    }

    [AvaloniaFact]
    public async Task StateAndAgeLineUpAtTheRightWhateverTheTitle()
    {
        await Seed.Add("Engineer", Seed.Now.AddHours(-2));
        await Seed.Add("Principal Distributed Systems Engineer", Seed.Now.AddHours(-1), company: "A Much Longer Company Name");
        var (model, window) = await Show();

        var rights = (model.Current?.Rows ?? []).Select(row =>
        {
            var age = window.PostingList.ContainerFromItem(row)?.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == row.Age);
            Assert.NotNull(age);
            return age.TranslatePoint(new Point(age.Bounds.Width, 0), window.PostingList)?.X;
        }).ToList();

        Assert.Equal(2, rights.Count);
        Assert.Single(rights.Distinct());
        Assert.True(rights[0] > window.PostingList.Bounds.Width / 2, $"Age ends at {rights[0]} of {window.PostingList.Bounds.Width}.");
    }

    [AvaloniaFact]
    public async Task TheSearchBoxFiltersTheList()
    {
        await Seed.Add("Widget Engineer", Seed.Now.AddHours(-2));
        var designer = await Seed.Add("Designer", Seed.Now.AddHours(-1));
        var (model, window) = await Show();

        window.SearchBox.Text = "DESIGN";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(("DESIGN", 1), (model.Search, window.PostingList.ItemCount));
        Assert.Equal([designer], model.Current?.Rows.Select(r => r.Id));
    }

    [AvaloniaFact]
    public async Task PostingsChangedFromAnotherThreadReloadsAndKeepsTheSelection()
    {
        await Seed.Add("Widget Engineer", Seed.Now.AddHours(-3));
        var kept = await Seed.Add("Gadget Engineer", Seed.Now.AddHours(-2));
        var (model, window) = await Show();
        var list = model.Current;
        Assert.NotNull(list);
        window.PostingList.SelectedItem = list.Rows.Single(r => r.Id == kept);

        var added = await Seed.Add("Gizmo Engineer", Seed.Now.AddHours(-1));
        await Task.Run(model.OnPostingsChanged);
        await Until(() => window.PostingList.ItemCount == 3);

        Assert.Equal(added, list.Rows[0].Id);
        Assert.Equal(kept, (window.PostingList.SelectedItem as PostingRowViewModel)?.Id);
    }

    [AvaloniaFact]
    public async Task EmptyListsShowWhy()
    {
        var (model, window) = await Show();
        Assert.Equal((true, "No postings yet."), (window.EmptyText.IsVisible, window.EmptyText.Text));

        await model.SwitchTo(PostingView.Curated);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal((true, "Nothing scores 60 or more right now."), (window.EmptyText.IsVisible, window.EmptyText.Text));
    }

    [AvaloniaFact]
    public async Task AThousandPostingsStayVirtualized()
    {
        await Seed.AddMany(1000, Seed.Now.AddHours(-1));
        var (_, window) = await Show();

        Assert.Equal(1000, window.PostingList.ItemCount);
        Assert.InRange(window.PostingList.GetRealizedContainers().Count(), 1, 999);
        Assert.False(window.EmptyText.IsVisible);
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

    private async Task<(MainWindowViewModel Model, MainWindow Window)> Show()
    {
        var model = new MainWindowViewModel(Seed.Time);
        var window = new MainWindow { DataContext = model };
        window.Show();
        await model.ShowAsync(Seed.Data);
        Dispatcher.UIThread.RunJobs();
        return (model, window);
    }
}
