using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.Rating;
using JobRadar.Sources.Http;
using JobRadar.Sources.Tests;
using Microsoft.Data.Sqlite;

namespace JobRadar.App.Tests;

public sealed class SettingsViewModelTests : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-settings-tests-").FullName;
    private readonly AppHost _host = new(_ => new HttpFetcher(new StubHandler()));
    private int _writeFailures;

    private static string Starter => Encoding.UTF8.GetString(DefaultRuleSet.Document);

    private string? ActiveRules => _host.Scores?.GetActiveRuleSet()?.Document;

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [AvaloniaFact]
    public async Task TheStoredSettingsAndTheDataFolderAreShown()
    {
        var settings = await Start();

        Assert.Equal(("7", "60", _folder), (settings.DaysInput, settings.ThresholdInput, settings.DataFolder));
        Assert.Equal((true, "", ""), (settings.IsLoaded, settings.DaysHint, settings.ThresholdHint));
    }

    [AvaloniaFact]
    public async Task DaysAreSavedAndLoadedAgain()
    {
        var settings = await Start();

        await settings.SaveDaysCommand.ExecuteAsync(null);
        Assert.Equal((SettingsViewModel.UnchangedText, null), (settings.DaysMessage, _host.Settings?.Get("posting_window_days")));

        settings.DaysInput = " 14 ";
        Assert.Equal("", settings.DaysMessage);
        await settings.SaveDaysCommand.ExecuteAsync(null);
        Assert.Equal((SettingsViewModel.SavedText, 14), (settings.DaysMessage, _host.Settings?.PostingWindowDays));

        var again = new SettingsViewModel(SettingsData.From(_host));
        await again.LoadAsync();
        Assert.Equal("14", again.DaysInput);
    }

    [AvaloniaTheory]
    [InlineData("0")]
    [InlineData("91")]
    [InlineData("7.5")]
    [InlineData("")]
    public async Task DaysOutOfRangeCannotBeSaved(string typed)
    {
        var settings = await Start();
        settings.DaysInput = typed;

        Assert.Equal((false, SettingsViewModel.DaysRangeText), (settings.SaveDaysCommand.CanExecute(null), settings.DaysHint));

        // Running the command anyway saves nothing either.
        await settings.SaveDaysCommand.ExecuteAsync(null);
        Assert.Null(_host.Settings?.Get("posting_window_days"));
    }

    [AvaloniaFact]
    public async Task ADoubleSaveSavesOnceAndSavingIsOffMeanwhile()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saves = 0;
        var settings = await Start(data => data with
        {
            SetDays = async days =>
            {
                Interlocked.Increment(ref saves);
                await gate.Task;
                await data.SetDays(days);
            },
        });
        settings.DaysInput = "30";

        var saving = settings.SaveDaysCommand.ExecuteAsync(null);
        settings.SaveDaysCommand.Execute(null);
        Assert.Equal((true, false, SettingsViewModel.SavingText), (settings.IsSaving, settings.SaveDaysCommand.CanExecute(null), settings.DaysMessage));

        gate.SetResult();
        await saving;
        Assert.Equal((1, 30, false, true), (Volatile.Read(ref saves), _host.Settings?.PostingWindowDays, settings.IsSaving, settings.SaveDaysCommand.CanExecute(null)));
    }

    [AvaloniaFact]
    public async Task DaysThatFailToSaveAreReportedAndKept()
    {
        var settings = await Start(data => data with { SetDays = _ => throw new InvalidOperationException("No.") });
        settings.DaysInput = "30";

        await settings.SaveDaysCommand.ExecuteAsync(null);

        Assert.Equal((1, "30", "", false), (_writeFailures, settings.DaysInput, settings.DaysMessage, settings.IsSaving));
    }

    [AvaloniaTheory]
    [InlineData("-1")]
    [InlineData("100.01")]
    [InlineData("60.125")]
    [InlineData("high")]
    public async Task AThresholdOutOfRangeCannotBeSaved(string typed)
    {
        var settings = await Start();
        settings.ThresholdInput = typed;

        Assert.Equal((false, SettingsViewModel.ThresholdRangeText), (settings.SaveThresholdCommand.CanExecute(null), settings.ThresholdHint));
        await settings.SaveThresholdCommand.ExecuteAsync(null);
        Assert.Equal(Starter, ActiveRules);
    }

    [AvaloniaFact]
    public async Task AThresholdThatFailsToSaveIsReportedAndKept()
    {
        var settings = await Start(data => data with { SetThreshold = _ => throw new InvalidOperationException("No.") });
        settings.ThresholdInput = "70";

        await settings.SaveThresholdCommand.ExecuteAsync(null);

        Assert.Equal((1, "70", "", false), (_writeFailures, settings.ThresholdInput, settings.ThresholdMessage, settings.IsSaving));
    }

    [AvaloniaTheory]
    [InlineData("72.5")]
    [InlineData("72,5")]
    public async Task TheThresholdIsSavedAndTheRestOfTheRulesStays(string typed)
    {
        var settings = await Start();
        settings.ThresholdInput = typed;

        await settings.SaveThresholdCommand.ExecuteAsync(null);

        var expected = Starter.Replace("\"threshold\": 60", "\"threshold\": 72.5", StringComparison.Ordinal);
        Assert.Equal((SettingsViewModel.RescoredText, expected), (settings.ThresholdMessage, ActiveRules));
        Assert.Equal("72.5", settings.ThresholdInput);
    }

    [AvaloniaFact]
    public async Task ASaveWhoseRescoreFailsDoesNotClaimItWorked()
    {
        var settings = await Start(data => data with { SetThreshold = _ => Task.FromResult(new RulesSave(new(SaveRulesOutcome.Saved, []), Rescored: false)) });
        settings.ThresholdInput = "70";

        await settings.SaveThresholdCommand.ExecuteAsync(null);

        Assert.Equal(SettingsViewModel.RescoreLaterText, settings.ThresholdMessage);
    }

    [AvaloniaFact]
    public async Task SettingsThatCannotBeReadSaySoAndCannotBeSaved()
    {
        var settings = await Start(data => data with { Read = () => throw new InvalidOperationException("No.") });

        Assert.Equal((false, SettingsViewModel.LoadFailedText), (settings.IsLoaded, settings.DaysMessage));
        settings.DaysInput = "30";
        Assert.False(settings.SaveDaysCommand.CanExecute(null));
    }

    private async Task<SettingsViewModel> Start(Func<SettingsData, SettingsData>? change = null)
    {
        await _host.StartAsync(_folder, new ManualTime(), null, TestContext.Current.CancellationToken);
        var data = SettingsData.From(_host);
        var settings = new SettingsViewModel(change is null ? data : change(data));
        settings.WriteFailed += (_, _) => _writeFailures++;
        await settings.LoadAsync();
        return settings;
    }
}
