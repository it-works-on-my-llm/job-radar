using Avalonia.Headless.XUnit;
using JobRadar.App.ViewModels;

namespace JobRadar.App.Tests;

public sealed class StatusLineTests
{
    private const string Failed = "Couldn't save that change.";

    private bool _fail = true;

    [AvaloniaFact]
    public async Task OnPostingsTheNextGoodSaveOrDismissClearsTheMessage()
    {
        await using var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(1, 2));
        var list = hosted.Model.Current ?? throw new InvalidOperationException("No list.");
        list.Selected = list.Rows[0];
        const string Refuse = "CREATE TRIGGER refuse BEFORE UPDATE OF pinned ON posting BEGIN SELECT RAISE(ABORT, 'No.'); END;";

        hosted.Execute(Refuse);
        await list.ToggleSaveCommand.ExecuteAsync(null);
        Assert.Equal(Failed, hosted.Window.StatusText.Text);

        // Selecting a posting marks it seen, which isn't a change the user made.
        list.Selected = list.Rows[1];
        await HostedWindow.Until(() => list.Selected?.State == Data.PostingState.Seen);
        Assert.Equal(Failed, hosted.Window.StatusText.Text);

        hosted.Execute("DROP TRIGGER refuse;");
        await list.ToggleSaveCommand.ExecuteAsync(null);
        Assert.Equal("Ready", hosted.Window.StatusText.Text);

        hosted.Execute(Refuse);
        await list.ToggleSaveCommand.ExecuteAsync(null);
        Assert.Equal(Failed, hosted.Window.StatusText.Text);
        await list.DismissCommand.ExecuteAsync(null);
        Assert.Equal("Ready", hosted.Window.StatusText.Text);
    }

    [AvaloniaFact]
    public async Task OnSourcesTheNextGoodSwitchOrAddClearsTheMessage()
    {
        await using var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(1), sources: data => data with
        {
            SetEnabled = (id, enabled) => _fail ? throw new InvalidOperationException("No.") : data.SetEnabled(id, enabled),
            Add = (text, _) => Task.FromResult(new AddBoardResult(text == "new" ? AddBoardOutcome.Added : AddBoardOutcome.AlreadyThere, 1, null)),
        });
        var sources = hosted.Model.Sources ?? throw new InvalidOperationException("No sources.");

        await sources.SetEnabledAsync(sources.Rows[0], false);
        Assert.Equal(Failed, hosted.Window.StatusText.Text);
        sources.Input = "old";
        await sources.AddCommand.ExecuteAsync(null);
        Assert.Equal(Failed, hosted.Window.StatusText.Text);
        sources.Input = "new";
        await sources.AddCommand.ExecuteAsync(null);
        Assert.Equal("Ready", hosted.Window.StatusText.Text);

        await sources.SetEnabledAsync(sources.Rows[0], false);
        Assert.Equal(Failed, hosted.Window.StatusText.Text);
        _fail = false;
        await sources.SetEnabledAsync(sources.Rows[0], false);
        Assert.Equal("Ready", hosted.Window.StatusText.Text);
    }

    [AvaloniaFact]
    public async Task OnSettingsTheNextGoodSaveClearsTheMessage()
    {
        await using var hosted = await HostedWindow.StartAsync(settings: data => data with
        {
            SetDays = days => _fail ? throw new InvalidOperationException("No.") : data.SetDays(days),
        });
        var settings = hosted.Model.Settings ?? throw new InvalidOperationException("No settings.");

        async Task FailToSave(string days)
        {
            (_fail, settings.DaysInput) = (true, days);
            await settings.SaveDaysCommand.ExecuteAsync(null);
            Assert.Equal(Failed, hosted.Window.StatusText.Text);
            _fail = false;
        }

        await FailToSave("30");
        await settings.SaveDaysCommand.ExecuteAsync(null);
        Assert.Equal("Ready", hosted.Window.StatusText.Text);

        // Saving what's already stored and rules that aren't valid save nothing, so they clear nothing.
        await FailToSave("31");
        await settings.SaveRulesCommand.ExecuteAsync(null);
        Assert.Equal((SettingsViewModel.UnchangedText, Failed), (settings.RulesMessage, hosted.Window.StatusText.Text));
        var rules = settings.RulesInput;
        settings.RulesInput = "{}";
        await settings.SaveRulesCommand.ExecuteAsync(null);
        Assert.Equal(Failed, hosted.Window.StatusText.Text);

        settings.RulesInput = rules.Replace("Starter", "Mine", StringComparison.Ordinal);
        await settings.SaveRulesCommand.ExecuteAsync(null);
        Assert.Equal("Ready", hosted.Window.StatusText.Text);

        await FailToSave("32");
        settings.ThresholdInput = "70";
        await settings.SaveThresholdCommand.ExecuteAsync(null);
        Assert.Equal("Ready", hosted.Window.StatusText.Text);
    }

    [AvaloniaFact]
    public async Task AGoodSaveNeverReplacesAStartupMessage()
    {
        await using var hosted = await HostedWindow.StartAsync();
        var settings = hosted.Model.Settings ?? throw new InvalidOperationException("No settings.");
        hosted.Model.Status = MainWindowViewModel.TooNewStatus;

        settings.DaysInput = "30";
        await settings.SaveDaysCommand.ExecuteAsync(null);

        Assert.Equal((SettingsViewModel.SavedText, MainWindowViewModel.TooNewStatus), (settings.DaysMessage, hosted.Window.StatusText.Text));
    }
}
