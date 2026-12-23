using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Data;

namespace JobRadar.App.ViewModels;

/// <summary>The stored settings: days to keep postings.</summary>
public sealed record StoredSettings(int Days);

/// <summary>
/// What the Settings page reads and writes. <see cref="Read"/> touches the database, so callers run it off the UI thread.
/// </summary>
public sealed record SettingsData(
    Func<StoredSettings> Read,
    Func<int, Task> SetDays,
    string DataFolder)
{
    public static SettingsData From(AppHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host is not { Database: { } database, Settings: { } settings })
        {
            throw new InvalidOperationException("The app host hasn't started.");
        }

        return new(
            () => new(settings.PostingWindowDays),
            days => settings.SetPostingWindowDaysAsync(days),
            Path.GetFullPath(Path.GetDirectoryName(database.Path) ?? database.Path));
    }
}

/// <summary>
/// The Settings page: how long postings are kept and where the data is. One save runs
/// at a time, off the UI thread, and what was typed is kept if it fails.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public const string SavedText = "Saved.";
    public const string UnchangedText = "Nothing changed.";
    public const string SavingText = "Saving...";
    public const string DaysRangeText = "Enter a whole number from 1 to 90.";
    public const string LoadFailedText = "Couldn't load the settings.";

    private readonly SettingsData _data;
    private StoredSettings _stored = new(Pruner.DefaultWindowDays);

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
    [NotifyCanExecuteChangedFor(nameof(SaveDaysCommand))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>True while a save runs: the buttons are off and the boxes are read-only.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveDaysCommand))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DaysHint))]
    [NotifyCanExecuteChangedFor(nameof(SaveDaysCommand))]
    public partial string DaysInput { get; set; } = "";

    [ObservableProperty]
    public partial string DaysMessage { get; private set; } = "";

    /// <summary>Why the days can't be saved as typed, or empty.</summary>
    public string DaysHint => !IsLoaded || Days is not null ? "" : DaysRangeText;

    private int? Days =>
        int.TryParse(DaysInput.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            && days is >= SettingStore.MinPostingWindowDays and <= SettingStore.MaxPostingWindowDays
            ? days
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

        DaysInput = _stored.Days.ToString(CultureInfo.InvariantCulture);
        IsLoaded = true;
    }

    private bool CanEdit() => IsLoaded && !IsSaving;

    private bool CanSaveDays() => CanEdit() && Days is not null;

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

    // Runs one save, showing its progress and then its result where show puts it.
    private async Task SavingAsync(string progress, Action<string> show, Func<Task<string>> save)
    {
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

    partial void OnIsLoadedChanged(bool value) => OnPropertyChanged(nameof(DaysHint));

    // A result is about what was saved, so it goes once that's edited again.
    partial void OnDaysInputChanged(string value) => DaysMessage = "";
}
