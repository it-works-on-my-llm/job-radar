using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Data;
using JobRadar.Rating;

namespace JobRadar.App.ViewModels;

/// <summary>The stored settings: days to keep postings and the Curated threshold.</summary>
public sealed record StoredSettings(int Days, double Threshold);

/// <summary>What saving the threshold did, and whether every posting was then rescored.</summary>
public sealed record RulesSave(SaveRulesResult Result, bool Rescored);

/// <summary>
/// What the Settings page reads and writes. <see cref="Read"/> touches the database, so callers run it off the UI thread.
/// </summary>
public sealed record SettingsData(
    Func<StoredSettings> Read,
    Func<int, Task> SetDays,
    Func<double, Task<RulesSave>> SetThreshold,
    string DataFolder)
{
    public static SettingsData From(AppHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host is not { Database: { } database, Settings: { } settings, Scores: { } scores })
        {
            throw new InvalidOperationException("The app host hasn't started.");
        }

        // A failed rescore keeps the rules and is only counted, so the count tells whether this one worked.
        async Task<RulesSave> Rescoring(Func<Task<SaveRulesResult>> save)
        {
            var failures = host.RescoreFailures;
            var result = await save().ConfigureAwait(false);
            return new(result, host.RescoreFailures == failures);
        }

        return new(
            () =>
            {
                var rules = scores.GetActiveRuleSet()?.Document ?? "";
                return new(settings.PostingWindowDays, RuleSet.TryLoad(Encoding.UTF8.GetBytes(rules), out var document, out _) ? document.Threshold ?? 0 : 0);
            },
            days => settings.SetPostingWindowDaysAsync(days),
            threshold => Rescoring(() => host.SetThresholdAsync(threshold)),
            Path.GetFullPath(Path.GetDirectoryName(database.Path) ?? database.Path));
    }
}

/// <summary>
/// The Settings page: how long postings are kept, the Curated threshold and where the data is. One save runs
/// at a time, off the UI thread, and what was typed is kept if it fails.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public const string SavedText = "Saved.";
    public const string RescoredText = "Saved. Every posting was rescored.";
    public const string RescoreLaterText = "Saved. Postings couldn't be rescored now; the next hourly run tries again.";
    public const string UnchangedText = "Nothing changed.";
    public const string SavingText = "Saving...";
    public const string RescoringText = "Saving and rescoring...";
    public const string DaysRangeText = "Enter a whole number from 1 to 90.";
    public const string ThresholdRangeText = "Enter a number from 0 to 100, with up to two decimals.";
    public const string LoadFailedText = "Couldn't load the settings.";

    private readonly SettingsData _data;
    private StoredSettings _stored = new(Pruner.DefaultWindowDays, 0);

    public SettingsViewModel(SettingsData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _data = data;
    }

    /// <summary>Raised on the UI thread when a change couldn't be saved.</summary>
    public event EventHandler? WriteFailed;

    public string DataFolder => _data.DataFolder;

    /// <summary>True once the stored settings are shown; nothing can be saved before that.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveDaysCommand), nameof(SaveThresholdCommand))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>True while a save runs: the buttons are off and the boxes are read-only.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveDaysCommand), nameof(SaveThresholdCommand))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DaysHint))]
    [NotifyCanExecuteChangedFor(nameof(SaveDaysCommand))]
    public partial string DaysInput { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThresholdHint))]
    [NotifyCanExecuteChangedFor(nameof(SaveThresholdCommand))]
    public partial string ThresholdInput { get; set; } = "";

    [ObservableProperty]
    public partial string DaysMessage { get; private set; } = "";

    [ObservableProperty]
    public partial string ThresholdMessage { get; private set; } = "";

    /// <summary>Why the days can't be saved as typed, or empty.</summary>
    public string DaysHint => !IsLoaded || Days is not null ? "" : DaysRangeText;

    /// <summary>Why the threshold can't be saved now, or empty.</summary>
    public string ThresholdHint => !IsLoaded || Threshold is not null ? "" : ThresholdRangeText;

    private int? Days =>
        int.TryParse(DaysInput.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            && days is >= SettingStore.MinPostingWindowDays and <= SettingStore.MaxPostingWindowDays
            ? days
            : null;

    // A comma works as the decimal separator too, whatever the system's language.
    private decimal? Threshold =>
        decimal.TryParse(ThresholdInput.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var threshold)
            && threshold <= 100 && decimal.Round(threshold, 2) == threshold
            ? threshold
            : null;

    /// <summary>Shows the stored settings. Call once, on the UI thread.</summary>
    public async Task LoadAsync()
    {
        try
        {
            _stored = await Task.Run(_data.Read);
        }
#pragma warning disable CA1031 // A failed read is shown on the page; saving stays off.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            DaysMessage = LoadFailedText;
            return;
        }

        (DaysInput, ThresholdInput) = (Text(_stored.Days), Text(_stored.Threshold));
        IsLoaded = true;
    }

    private static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);

    private bool CanEdit() => IsLoaded && !IsSaving;

    private bool CanSaveDays() => CanEdit() && Days is not null;

    private bool CanSaveThreshold() => CanEdit() && Threshold is not null;

    [RelayCommand(CanExecute = nameof(CanSaveDays))]
    private Task SaveDaysAsync() => CanSaveDays() && Days is { } days
        ? SavingAsync(SavingText, message => DaysMessage = message, async () =>
        {
            if (days == _stored.Days)
            {
                return UnchangedText;
            }

            await Task.Run(() => _data.SetDays(days));
            _stored = _stored with { Days = days };
            return SavedText;
        })
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanSaveThreshold))]
    private Task SaveThresholdAsync() => CanSaveThreshold() && Threshold is { } threshold
        ? SavingAsync(RescoringText, message => ThresholdMessage = message, async () =>
        {
            var save = await Task.Run(() => _data.SetThreshold((double)threshold));
            if (save.Result.Outcome == SaveRulesOutcome.Rejected)
            {
                return string.Join(" ", save.Result.Errors);
            }

            _stored = _stored with { Threshold = (double)threshold };
            ThresholdInput = Text(_stored.Threshold);
            return Words(save);
        })
        : Task.CompletedTask;

    private static string Words(RulesSave save) =>
        save.Result.Outcome == SaveRulesOutcome.Unchanged ? UnchangedText : save.Rescored ? RescoredText : RescoreLaterText;

    // Runs one save, showing its progress and then its result where show puts it, and clears the other results.
    private async Task SavingAsync(string progress, Action<string> show, Func<Task<string>> save)
    {
        (DaysMessage, ThresholdMessage) = ("", "");
        IsSaving = true;
        show(progress);
        var result = "";
        try
        {
            result = await save();
        }
#pragma warning disable CA1031 // A failed save is reported in the status line, and what was typed stays.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            WriteFailed?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsSaving = false;
            show(result);
        }
    }

    partial void OnIsLoadedChanged(bool value)
    {
        OnPropertyChanged(nameof(DaysHint));
        OnPropertyChanged(nameof(ThresholdHint));
    }

    // A result is about what was saved, so it goes once that's edited again.
    partial void OnDaysInputChanged(string value) => DaysMessage = "";

    partial void OnThresholdInputChanged(string value) => ThresholdMessage = "";
}
