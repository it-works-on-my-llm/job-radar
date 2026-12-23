using System.Text;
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
using JobRadar.Rating;
using JobRadar.Sources.Http;
using JobRadar.Sources.Tests;
using Microsoft.Data.Sqlite;

namespace JobRadar.App.Tests;

[Collection(typeof(KeyboardFocusTests))]
public sealed class SettingsPageTests : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-settings-page-tests-").FullName;
    private readonly ManualTime _time = new();
    private readonly AppHost _host = new(_ => new HttpFetcher(new StubHandler()));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Starter => Encoding.UTF8.GetString(DefaultRuleSet.Document);

    private string? ActiveRules => _host.Scores?.GetActiveRuleSet()?.Document;

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [AvaloniaFact]
    public async Task ThePageShowsTheStoredSettingsAndEveryControlHasANameAndHelp()
    {
        var (_, page) = await Show();

        Assert.Equal(("7", "60", _folder), (page.DaysBox.Text, page.ThresholdBox.Text, page.DataFolderBox.Text));
        Assert.True(page.DataFolderBox.IsReadOnly);
        Assert.Equal("Saved postings are always kept. A shorter time takes effect at the next hourly cleanup.", AutomationProperties.GetHelpText(page.DaysBox));
        var controls = page.GetVisualDescendants().OfType<Control>().Where(c => c.TemplatedParent is null && c is TextBox or Button { TemplatedParent: null }).ToList();
        Assert.Equal(5, controls.Count);
        Assert.All(controls, c =>
        {
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(c) ?? (c as Button)?.Content as string), c.Name);
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetHelpText(c)), c.Name);
        });
        Assert.All(
            new[] { page.DaysHintText, page.DaysMessageText, page.ThresholdHintText, page.ThresholdMessageText },
            t => Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(t)));
    }

    [AvaloniaFact]
    public async Task SavingTheThresholdFromTheKeyboardChangesCuratedAndKeepsFocus()
    {
        var (window, page) = await Show();
        var model = Assert.IsType<MainWindowViewModel>(window.DataContext);
        await model.SwitchTo(PostingView.Curated);
        await Until(() => window.HeaderText.Text is { } && model.Current?.Rows.Count == 2);

        page.ThresholdBox.Focus();
        page.ThresholdBox.SelectAll();
        window.KeyTextInput("70");
        Press(window, PhysicalKey.Tab);
        Assert.True(page.SaveThresholdButton.IsFocused);
        Press(window, PhysicalKey.Space);
        await Until(() => page.ThresholdMessageText.Text == "Saved. Every posting was rescored." && page.SaveThresholdButton.IsFocused);

        await Until(() => model.Current?.Rows.Count == 1);
        Assert.Equal(Starter.Replace("\"threshold\": 60", "\"threshold\": 70", StringComparison.Ordinal), ActiveRules);
    }

    [AvaloniaFact]
    public async Task EnterSavesTheDaysAndABadNumberTurnsSaveOffAndSaysWhy()
    {
        var (window, page) = await Show();
        page.DaysBox.Focus();
        page.DaysBox.Text = "91";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((false, true, "Enter a whole number from 1 to 90."), (page.SaveDaysButton.IsEffectivelyEnabled, page.DaysHintText.IsVisible, page.DaysHintText.Text));
        Press(window, PhysicalKey.Enter);
        Assert.Equal(7, _host.Settings?.PostingWindowDays);

        page.DaysBox.Text = "14";
        Press(window, PhysicalKey.Enter);
        await Until(() => page.DaysMessageText.Text == "Saved.");
        Assert.Equal((14, false), (_host.Settings?.PostingWindowDays, page.DaysHintText.IsVisible));
    }

    [AvaloniaFact]
    public async Task UnsavedDaysSurviveATabSwitchAndAFailedSaveShowsInTheStatusLine()
    {
        var (window, page) = await Show(data => data with { SetDays = _ => throw new InvalidOperationException("No.") });
        page.DaysBox.Text = "30";
        page.SaveDaysButton.Focus();

        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control);
        Assert.Same(window.PostingsTab, window.Tabs.SelectedItem);
        window.Tabs.SelectedItem = window.SettingsTab;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("30", page.DaysBox.Text);

        page.SaveDaysButton.Focus();
        Press(window, PhysicalKey.Space);
        await Until(() => window.StatusText.Text == "Couldn't save that change." && page.SaveDaysButton.IsFocused);
        Assert.Equal("30", page.DaysBox.Text);
    }

    private static void Press(MainWindow window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting.");
        Dispatcher.UIThread.RunJobs();
    }

    // A started host with a remote posting (71 points) and a hybrid one (63.5), wired as the app wires it, on the Settings tab.
    private async Task<(MainWindow Window, SettingsView Page)> Show(Func<SettingsData, SettingsData>? change = null)
    {
        await using (var database = Database.Open(_folder))
        {
            var (sources, postings) = (new SourceStore(database.Writer, database.Reader), new PostingStore(database.Writer, database.Reader));
            var board = await sources.AddSourceAsync("greenhouse", "example-co", null, Ct);
            await sources.SetStatusAsync(board, SourceStatus.Disabled, Ct);
            var now = _time.GetUtcNow();
            IncomingPosting Posting(int id, int workplace) => new(
                id, $"{id}", "Widget Engineer", $"https://jobs.example.com/{id}", null, null,
                new PostingFields("Widget Engineer", null, null, null, null, "Example Co", null, null, workplace, null, null, null, null, null, null, now.ToUnixTimeSeconds(), null, null, null));
            await postings.IngestAsync(board, [Posting(1, 1), Posting(2, 2)], false, now, cancellationToken: Ct);
        }

        await _host.StartAsync(_folder, _time, null, Ct);
        var model = new MainWindowViewModel(_time) { Status = MainWindowViewModel.ReadyStatus };
        _host.PostingsChanged += (_, _) => model.OnPostingsChanged();
        var window = new MainWindow { DataContext = model };
        window.Show();
        window.Tabs.SelectedItem = window.SettingsTab;
        var data = SettingsData.From(_host);
        var shown = _host is { Views: { } views, Postings: { } stored, Scores: { } scores } ? PostingData.From(views, stored, scores) : throw new InvalidOperationException("Not started.");
        await model.ShowAsync(shown, SourcesData.From(_host), change is null ? data : change(data));
        Dispatcher.UIThread.RunJobs();
        return (window, window.SettingsPage);
    }
}
