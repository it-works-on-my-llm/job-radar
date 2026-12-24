using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Rating;

namespace JobRadar.App.ViewModels;

/// <summary>What saving a profile did, whether every posting was then rescored, and how many are Curated now, of how many.</summary>
public sealed record ProfileSave(SaveProfileResult Result, bool Rescored, int Curated, int Total);

/// <summary>What the Profile page reads and writes. Both can touch the database, so callers run them off the UI thread.</summary>
public sealed record ProfileData(Func<ProfileDocument> Read, Func<ProfileDocument, Task<ProfileSave>> Save)
{
    public static ProfileData From(AppHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.Views is not { } views)
        {
            throw new InvalidOperationException("The app host hasn't started.");
        }

        return new(() => host.CurrentProfile, async document =>
        {
            // A failed rescore keeps the profile and is only counted, so the count tells whether this one worked.
            var failures = host.RescoreFailures;
            var result = await host.SaveProfileAsync(document).ConfigureAwait(false);
            var (curated, total) = views.CountPostings();
            return new(result, host.RescoreFailures == failures, curated, total);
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
    public const string NothingCuratedText = "Try more titles or fewer limits.";

    private static readonly HashSet<string> _inputs = new(
        [nameof(Titles), nameof(AvoidTitles), nameof(LevelFrom), nameof(LevelTo), nameof(Remote), nameof(Hybrid), nameof(OnSite), nameof(Places),
         nameof(PayAmount), nameof(PayCurrency), nameof(PayPeriod)], StringComparer.Ordinal);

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

    /// <summary>True while a save runs: the buttons and lists are off and the boxes are read-only.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DiscardCommand))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    public partial string Titles { get; set; } = "";

    [ObservableProperty]
    public partial string AvoidTitles { get; set; } = "";

    /// <summary>The lowest level's place in <see cref="ProfileForm.LevelNames"/>; 0 is any.</summary>
    [ObservableProperty]
    public partial int LevelFrom { get; set; }

    [ObservableProperty]
    public partial int LevelTo { get; set; }

    [ObservableProperty]
    public partial bool Remote { get; set; }

    [ObservableProperty]
    public partial bool Hybrid { get; set; }

    [ObservableProperty]
    public partial bool OnSite { get; set; }

    [ObservableProperty]
    public partial string Places { get; set; } = "";

    [ObservableProperty]
    public partial string PayAmount { get; set; } = "";

    [ObservableProperty]
    public partial string PayCurrency { get; set; } = "";

    [ObservableProperty]
    public partial int PayPeriod { get; set; }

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
        var form = new ProfileForm(Titles, AvoidTitles, LevelFrom, LevelTo, Remote, Hybrid, OnSite, Places, PayAmount, PayCurrency, PayPeriod);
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
                return save.Rescored ? Counted(save.Curated, save.Total) : SettingsViewModel.RescoreLaterText;
        }
    }

    private static string Counted(int curated, int total) => (curated, total) switch
    {
        (_, 0) => "Saved. There are no postings to score yet.",
        (0, _) => $"{Of(curated, total)} are Curated. {NothingCuratedText}",
        (1, _) => $"{Of(curated, total)} is Curated.",
        _ => $"{Of(curated, total)} are Curated.",
    };

    private static string Of(int curated, int total) =>
        string.Create(CultureInfo.CurrentCulture, $"Saved. {curated:N0} of {total:N0} {(total == 1 ? "posting" : "postings")}");

    private void Show(ProfileForm form) =>
        (Titles, AvoidTitles, LevelFrom, LevelTo, Remote, Hybrid, OnSite, Places, PayAmount, PayCurrency, PayPeriod) = form;
}
