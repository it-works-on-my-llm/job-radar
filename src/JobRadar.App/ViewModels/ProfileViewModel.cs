using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Rating;

namespace JobRadar.App.ViewModels;

/// <summary>What saving a profile did, and whether every posting was then rescored.</summary>
public sealed record ProfileSave(SaveProfileResult Result, bool Rescored);

/// <summary>What the Profile page reads and writes. Both can touch the database, so callers run them off the UI thread.</summary>
public sealed record ProfileData(Func<ProfileDocument> Read, Func<ProfileDocument, Task<ProfileSave>> Save)
{
    public static ProfileData From(AppHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new(() => host.CurrentProfile, async document =>
        {
            // A failed rescore keeps the profile and is only counted, so the count tells whether this one worked.
            var failures = host.RescoreFailures;
            var result = await host.SaveProfileAsync(document).ConfigureAwait(false);
            return new(result, host.RescoreFailures == failures);
        });
    }
}

/// <summary>
/// The Profile page: what the person is looking for. A save runs off the UI thread, one at a time, and what was typed is
/// kept unless it was saved or discarded.
/// </summary>
public sealed partial class ProfileViewModel : ObservableObject
{
    public const string LoadFailedText = "Couldn't load your profile.";

    private static readonly HashSet<string> _inputs = new([nameof(Titles), nameof(AvoidTitles), nameof(Places)], StringComparer.Ordinal);

    private readonly ProfileData _data;
    private ProfileDocument _stored = new(1);

    public ProfileViewModel(ProfileData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _data = data;
    }

    /// <summary>Raised on the UI thread when the profile couldn't be saved.</summary>
    public event EventHandler? WriteFailed;

    /// <summary>Raised on the UI thread after a changed profile was saved.</summary>
    public event EventHandler? WriteSucceeded;

    /// <summary>True once the stored profile is shown; nothing can be saved before that.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DiscardCommand))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>True while a save runs: the buttons are off and the boxes are read-only.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DiscardCommand))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    public partial string Titles { get; set; } = "";

    [ObservableProperty]
    public partial string AvoidTitles { get; set; } = "";

    [ObservableProperty]
    public partial string Places { get; set; } = "";

    [ObservableProperty]
    public partial string Message { get; private set; } = "";

    /// <summary>What was wrong with the profile last saved, one entry per problem; kept while they're being fixed.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>Shows the stored profile. Call once, on the UI thread.</summary>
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
            Message = LoadFailedText;
            return;
        }

        Show(ProfileForm.From(_stored));
        IsLoaded = true;
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPropertyChanged(e);

        // A result is about what was saved, so it goes once that's edited again.
        if (_inputs.Contains(e.PropertyName ?? ""))
        {
            Message = "";
        }
    }

    private bool CanEdit() => IsLoaded && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task SaveAsync()
    {
        if (!CanEdit())
        {
            return;
        }

        IsSaving = true;
        Message = SettingsViewModel.RescoringText;
        var result = "";
        try
        {
            result = await SaveFormAsync();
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
            Message = result;
        }
    }

    // It stays on when there's nothing to discard, so pressing it never takes keyboard focus away.
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Discard()
    {
        Show(ProfileForm.From(_stored));
        (Problems, Message) = ([], "");
    }

    private async Task<string> SaveFormAsync()
    {
        var form = new ProfileForm(Titles, AvoidTitles, Places);
        var document = form.ToDocument();
        var save = await Task.Run(() => _data.Save(document));
        Problems = form.InWords(save.Result.Errors);
        switch (save.Result.Outcome)
        {
            case SaveProfileOutcome.Rejected:
                return Problems.Count == 1 ? "Not saved. Fix this problem:" : $"Not saved. Fix these {Problems.Count} problems:";
            case SaveProfileOutcome.Unchanged:
                return SettingsViewModel.UnchangedText;
            default:
                _stored = document;
                Show(ProfileForm.From(document));
                WriteSucceeded?.Invoke(this, EventArgs.Empty);
                return save.Rescored ? SettingsViewModel.RescoredText : SettingsViewModel.RescoreLaterText;
        }
    }

    private void Show(ProfileForm form) => (Titles, AvoidTitles, Places) = form;
}
